using Avalonia.Media.Imaging;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Microsoft.Extensions.DependencyInjection;
using Tama.Avalonia.Services;
using Tama.Avalonia.ViewModels;
using Tama.Avalonia.Views;
using Tama.Services.Sync;

namespace Tama.Avalonia;

public partial class App : Application
{
    /// <summary>平台头在建好主机后塞进来（桌面头的 <c>Program.Main</c> / Android 的 Application）。</summary>
    public static AppEnvironment? HostEnvironment { get; set; }

    /// <summary>
    /// Android 端无头冷启动开关：系统仅唤醒 <c>CredentialProviderService</c> / <c>AutofillService</c> 时，
    /// 推迟加载 <c>App.axaml</c> 样式、构建 <c>ShellView</c> 与执行自动生物识别轮询，
    /// 直到用户真正打开 <c>MainActivity</c> 才调用 <see cref="EnsureMobileUiInitialized"/> 按需建 UI。
    /// </summary>
    public static bool DeferMobileUi { get; set; }

    private bool _xamlLoaded;
    private bool _mobileUiInitialized;

    public override void Initialize()
    {
        if (DeferMobileUi) return;
        EnsureXamlLoaded();
    }

    private void EnsureXamlLoaded()
    {
        if (_xamlLoaded) return;
        _xamlLoaded = true;
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (DeferMobileUi && ApplicationLifetime is ISingleViewApplicationLifetime)
        {
            // Android 无头冷启动路径：此时不建 ShellView / 不触碰 AppHost，保证 CredMan 冷唤醒毫秒级响应
            base.OnFrameworkInitializationCompleted();
            return;
        }

        InitializeInteractiveUi();
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Android <c>MainActivity.OnCreate</c> 在挂接 AvaloniaView 之前调用，按需完成完整 UI 初始化。</summary>
    public static void EnsureMobileUiInitialized()
    {
        if (Current is App app)
            app.InitializeMobileUiOnce();
    }

    private void InitializeMobileUiOnce()
    {
        if (_mobileUiInitialized) return;
        _mobileUiInitialized = true;
        EnsureXamlLoaded();
        InitializeInteractiveUi();
    }

    private void InitializeInteractiveUi()
    {
        var env = HostEnvironment
                  ?? throw new InvalidOperationException("AppHost.Build 必须先于 Avalonia 启动执行。");

        var services = env.Host.Services;
        services.GetRequiredService<ThemeService>().Initialize();
        var autoLock = services.GetRequiredService<AutoLockService>();
        var syncWorker = services.GetRequiredService<SyncWorker>();

        var clipboard = services.GetRequiredService<ClipboardService>();
        var shell = new ShellViewModel(env.Session, services.GetRequiredService<ThemeService>(),
            services.GetRequiredService<ShellAccessor>(), autoLock, clipboard);

        PlatformHooks.SystemLockRequested = autoLock.TriggerSystemLock;
        PlatformHooks.AppResumed = () =>
        {
            syncWorker.SetBackgroundState(false);
            autoLock.EvaluateNow();
            shell.OnAppResumed();
        };
        PlatformHooks.AppBackgrounded = () =>
        {
            autoLock.OnBackgrounded();
            syncWorker.SetBackgroundState(true);
        };

        // 剪贴板与文件选择器要用 TopLevel；两种生命周期取值方式不同，收在一个 lambda 里
        TopLevel? CurrentTopLevel() => ApplicationLifetime switch
        {
            IClassicDesktopStyleApplicationLifetime desktop => desktop.MainWindow,
            ISingleViewApplicationLifetime single => single.MainView is { } view ? TopLevel.GetTopLevel(view) : null,
            _ => null,
        };

        services.GetRequiredService<ClipboardService>().TopLevelProvider = CurrentTopLevel;
        services.GetRequiredService<DialogService>().TopLevelProvider = CurrentTopLevel;
        // 对话框在手机上是底部抽屉、桌面是居中卡片，判定跟外壳一致
        services.GetRequiredService<DialogService>().IsCompactProvider = () => shell.IsCompact;

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktopLifetime)
        {
            var window = new MainWindow { DataContext = shell };
            desktopLifetime.MainWindow = window;
            AttachActivityTracking(window, autoLock);
            window.Activated += (_, _) =>
            {
                autoLock.EvaluateNow();
                shell.OnAppResumed();
            };

            // 窄窗口切换成单栏（与手机同一套布局），阈值和 Blazor 版的 640px 断点不是一回事：
            // 这里是"列表 340 + 详情最少 420"的物理下限。
            void UpdateCompact() => shell.IsCompact = window.Bounds.Width < 780;
            window.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.BoundsProperty) UpdateCompact();
            };

