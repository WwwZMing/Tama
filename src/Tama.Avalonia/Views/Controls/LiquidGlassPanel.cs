using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using SkiaSharp;

namespace Tama.Avalonia.Views.Controls;

/// <summary>
/// 实时 GPU 光学透镜玻璃容器（Liquid Glass）：
///   利用 Avalonia 底层 SkiaSharp 3.x 的 <c>SKCanvas.SaveLayer(Backdrop)</c> + SkSL <c>SKRuntimeEffect</c>，
///   在不依赖系统私有 API（Android 12 / HyperOS / Windows 通用）的前提下，实现：
///   1. 实时背景毛玻璃（GPU 显存内零拷贝捕获底栏正下方画面）；
///   2. 圆角胶囊边缘透镜折射扭曲（Rounded-Rect SDF 法线场驱动 <c>CreateDisplacementMapEffect</c>）；
///   3. 菲涅尔高光边缘 + 顶部曲面反光 + 微弱棱镜冷暖色散。
///
/// 不支持 Skia GPU lease 的极端环境自动优雅降级为普通半透明高光玻璃，绝不崩溃。
/// </summary>
public sealed class LiquidGlassPanel : ContentControl
{
    public static readonly StyledProperty<double> GlassRadiusProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, double>(nameof(GlassRadius), 26.0);

    public static readonly StyledProperty<double> BlurRadiusProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, double>(nameof(BlurRadius), 4.2);

    public static readonly StyledProperty<double> RefractionStrengthProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, double>(nameof(RefractionStrength), 22.0);

    public static readonly StyledProperty<double> RimWidthProperty =
        AvaloniaProperty.Register<LiquidGlassPanel, double>(nameof(RimWidth), 16.0);

    static LiquidGlassPanel()
    {
        AffectsRender<LiquidGlassPanel>(
            GlassRadiusProperty, BlurRadiusProperty, RefractionStrengthProperty, RimWidthProperty);
    }

    public double GlassRadius
    {
        get => GetValue(GlassRadiusProperty);
        set => SetValue(GlassRadiusProperty, value);
    }

    public double BlurRadius
    {
        get => GetValue(BlurRadiusProperty);
        set => SetValue(BlurRadiusProperty, value);
    }

    public double RefractionStrength
    {
        get => GetValue(RefractionStrengthProperty);
        set => SetValue(RefractionStrengthProperty, value);
    }

    public double RimWidth
    {
        get => GetValue(RimWidthProperty);
        set => SetValue(RimWidthProperty, value);
    }

