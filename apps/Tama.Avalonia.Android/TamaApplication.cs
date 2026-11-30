using Android.App;
using Android.Content;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Microsoft.Extensions.DependencyInjection;
using Tama.Avalonia.Android.Platforms;
using Tama.Avalonia.Services;
using Tama.Core.Interfaces;
using Tama.Services.Sync;

namespace Tama.Avalonia.Android;

/// <summary>
/// Android 应用入口（支持无头低功耗冷启动）：
///   · 当系统仅拉起 <see cref="TamaCredentialProviderService"/> 或 <see cref="TamaAutofillService"/> 时，
///     <see cref="CustomizeAppBuilder"/> 不加载 AppHost / XAML / ShellView / SyncWorker，确保毫秒级响应、
///     不会撞上 Android Credential Manager 的冷启动超时；
///   · 真正进入 <see cref="TamaCredentialProviderActivity"/>（需要解锁与签名）时，仅按需构建轻量的非 UI Host；
///   · 只有用户点开 <see cref="MainActivity"/> 时，才调用 <see cref="EnsureUiInitialized"/> 构建完整 Avalonia UI。
/// </summary>
[Application]
public class TamaApplication : AvaloniaAndroidApplication<App>
{
    private static readonly object s_hostGate = new();
    private static ScreenOffReceiver? s_screenOffReceiver;

    protected TamaApplication(nint javaReference, JniHandleOwnership transfer)
        : base(javaReference, transfer)
    {
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        App.DeferMobileUi = true;
        return base.CustomizeAppBuilder(builder).WithInterFont();
    }

    /// <summary>
    /// 按需构建非 UI 主机（DI + 加密 SQLite + 生物识别 + 原生通行密钥服务），线程安全且幂等。
    /// 初始将 <see cref="SyncWorker"/> 置于后台零轮询态，只有 <see cref="MainActivity"/> 回到前台时才开启 5 秒队列轮询。
    /// </summary>
    public static AppEnvironment EnsureHostEnvironment()
    {
        if (App.HostEnvironment is { } existing)
            return existing;

        lock (s_hostGate)
        {
            if (App.HostEnvironment is { } alreadyBuilt)
                return alreadyBuilt;

            var environment = AppHost.Build(services =>
            {
                // 生物识别：AndroidKeyStore 里的 AES 密钥加密主密码 + BiometricPrompt（指纹/面容，
                // 无硬件时降级锁屏 PIN）验证。与 Windows 头的 Windows Hello 一一对应。
                // 千万别在这里退回 Null 实现：那等于"指纹入口不存在"，而且不会报错——
                // 正是 Windows Hello 当年被 TryAdd 兜底盖掉的那种静默故障（CLAUDE.md 陷阱 19）。
                services.AddSingleton<IBiometricService, AndroidBiometricService>();
                services.AddSingleton<IPasskeyPlatformService, AndroidPasskeyPlatformService>();
                services.AddSingleton<INativePasskeyProviderService, AndroidNativePasskeyService>();
                services.AddSingleton<IExportFileService, AndroidExportFileService>();
            });

            // 默认先进入后台零轮询模式；打开 MainActivity 切到前台后会由 PlatformHooks.NotifyAppResumed() 恢复前台节拍
            environment.Host.Services.GetRequiredService<SyncWorker>().SetBackgroundState(true);
            App.AttachEnvironment(environment);
            EnsureScreenOffReceiverRegistered();
            return environment;
        }
    }

    /// <summary>由 <see cref="MainActivity.OnCreate"/> 调用：确保 Host 与 Avalonia 主界面均已就绪。</summary>
    public static void EnsureUiInitialized()
    {
        EnsureHostEnvironment();
        App.EnsureMobileUiInitialized();
    }

    private static void EnsureScreenOffReceiverRegistered()
    {
        if (s_screenOffReceiver is not null) return;
        try
        {
            var receiver = new ScreenOffReceiver();
            var filter = new IntentFilter(Intent.ActionScreenOff);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                global::Android.App.Application.Context.RegisterReceiver(receiver, filter, ReceiverFlags.NotExported);
            else
                global::Android.App.Application.Context.RegisterReceiver(receiver, filter);
            s_screenOffReceiver = receiver;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to register application-level screen-off receiver");
        }
    }

    private sealed class ScreenOffReceiver : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            if (intent?.Action != Intent.ActionScreenOff) return;

            if (PlatformHooks.SystemLockRequested is not null)
            {
                PlatformHooks.NotifySystemLock("屏幕已锁定，保险库已自动锁定");
                return;
            }

            // 无头模式（未打开 MainActivity、仅通过通行密钥解锁过）：息屏同样必须清零根密钥
            try
            {
                App.HostEnvironment?.Host.Services.GetService<IAuthSession>()?.Lock();
            }
            catch
            {
                // 忽略息屏清理异常
            }
        }
    }
}