            // 切主题（侧栏那颗按钮 / 设置页）时标题栏跟着重新上色，
            // 否则会出现"内容变浅色、标题栏还是深色"的割裂
            if (Application.Current is { } app)
                app.ActualThemeVariantChanged += (_, _) => PlatformHooks.WindowChrome(window);
            window.Opened += async (_, _) =>
            {
                UpdateCompact();

                // 沉浸式标题栏：把系统 caption / 边框染成主题色（平台头实现，没实现就是空操作）
                PlatformHooks.WindowChrome(window);
                // 挂上系统锁屏 / 休眠监听（桌面 Windows 平台头实现）
                PlatformHooks.SystemLockMonitor(window, autoLock.TriggerSystemLock);

                await shell.InitializeAsync();
#if DEBUG
                await SnapshotAutomation.CaptureAsync(window, shell, desktopLifetime);
#endif
            };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            // Android / 移动：单视图宿主，布局按窄屏处理
            shell.IsCompact = true;
            var singleViewRoot = new ShellView { DataContext = shell };
            singleView.MainView = singleViewRoot;
            AttachActivityTracking(singleViewRoot, autoLock);

            // 挂到可视树之后才能拿到 TopLevel / InsetsManager
            singleViewRoot.AttachedToVisualTree += (_, _) => ConfigureMobileInsets(singleViewRoot);