    private LiquidGlassDrawOp? _cachedDrawOp;

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 2 || bounds.Height <= 2) return;

        var radius = (float)GlassRadius;
        var blur = (float)BlurRadius;
        var refraction = (float)RefractionStrength;
        var rim = (float)RimWidth;
        var isDark = ActualThemeVariant != ThemeVariant.Light;

        if (_cachedDrawOp is null || !_cachedDrawOp.Matches(bounds, radius, blur, refraction, rim, isDark))
            _cachedDrawOp = new LiquidGlassDrawOp(bounds, radius, blur, refraction, rim, isDark);

        context.Custom(_cachedDrawOp);
    }

    private sealed class LiquidGlassDrawOp(
        Rect bounds,
        float radius,
        float blurSigma,
        float refractionScale,
        float rimWidth,
        bool isDark) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public void Dispose() { }

        public bool HitTest(Point p) => bounds.Contains(p);

        public bool Matches(Rect b, float r, float blur, float refraction, float rim, bool dark) =>
            b == Bounds &&
            MathF.Abs(r - _radius) < 0.01f &&
            MathF.Abs(blur - _blurSigma) < 0.01f &&
            MathF.Abs(refraction - _refractionScale) < 0.01f &&
            MathF.Abs(rim - _rimWidth) < 0.01f &&
            dark == _isDark;

        public bool Equals(ICustomDrawOperation? other) =>
            other is LiquidGlassDrawOp o &&
            Matches(o.Bounds, o._radius, o._blurSigma, o._refractionScale, o._rimWidth, o._isDark);

        private readonly float _radius = radius;
        private readonly float _blurSigma = blurSigma;
        private readonly float _refractionScale = refractionScale;
        private readonly float _rimWidth = rimWidth;
        private readonly bool _isDark = isDark;

        public void Render(ImmediateDrawingContext context)
        {
            var w = (float)bounds.Width;
            var h = (float)bounds.Height;
            var r = MathF.Min(_radius, MathF.Min(w, h) * 0.5f);

            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null)
            {
                DrawFallback(context, w, h, r);
                return;
            }

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            var rect = new SKRect(0, 0, w, h);

            // 1) 实时背景毛玻璃 + 圆角边缘光学透镜折射（GPU SaveLayer Backdrop，零每帧本地对象分配）
            var resources = GlassShaderCache.Get(w, h, r, _blurSigma, _refractionScale, _rimWidth, _isDark);
            var rrect = resources.ClipRoundRect;

            canvas.Save();
            canvas.ClipRoundRect(rrect, SKClipOperation.Intersect, antialias: true);

            if (resources.BackdropFilter is { } backdrop)
            {
                var layerRec = new SKCanvasSaveLayerRec
                {
                    Bounds = rect,
                    Backdrop = backdrop,
                };
                canvas.SaveLayer(layerRec);
                canvas.Restore();
            }

            // 2) 玻璃光学表面层：通透底色 + 曲面顶光 + 菲涅尔高光边 + 轻微棱镜冷暖色散
            if (resources.SurfacePaint is { } surfacePaint)
            {
                canvas.DrawRect(rect, surfacePaint);
            }
            else if (resources.FallbackTintPaint is { } tint)
            {
                canvas.DrawRect(rect, tint);
            }

            canvas.Restore();

            // 3) 极细柔和外轮廓分离边（复用缓存 SKPaint，每帧零堆/本地句柄分配）
            canvas.DrawRoundRect(rrect, resources.OuterStrokePaint);
        }

        private void DrawFallback(ImmediateDrawingContext context, float w, float h, float r)
        {
            var bg = _isDark
                ? new ImmutableSolidColorBrush(Color.FromArgb(208, 20, 23, 35))
                : new ImmutableSolidColorBrush(Color.FromArgb(224, 252, 253, 255));
            var edge = _isDark
                ? new ImmutableSolidColorBrush(Color.FromArgb(48, 255, 255, 255))
                : new ImmutableSolidColorBrush(Color.FromArgb(32, 16, 24, 40));
            context.DrawRectangle(bg, new ImmutablePen(edge, 1), new Rect(0, 0, w, h), r, r);
        }
    }

    /// <summary>
    /// 按胶囊尺寸与主题缓存编译好的 SkSL 着色器与 Backdrop 滤镜，滚动期间每帧零重新编译与零堆分配。
    /// </summary>
    private static class GlassShaderCache
    {
        // SkSL #1：圆角矩形光学凸透镜法线位移贴图（R=dx, G=dy）
        // 边缘 rimWidth 环带内按光学曲率沿外法线向内折射，中心区平滑归零，使滚动经过边缘的文字自然拉弯。
        private const string DisplacementSksl = """
            uniform float2 uSize;
            uniform float uRadius;
            uniform float uRim;

            float sdRoundBox(float2 p, float2 b, float r) {
                float2 q = abs(p) - b + float2(r);
                return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - r;
            }

            half4 main(float2 fragCoord) {
                float2 halfSize = uSize * 0.5;
                float2 p = fragCoord - halfSize;

                float d = sdRoundBox(p, halfSize, uRadius);
                float edgeDist = max(0.0, -d);

                // 数值梯度求精确圆角法线（指向外部）
                float eps = 0.75;
                float dx = sdRoundBox(p + float2(eps, 0.0), halfSize, uRadius)
                         - sdRoundBox(p - float2(eps, 0.0), halfSize, uRadius);
                float dy = sdRoundBox(p + float2(0.0, eps), halfSize, uRadius)
                         - sdRoundBox(p - float2(0.0, eps), halfSize, uRadius);
                float2 n = float2(dx, dy);
                float len = length(n);
                n = len > 0.0001 ? n / len : float2(0.0, 0.0);

                // 边缘透镜折射曲线：饱满的光学凸透镜弧面，越靠近圆角边缘折射弯曲越明显
                float t = clamp(1.0 - edgeDist / max(uRim, 1.0), 0.0, 1.0);
                float lensCurve = pow(t, 2.1);

                // 中心区域带适度球面凸透镜放大感，配合边缘强折射形成完整水滴/水晶透镜效果
                float2 centerPull = (p / max(halfSize, float2(1.0))) * 0.14;
                float2 disp = -n * lensCurve - centerPull * (1.0 - t * 0.45);
                disp = clamp(disp, float2(-1.0), float2(1.0));

                return half4(half(0.5 + disp.x * 0.5), half(0.5 + disp.y * 0.5), 0.5, 1.0);
            }
            """;

        // SkSL #2：光学玻璃表面层（通透底色 + 顶部曲面反光 + 菲涅尔高光边 + 边缘微弱棱镜色散）
        private const string SurfaceSksl = """
            uniform float2 uSize;
            uniform float uRadius;
            uniform float uRim;
            uniform float uIsDark;

            float sdRoundBox(float2 p, float2 b, float r) {
                float2 q = abs(p) - b + float2(r);
                return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - r;
            }

            half4 main(float2 fragCoord) {
                float2 halfSize = uSize * 0.5;
                float2 p = fragCoord - halfSize;
                float d = sdRoundBox(p, halfSize, uRadius);
                float edgeDist = max(0.0, -d);

                float eps = 0.75;
                float dx = sdRoundBox(p + float2(eps, 0.0), halfSize, uRadius)
                         - sdRoundBox(p - float2(eps, 0.0), halfSize, uRadius);
                float dy = sdRoundBox(p + float2(0.0, eps), halfSize, uRadius)
                         - sdRoundBox(p - float2(0.0, eps), halfSize, uRadius);
                float2 n = float2(dx, dy);
                float len = length(n);
                n = len > 0.0001 ? n / len : float2(0.0, -1.0);

                float2 uv = fragCoord / max(uSize, float2(1.0));

                // 1) 极清透水晶玻璃基色（低不透明度，让底下弯曲折射的文字清晰透出）
                float3 tintCol = uIsDark > 0.5 ? float3(0.06, 0.075, 0.125) : float3(0.98, 0.99, 1.0);
                float tintAlpha = uIsDark > 0.5 ? 0.18 : 0.24;

                // 2) 极轻曲面天光（收窄去雾感，不再遮白中心区）
                float topSheen = pow(clamp(1.0 - uv.y * 2.8, 0.0, 1.0), 2.6) * (uIsDark > 0.5 ? 0.055 : 0.16);
                float bottomBounce = pow(clamp((uv.y - 0.78) / 0.22, 0.0, 1.0), 2.2) * (uIsDark > 0.5 ? 0.04 : 0.08);

                // 3) 锐利细腻的菲涅尔玻璃折光刃口（左上主高光 + 右下反光）
                float rimMask = clamp(1.0 - edgeDist / 2.2, 0.0, 1.0);
                float sharpEdge = clamp(1.0 - edgeDist / 1.15, 0.0, 1.0);
                float lightDir1 = clamp(dot(n, normalize(float2(-0.38, -0.92))), 0.0, 1.0);
                float lightDir2 = clamp(dot(n, normalize(float2(0.42, 0.91))), 0.0, 1.0);

                float fresnel = (0.14 + 0.86 * pow(lightDir1, 1.6)) * sharpEdge
                              + 0.42 * pow(lightDir2, 1.8) * rimMask;
                float rimStrength = uIsDark > 0.5 ? 0.48 : 0.82;

                // 4) 边缘折射环带的细腻棱镜冷暖色散
                float prismBand = smoothstep(uRim * 0.45, 0.8, edgeDist) * (1.0 - smoothstep(1.0, 0.0, edgeDist));
                float3 prismTint = float3(
                    0.82 + 0.28 * clamp(-n.x - n.y, 0.0, 1.0),
                    0.92 + 0.08 * clamp(n.y, 0.0, 1.0),
                    0.98 + 0.28 * clamp(n.x + n.y, 0.0, 1.0)
                );

                // 5) 极轻内侧厚度微光，保留玻璃立体鼓起感但不发灰
                float innerBand = smoothstep(0.0, 3.0, edgeDist) * (1.0 - smoothstep(3.0, uRim * 0.6, edgeDist));
                float innerGlow = innerBand * (uIsDark > 0.5 ? 0.035 : 0.07);

                float highlight = topSheen + bottomBounce + fresnel * rimStrength + innerGlow;
                float3 finalCol = mix(tintCol, prismTint, clamp(fresnel * 0.78 + prismBand * 0.22, 0.0, 1.0));
                finalCol = clamp(finalCol + float3(highlight * 0.95), float3(0.0), float3(1.0));
                float finalAlpha = clamp(tintAlpha + highlight * 0.68, 0.0, 0.86);

                // Skia SkSL 返回预乘 Alpha (premultiplied)
                return half4(half3(finalCol * finalAlpha), half(finalAlpha));
            }
            """;

        private static readonly SKRuntimeEffect? s_dispEffect;
        private static readonly SKRuntimeEffect? s_surfaceEffect;

        static GlassShaderCache()
        {
            s_dispEffect = SKRuntimeEffect.CreateShader(DisplacementSksl, out var dispErr);
            if (s_dispEffect is null)
                Serilog.Log.Warning("LiquidGlass displacement SkSL compile failed: {Error}", dispErr);

            s_surfaceEffect = SKRuntimeEffect.CreateShader(SurfaceSksl, out var surfErr);
            if (s_surfaceEffect is null)
                Serilog.Log.Warning("LiquidGlass surface SkSL compile failed: {Error}", surfErr);
        }

        private readonly record struct Key(int W, int H, int R, int Blur10, int Scale10, int Rim10, bool Dark);

        public sealed class Entry : IDisposable
        {
            public required SKRoundRect ClipRoundRect { get; init; }
            public required SKPaint OuterStrokePaint { get; init; }
            public SKPaint? FallbackTintPaint { get; init; }
            public SKImageFilter? BackdropFilter { get; init; }
            public SKPaint? SurfacePaint { get; init; }
            public SKShader? SurfaceShader { get; init; }

            public void Dispose()
            {
                ClipRoundRect.Dispose();
                OuterStrokePaint.Dispose();
                FallbackTintPaint?.Dispose();
                BackdropFilter?.Dispose();
                SurfacePaint?.Dispose();
                SurfaceShader?.Dispose();
            }
        }

        private static Key _lastKey;
        private static Entry? _lastEntry;

        public static Entry Get(float w, float h, float r, float blurSigma, float refractionScale, float rimWidth, bool isDark)
        {
            var key = new Key(
                (int)MathF.Round(w),
                (int)MathF.Round(h),
                (int)MathF.Round(r),
                (int)MathF.Round(blurSigma * 10f),
                (int)MathF.Round(refractionScale * 10f),
                (int)MathF.Round(rimWidth * 10f),
                isDark);

            if (_lastEntry is not null && _lastKey == key)
                return _lastEntry;

            _lastEntry?.Dispose();

            var crop = new SKRect(0, 0, w, h);
            SKImageFilter? backdrop = null;

            try
            {
                var blur = blurSigma > 0.1f
                    ? SKImageFilter.CreateBlur(blurSigma, blurSigma, SKShaderTileMode.Clamp)
                    : null;

                if (s_dispEffect is not null && refractionScale > 0.1f)
                {
                    var uniforms = new SKRuntimeEffectUniforms(s_dispEffect)
                    {
                        ["uSize"] = new[] { w, h },
                        ["uRadius"] = r,
                        ["uRim"] = rimWidth,
                    };
                    using var dispShader = s_dispEffect.ToShader(uniforms);
                    if (dispShader is not null)
                    {
                        using var dispFilter = SKImageFilter.CreateShader(dispShader, dither: false, cropRect: crop);
                        backdrop = SKImageFilter.CreateDisplacementMapEffect(
                            SKColorChannel.R,
                            SKColorChannel.G,
                            refractionScale,
                            dispFilter,
                            blur);
                        blur?.Dispose();
                    }
                    else
                    {
                        backdrop = blur;
                    }
                }
                else
                {
                    backdrop = blur;
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "LiquidGlass backdrop build failed; falling back to surface tint");
            }

            SKShader? surfShader = null;
            SKPaint? surfPaint = null;
            try
            {
                if (s_surfaceEffect is not null)
                {
                    var uniforms = new SKRuntimeEffectUniforms(s_surfaceEffect)
                    {
                        ["uSize"] = new[] { w, h },
                        ["uRadius"] = r,
                        ["uRim"] = rimWidth,
                        ["uIsDark"] = isDark ? 1.0f : 0.0f,
                    };
                    surfShader = s_surfaceEffect.ToShader(uniforms);
                    if (surfShader is not null)
                    {
                        surfPaint = new SKPaint
                        {
                            Shader = surfShader,
                            IsAntialias = true,
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "LiquidGlass surface shader build failed");
            }

            _lastKey = key;
            _lastEntry = new Entry
            {
                ClipRoundRect = new SKRoundRect(crop, r, r),
                OuterStrokePaint = new SKPaint
                {
                    Color = isDark ? new SKColor(0, 0, 0, 96) : new SKColor(16, 24, 40, 28),
                    Style = SKPaintStyle.Stroke,
                    StrokeWidth = 0.8f,
                    IsAntialias = true,
                },
                FallbackTintPaint = surfPaint is null
                    ? new SKPaint
                    {
                        Color = isDark ? new SKColor(22, 26, 40, 118) : new SKColor(255, 255, 255, 148),
                        Style = SKPaintStyle.Fill,
                        IsAntialias = true,
                    }
                    : null,
                BackdropFilter = backdrop,
                SurfaceShader = surfShader,
                SurfacePaint = surfPaint,
            };
            return _lastEntry;
        }
    }
}
