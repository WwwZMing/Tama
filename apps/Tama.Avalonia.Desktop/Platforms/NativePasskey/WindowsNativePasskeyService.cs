using System.Runtime.InteropServices;
using System.Text;
using Serilog;
using Tama.Core.Interfaces;
using Tama.Services.WebAuthn;

namespace Tama.Avalonia.Desktop.Platforms.NativePasskey;

/// <summary>
/// Windows 11 原生通行密钥提供程序管理服务：
///   · 探测系统 API 支持与包身份（Sparse Package / MSIX）；
///   · 注册 / 更新 / 取消注册 Tama 通行密钥提供程序（WebAuthNPluginAddAuthenticator）；
///   · 同步本机通行密钥元数据到 Windows 系统缓存（WebAuthNPluginAuthenticatorAddCredentials），
///     让浏览器与系统原生弹窗免插件直接展示 Tama 中的通行密钥；
///   · 一键跳转 Windows 设置「通行密钥 → 高级选项」。
/// </summary>
public sealed class WindowsNativePasskeyService : INativePasskeyProviderService
{
    private const string PluginDisplayName = "Tama";
    private const string PluginRpId = "tama.local";

    // Tama 品牌矢量图标（SVG 1.1，与 assets/brand/appicon.svg 一致），用于 Windows 设置与原生通行密钥弹窗展示
    private static readonly string TamaLogoSvgBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(
        """<svg xmlns="http://www.w3.org/2000/svg" version="1.1" width="512" height="512" viewBox="0 0 512 512"><defs><linearGradient id="g" gradientUnits="userSpaceOnUse" x1="70" y1="50" x2="450" y2="470"><stop offset="0%" stop-color="#6366f1"/><stop offset="100%" stop-color="#8b5cf6"/></linearGradient></defs><rect x="0" y="0" width="512" height="512" rx="112" fill="url(#g)"/><g fill="none" stroke="#ffffff" stroke-linecap="round" stroke-linejoin="round"><path stroke-width="23.5" d="M 391.7 168.5 A 161.5 161.5 0 1 1 364.2 136.0"/><path stroke-width="16.5" d="M 364.2 136.0 L 331.4 136.0 L 331.4 253"/></g><circle cx="256" cy="405.75" r="9" fill="#ffffff"/></svg>"""));

    private static readonly ILogger Log = Serilog.Log.ForContext<WindowsNativePasskeyService>();

    public bool IsPlatformSupported => OperatingSystem.IsWindows();

    public NativePasskeyStatus GetStatus()
    {
        if (!WebAuthnPluginNative.IsPluginApiAvailable())
        {
            return new NativePasskeyStatus(
                NativePasskeyState.Unsupported,
                "系统版本暂不支持原生通行密钥提供程序",
                "需要 Windows 11 24H2（Build 26100.6725）或更高版本。");
        }

        if (!WebAuthnPluginNative.HasPackageIdentity(out var packageFullName))
        {
            return new NativePasskeyStatus(
                NativePasskeyState.NeedsPackaging,
                "尚未挂接 Windows 包身份",
                "Windows 要求原生通行密钥提供程序以 Sparse Package / MSIX 身份运行；运行 scripts/register-windows-passkey-pkg.ps1 注册身份后再重启 Tama。");
        }

        var hr = WebAuthnPluginNative.WebAuthNPluginGetAuthenticatorState(
            in WebAuthnPluginNative.TamaPluginClsid,
            out var state);

        if (hr == WebAuthnPluginNative.NTE_NOT_FOUND)
        {
            return new NativePasskeyStatus(
                NativePasskeyState.NotRegistered,
                "尚未向 Windows 注册",
                $"包身份已就绪（{packageFullName}）。点击「注册为系统提供程序」即可出现在 Windows 通行密钥设置中。");
        }

        if (hr != WebAuthnPluginNative.S_OK)
        {
            return new NativePasskeyStatus(
                NativePasskeyState.NotRegistered,
                $"无法读取系统状态（0x{hr:X8}）",
                $"包身份：{packageFullName}");
        }

        var syncedCount = TryGetCachedCredentialCount();

        return state == WebAuthnPluginNative.AUTHENTICATOR_STATE.Enabled
            ? new NativePasskeyStatus(
                NativePasskeyState.Enabled,
                "已启用（免浏览器插件）",
                $"系统缓存中已同步 {syncedCount} 枚通行密钥，可在 Edge / Chrome / 系统应用中直接使用。",
                syncedCount)
            : new NativePasskeyStatus(
                NativePasskeyState.DisabledInSettings,
                "已注册，等待在 Windows 设置中开启",
                "请点「打开 Windows 设置」，在「通行密钥 → 高级选项」里打开 Tama 开关。",
                syncedCount);
    }

    public Task<NativePasskeyActionResult> RegisterAsync(IReadOnlyList<PasskeySyncItem> credentials)
    {
        return Task.Run(() => RegisterCore(credentials));
    }

    private unsafe NativePasskeyActionResult RegisterCore(IReadOnlyList<PasskeySyncItem> credentials)
    {
            if (!WebAuthnPluginNative.IsPluginApiAvailable())
                return new NativePasskeyActionResult(false, "当前 Windows 版本不支持 WebAuthn Plugin API");

            if (!WebAuthnPluginNative.HasPackageIdentity(out _))
                return new NativePasskeyActionResult(false, "当前进程缺少 Package Identity，请先运行注册脚本挂接 Sparse Package 并重启 Tama");

            var authInfo = NativePasskeyEngine.BuildAuthenticatorGetInfoCbor();
            var clsid = WebAuthnPluginNative.TamaPluginClsid;

            IntPtr namePtr = IntPtr.Zero;
            IntPtr rpIdPtr = IntPtr.Zero;
            IntPtr lightSvgPtr = IntPtr.Zero;
            IntPtr darkSvgPtr = IntPtr.Zero;
            IntPtr responsePtr = IntPtr.Zero;

            try
            {
                namePtr = Marshal.StringToHGlobalUni(PluginDisplayName);
                rpIdPtr = Marshal.StringToHGlobalUni(PluginRpId);
                lightSvgPtr = Marshal.StringToHGlobalUni(TamaLogoSvgBase64);
                darkSvgPtr = Marshal.StringToHGlobalUni(TamaLogoSvgBase64);

                fixed (byte* pAuthInfo = authInfo)
                {
                    var options = new WebAuthnPluginNative.WEBAUTHN_PLUGIN_ADD_AUTHENTICATOR_OPTIONS
                    {
                        pwszAuthenticatorName = namePtr,
                        rclsid = new IntPtr(&clsid),
                        pwszPluginRpId = rpIdPtr,
                        pwszLightThemeLogoSvg = lightSvgPtr,
                        pwszDarkThemeLogoSvg = darkSvgPtr,
                        cbAuthenticatorInfo = (uint)authInfo.Length,
                        pbAuthenticatorInfo = new IntPtr(pAuthInfo),
                        cSupportedRpIds = 0,
                        ppwszSupportedRpIds = IntPtr.Zero,
                    };

                    var hr = WebAuthnPluginNative.WebAuthNPluginAddAuthenticator(in options, out responsePtr);
                    if (hr == WebAuthnPluginNative.NTE_EXISTS)
                    {
                        Log.Information("Tama passkey plugin already registered; updating details");
                        var updated = UpdateRegistrationCore();
                        if (!updated.Success) return updated;
                    }
                    else if (hr != WebAuthnPluginNative.S_OK)
                    {
                        Log.Warning("WebAuthNPluginAddAuthenticator failed: 0x{Hr:X8}", hr);
                        return new NativePasskeyActionResult(false, $"注册失败（HRESULT 0x{hr:X8}）", hr);
                    }
                }
            }
            finally
            {
                if (responsePtr != IntPtr.Zero) WebAuthnPluginNative.WebAuthNPluginFreeAddAuthenticatorResponse(responsePtr);
                if (namePtr != IntPtr.Zero) Marshal.FreeHGlobal(namePtr);
                if (rpIdPtr != IntPtr.Zero) Marshal.FreeHGlobal(rpIdPtr);
                if (lightSvgPtr != IntPtr.Zero) Marshal.FreeHGlobal(lightSvgPtr);
                if (darkSvgPtr != IntPtr.Zero) Marshal.FreeHGlobal(darkSvgPtr);
            }

            Log.Information("Registered Tama as Windows native passkey provider");

            // 注册后顺手把已有通行密钥同步到系统缓存（未开开关时可能返回拒绝/未就绪，不视为注册失败）
            if (credentials.Count > 0)
            {
                var sync = SyncCredentialsCore(credentials);
                if (sync.Success)
                    return new NativePasskeyActionResult(true, $"已注册，并同步 {credentials.Count} 枚通行密钥元数据到系统；请在 Windows 设置中开启 Tama。");
            }

            return new NativePasskeyActionResult(true, "已向 Windows 注册 Tama；请点击「打开 Windows 设置」开启开关。");
    }

    public Task<NativePasskeyActionResult> UpdateRegistrationAsync() =>
        Task.Run(UpdateRegistrationCore);

    private unsafe NativePasskeyActionResult UpdateRegistrationCore()
    {
        var authInfo = NativePasskeyEngine.BuildAuthenticatorGetInfoCbor();
        var clsid = WebAuthnPluginNative.TamaPluginClsid;

        IntPtr namePtr = IntPtr.Zero;
        IntPtr lightSvgPtr = IntPtr.Zero;
        IntPtr darkSvgPtr = IntPtr.Zero;
        try
        {
            namePtr = Marshal.StringToHGlobalUni(PluginDisplayName);
            lightSvgPtr = Marshal.StringToHGlobalUni(TamaLogoSvgBase64);
            darkSvgPtr = Marshal.StringToHGlobalUni(TamaLogoSvgBase64);

            fixed (byte* pAuthInfo = authInfo)
            {
                var details = new WebAuthnPluginNative.WEBAUTHN_PLUGIN_UPDATE_AUTHENTICATOR_DETAILS
                {
                    pwszAuthenticatorName = namePtr,
                    rclsid = new IntPtr(&clsid),
                    rclsidNew = new IntPtr(&clsid),
                    pwszLightThemeLogoSvg = lightSvgPtr,
                    pwszDarkThemeLogoSvg = darkSvgPtr,
                    cbAuthenticatorInfo = (uint)authInfo.Length,
                    pbAuthenticatorInfo = new IntPtr(pAuthInfo),
                    cSupportedRpIds = 0,
                    ppwszSupportedRpIds = IntPtr.Zero,
                };

                var hr = WebAuthnPluginNative.WebAuthNPluginUpdateAuthenticatorDetails(in details);
                if (hr != WebAuthnPluginNative.S_OK)
                {
                    Log.Warning("WebAuthNPluginUpdateAuthenticatorDetails failed: 0x{Hr:X8}", hr);
                    return new NativePasskeyActionResult(false, $"更新提供程序信息失败（0x{hr:X8}）", hr);
                }

                return new NativePasskeyActionResult(true, "已更新 Windows 通行密钥提供程序信息");
            }
        }
        finally
        {
            if (namePtr != IntPtr.Zero) Marshal.FreeHGlobal(namePtr);
            if (lightSvgPtr != IntPtr.Zero) Marshal.FreeHGlobal(lightSvgPtr);
            if (darkSvgPtr != IntPtr.Zero) Marshal.FreeHGlobal(darkSvgPtr);
        }
    }

    public Task<NativePasskeyActionResult> UnregisterAsync()
    {
        return Task.Run(() =>
        {
            if (!WebAuthnPluginNative.IsPluginApiAvailable())
                return new NativePasskeyActionResult(false, "当前系统不支持 WebAuthn Plugin API");

            // 先清系统缓存里的凭据元数据，再移除提供程序
            _ = WebAuthnPluginNative.WebAuthNPluginAuthenticatorRemoveAllCredentials(in WebAuthnPluginNative.TamaPluginClsid);
            var hr = WebAuthnPluginNative.WebAuthNPluginRemoveAuthenticator(in WebAuthnPluginNative.TamaPluginClsid);
            if (hr != WebAuthnPluginNative.S_OK && hr != WebAuthnPluginNative.NTE_NOT_FOUND)
            {
                Log.Warning("WebAuthNPluginRemoveAuthenticator failed: 0x{Hr:X8}", hr);
                return new NativePasskeyActionResult(false, $"取消注册失败（0x{hr:X8}）", hr);
            }

            Log.Information("Unregistered Tama Windows native passkey provider");
            return new NativePasskeyActionResult(true, "已从 Windows 取消注册 Tama 通行密钥提供程序");
        });
    }

    public Task<NativePasskeyActionResult> SyncCredentialsAsync(IReadOnlyList<PasskeySyncItem> credentials) =>
        Task.Run(() => SyncCredentialsCore(credentials));

    internal NativePasskeyActionResult SyncCredentialsCore(IReadOnlyList<PasskeySyncItem> credentials)
    {
        if (!WebAuthnPluginNative.IsPluginApiAvailable() || !WebAuthnPluginNative.HasPackageIdentity(out _))
            return new NativePasskeyActionResult(false, "系统原生通行密钥环境未就绪");

        var clearHr = WebAuthnPluginNative.WebAuthNPluginAuthenticatorRemoveAllCredentials(
            in WebAuthnPluginNative.TamaPluginClsid);
        if (clearHr != WebAuthnPluginNative.S_OK
            && clearHr != WebAuthnPluginNative.NTE_NOT_FOUND
            && clearHr != WebAuthnPluginNative.ERROR_FILE_NOT_FOUND_HR)
        {
            Log.Warning("WebAuthNPluginAuthenticatorRemoveAllCredentials failed: 0x{Hr:X8}", clearHr);
            return new NativePasskeyActionResult(false, $"清理系统凭据缓存失败（0x{clearHr:X8}）", clearHr);
        }

        if (credentials.Count == 0)
            return new NativePasskeyActionResult(true, "已清空系统缓存（当前无本机通行密钥）");

        var addHr = AddCredentialsToWindows(credentials);
        if (addHr != WebAuthnPluginNative.S_OK)
        {
            Log.Warning("WebAuthNPluginAuthenticatorAddCredentials failed: 0x{Hr:X8}", addHr);
            return new NativePasskeyActionResult(false, $"同步凭据到 Windows 失败（0x{addHr:X8}）", addHr);
        }

        Log.Information("Synced {Count} passkey metadata item(s) to Windows native cache", credentials.Count);
        return new NativePasskeyActionResult(true, $"已同步 {credentials.Count} 枚通行密钥到 Windows 系统选择器");
    }

    internal static unsafe int AddCredentialsToWindows(IReadOnlyList<PasskeySyncItem> credentials)
    {
        if (credentials.Count == 0) return WebAuthnPluginNative.S_OK;

        var allocations = new List<IntPtr>(credentials.Count * 6);
        var structs = new WebAuthnPluginNative.WEBAUTHN_PLUGIN_CREDENTIAL_DETAILS[credentials.Count];
        try
        {
            for (var i = 0; i < credentials.Count; i++)
            {
                var c = credentials[i];
                var credIdPtr = AllocBytes(c.CredentialId, allocations);
                var userIdPtr = AllocBytes(c.UserId, allocations);
                var rpIdPtr = AllocString(c.RpId, allocations);
                var rpNamePtr = AllocString(string.IsNullOrWhiteSpace(c.RpName) ? c.RpId : c.RpName, allocations);
                var userNamePtr = AllocString(string.IsNullOrWhiteSpace(c.UserName) ? c.RpId : c.UserName, allocations);
                var displayNamePtr = AllocString(string.IsNullOrWhiteSpace(c.UserDisplayName) ? c.UserName : c.UserDisplayName, allocations);

                structs[i] = new WebAuthnPluginNative.WEBAUTHN_PLUGIN_CREDENTIAL_DETAILS
                {
                    cbCredentialId = (uint)c.CredentialId.Length,
                    pbCredentialId = credIdPtr,
                    pwszRpId = rpIdPtr,
                    pwszRpName = rpNamePtr,
                    cbUserId = (uint)c.UserId.Length,
                    pbUserId = userIdPtr,
                    pwszUserName = userNamePtr,
                    pwszUserDisplayName = displayNamePtr,
                };
            }

            fixed (WebAuthnPluginNative.WEBAUTHN_PLUGIN_CREDENTIAL_DETAILS* pStructs = structs)
            {
                return WebAuthnPluginNative.WebAuthNPluginAuthenticatorAddCredentials(
                    in WebAuthnPluginNative.TamaPluginClsid,
                    (uint)structs.Length,
                    new IntPtr(pStructs));
            }
        }
        finally
        {
            foreach (var ptr in allocations) Marshal.FreeHGlobal(ptr);
        }
    }

    public void OpenSystemSettings()
    {
        // 在 Sparse Package / MSIX 进程内，Process.Start(UseShellExecute=true) 启动 ms-settings:
        // 会触发 Win32 错误 759（ERROR_PROCESS_NOT_IN_JOB）；必须走 WinRT Launcher.LaunchUriAsync。
        _ = Task.Run(async () =>
        {
            try
            {
                var ok = await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:passkeys-advancedoptions"));
                if (!ok)
                    Log.Warning("Launcher.LaunchUriAsync(ms-settings:passkeys-advancedoptions) returned false");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to launch ms-settings:passkeys-advancedoptions");
            }
        });
    }

    private static int TryGetCachedCredentialCount()
    {
        try
        {
            var hr = WebAuthnPluginNative.WebAuthNPluginAuthenticatorGetAllCredentials(
                in WebAuthnPluginNative.TamaPluginClsid,
                out var count,
                out var ptr);
            if (hr == WebAuthnPluginNative.S_OK)
            {
                if (ptr != IntPtr.Zero)
                    WebAuthnPluginNative.WebAuthNPluginAuthenticatorFreeCredentialDetailsArray(count, ptr);
                return (int)count;
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Failed to query cached plugin credential count");
        }
        return 0;
    }

    private static IntPtr AllocBytes(byte[] bytes, List<IntPtr> allocations)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        allocations.Add(ptr);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return ptr;
    }

    private static IntPtr AllocString(string text, List<IntPtr> allocations)
    {
        var ptr = Marshal.StringToHGlobalUni(text);
        allocations.Add(ptr);
        return ptr;
    }
}