            _ = shell.InitializeAsync();
        }
    }

    /// <summary>
    /// 手机上的 edge-to-edge（2026-11-14）。
    ///
    /// 用 Avalonia 12 自己的 <see cref="IInsetsManager"/>，**不要**再在 Android 头里手搓
    /// <c>SetDecorFitsSystemWindows</c> + 自研 insets listener：
    ///   · <c>DisplayEdgeToEdgePreference = true</c> 让窗口画到系统栏底下（Android 15+ 默认也是这个）；
    ///   · <c>SystemBarColor</c> 必须给**实色**（= 应用底色）。已知问题：edge-to-edge 打开时给
    ///     Transparent 不生效，系统栏会停在半透明黑——表现就是"状态栏一条纯黑、不沉浸"；
    ///   · 真实安全区从 <c>SafeAreaPadding</c> 取（旋转/手势条显隐都会变），写进 SafeArea 给壳用，
    ///     这样不用再在 XAML 里写死 24；
    ///   · 同时把 <c>AutoSafeAreaPadding</c> 关掉：边距由壳自己按 SafeArea 给，避免被加两遍。
    /// </summary>
    private void ConfigureMobileInsets(Control root)
    {
        if (TopLevel.GetTopLevel(root) is not { } topLevel) return;
        if (topLevel.InsetsManager is not { } insets) return;

        try
        {
            insets.DisplayEdgeToEdgePreference = true;

            // ⚠ 单位陷阱（2026-11-14 实测两次）：
            //   ① Android 上 InsetsManager.SafeAreaPadding 给的是**物理像素**，而 Avalonia 布局用 DIP，
            //      必须除以 RenderScaling，否则 2.6x 屏上顶部多让出两倍多；
            //   ② **RenderScaling 在首帧之前是 1**（AttachedToVisualTree 阶段还没算出来），
            //      把 1 缓存下来 → 冷启动第一屏就是"顶部一大截空白"，要等转一次屏
            //      （SafeAreaChanged 再次触发 / scaling 已就绪）才对。用户实测就是这个症状。
            //   所以：**每次都用当时的 RenderScaling**，并在首帧布局完成后补算一次。
            // 单位换算 + 可信度兜底：
            //   · Android 实测 SafeAreaPadding 给的是**物理像素**（84 / 84），而布局用 DIP；
            //   · 但个别版本/阶段它又可能已经是 DIP —— 用"系统栏不可能高于 48dp"这条常识判断：
            //     超过 48 才当像素除以 RenderScaling，否则原样用；
            //   · 最后再 clamp 到 [0,48]，这样无论 RenderScaling 什么时候才就绪（首帧是 1），
            //     都不会出现"顶部空一大截、转一次屏才对"。
            static double ToDip(double value, double scaling)
            {
                if (value <= 0) return 0;
                var dip = value > 48 && scaling > 1 ? value / scaling : value;
                return Math.Clamp(dip, 0, 48);
            }

            void ApplySafeArea(Thickness pad)
            {
                var scaling = topLevel.RenderScaling;
                if (scaling <= 0) scaling = 1;
                SafeArea.Update(ToDip(pad.Top, scaling), ToDip(pad.Bottom, scaling));
            }

            ApplySafeArea(insets.SafeAreaPadding);
            insets.SafeAreaChanged += (_, e) => ApplySafeArea(e.SafeAreaPadding);

            // 首帧之后 RenderScaling 才可信：补一次后立即退订，避免后续每次滚动布局更新都空跑回调
            void OnLayoutUpdated(object? _, EventArgs __)
            {
                root.LayoutUpdated -= OnLayoutUpdated;
                ApplySafeArea(insets.SafeAreaPadding);
            }

            root.LayoutUpdated += OnLayoutUpdated;

            ApplySystemBarColor(insets);
            ActualThemeVariantChanged += (_, _) => ApplySystemBarColor(insets);

            // 边距**由壳自己给**（PageHost 的 Margin / 底栏的 Margin），
            // 所以关掉 Avalonia 的自动安全区 padding，避免加两遍。
            // 这样窗口背景铺满整屏（状态栏/手势条区域就是我们自己的底色），内容按真实 insets 让位。
            TopLevel.SetAutoSafeAreaPadding(root, false);

            Serilog.Log.Information("Mobile insets: edgeToEdge={Edge}, safeArea={Safe}, scaling={Scaling}",
                insets.DisplaysEdgeToEdge, insets.SafeAreaPadding, topLevel.RenderScaling);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Configure mobile insets failed");
        }
    }

    /// <summary>系统栏颜色 = 应用底色（给 Transparent 在 edge-to-edge 下不生效，见上面的注释）。</summary>
    private void ApplySystemBarColor(IInsetsManager insets)
    {
        var light = ActualThemeVariant == ThemeVariant.Light;
        insets.SystemBarColor = Color.Parse(light ? "#F4F5FA" : "#0D0E14");
    }

    /// <summary>
    /// 在根控件上走隧道监听全部用户交互，刷新无操作自动锁定计时器（handledEventsToo = true，
    /// 避免被 TextBox / Button 消费掉的按键与点击漏记）。
    /// </summary>
    private static void AttachActivityTracking(InputElement root, AutoLockService autoLock)
    {
        // 只挂 Tunnel（避免 Tunnel|Bubble 每次触控/移动触发两遍）
        root.AddHandler(InputElement.PointerPressedEvent, (_, _) => autoLock.RecordActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
        root.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => autoLock.RecordActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
        root.AddHandler(InputElement.KeyDownEvent, (_, _) => autoLock.RecordActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
        root.AddHandler(InputElement.TextInputEvent, (_, _) => autoLock.RecordActivity(), RoutingStrategies.Tunnel, handledEventsToo: true);
        root.AddHandler(InputElement.PointerMovedEvent, (_, _) => autoLock.RecordPointerMove(), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>桌面头在窗口出现前调用一次，保证 <c>ThemeVariant</c> 在首帧就正确。</summary>
    public static void AttachEnvironment(AppEnvironment env) => HostEnvironment = env;

    /// <summary>保留给测试/调试：把当前主题强制成某个变体。</summary>
    public void ApplyTheme(ThemeVariant variant) => RequestedThemeVariant = variant;
}
