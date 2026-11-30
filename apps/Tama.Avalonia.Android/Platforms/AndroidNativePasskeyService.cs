using System.Runtime.Versioning;
using Android.Content;
using Android.Provider;
using Tama.Core.Interfaces;

namespace Tama.Avalonia.Android.Platforms;

/// <summary>
/// Android 14+ 系统原生通行密钥提供程序状态查询与设置页跳转。
///
/// 与 Windows 11 的差异：
///   · Android 侧通过 Manifest 声明 <see cref="TamaCredentialProviderService"/>，安装后系统即自动发现，
///     无需应用内手动“注册 / 同步 / 取消注册”；
///   · 启用与否由用户在系统「密码、通行密钥和账号」中开关，这里用
///     <see cref="global::Android.Credentials.CredentialManager.IsEnabledCredentialProviderService"/> 实时查询，
///     并提供一键直达系统设置页的入口。
/// </summary>
public sealed class AndroidNativePasskeyService : INativePasskeyProviderService
{
    public bool IsPlatformSupported => OperatingSystem.IsAndroidVersionAtLeast(34);

    public bool SupportsManualRegistration => false;

    public NativePasskeyStatus GetStatus()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            return new NativePasskeyStatus(
                NativePasskeyState.Unsupported,
                "需要 Android 14（API 34）及以上版本支持系统原生通行密钥");
        }

        return GetStatusApi34();
    }

    [SupportedOSPlatform("android34.0")]
    private static NativePasskeyStatus GetStatusApi34()
    {
        try
        {
            var context = AndroidPlatform.Context;
            var cm = context.GetSystemService(Context.CredentialService) as global::Android.Credentials.CredentialManager;
            if (cm is null)
            {
                return new NativePasskeyStatus(
                    NativePasskeyState.Unsupported,
                    "当前系统未提供 Credential Manager 服务");
            }

            var component = new ComponentName(context.PackageName!, TamaCredentialProviderService.ServiceName);
            var enabled = cm.IsEnabledCredentialProviderService(component);
            return enabled
                ? new NativePasskeyStatus(
                    NativePasskeyState.Enabled,
                    "已在 Android 系统中启用为通行密钥提供程序",
                    "在浏览器与应用创建或登录通行密钥时可直接选择 Tama。")
                : new NativePasskeyStatus(
                    NativePasskeyState.DisabledInSettings,
                    "已声明为系统通行密钥服务，尚未在系统设置中开启",
                    "请点击下方「打开系统设置」，在「密码、通行密钥和账号」中勾选 Tama。");
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to query Android CredentialManager enabled state");
            return new NativePasskeyStatus(
                NativePasskeyState.DisabledInSettings,
                "无法自动检测系统通行密钥开关状态",
                "请点击下方「打开系统设置」，确认 Tama 已在「密码、通行密钥和账号」中开启。");
        }
    }

    public Task<NativePasskeyActionResult> RegisterAsync(IReadOnlyList<PasskeySyncItem> credentials) =>
        Task.FromResult(new NativePasskeyActionResult(true, "Android 端已自动声明，请在系统设置中开启"));

    public Task<NativePasskeyActionResult> UpdateRegistrationAsync() =>
        Task.FromResult(new NativePasskeyActionResult(true, "Android 端无需手动更新注册"));

    public Task<NativePasskeyActionResult> UnregisterAsync() =>
        Task.FromResult(new NativePasskeyActionResult(false, "请在 Android 系统设置中关闭 Tama 通行密钥开关"));

    public Task<NativePasskeyActionResult> SyncCredentialsAsync(IReadOnlyList<PasskeySyncItem> credentials) =>
        Task.FromResult(new NativePasskeyActionResult(true, "Android 端按需从保险库实时查询通行密钥，无需手动同步"));

    public void OpenSystemSettings()
    {
        var context = AndroidPlatform.Context;
        if (OperatingSystem.IsAndroidVersionAtLeast(34) && TryStartCredentialProviderSettings(context))
            return;

        TryStartAction(context, Settings.ActionSyncSettings);
    }

    private const string ActionCredentialProvider = "android.settings.CREDENTIAL_PROVIDER";

    [SupportedOSPlatform("android34.0")]
    private static bool TryStartCredentialProviderSettings(Context context)
    {
        try
        {
            var intent = new Intent(
                ActionCredentialProvider,
                global::Android.Net.Uri.Parse("package:" + context.PackageName));
            intent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(intent);
            return true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "ACTION_CREDENTIAL_PROVIDER intent with package URI failed, trying generic fallback");
        }

        try
        {
            var fallback = new Intent(ActionCredentialProvider);
            fallback.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(fallback);
            return true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Generic ACTION_CREDENTIAL_PROVIDER intent failed");
            return false;
        }
    }

    private static void TryStartAction(Context context, string action)
    {
        try
        {
            var intent = new Intent(action);
            intent.AddFlags(ActivityFlags.NewTask);
            context.StartActivity(intent);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Failed to open Android settings action {Action}", action);
            try
            {
                var fallback = new Intent(Settings.ActionSettings);
                fallback.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(fallback);
            }
            catch
            {
                // 忽略最后兜底失败
            }
        }
    }
}
