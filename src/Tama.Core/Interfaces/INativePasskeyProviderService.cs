namespace Tama.Core.Interfaces;

/// <summary>Windows 原生通行密钥提供程序（WebAuthn Plugin API）的状态。</summary>
public enum NativePasskeyState
{
    /// <summary>当前平台或系统版本不支持（非 Windows 或系统低于 Win11 24H2 26100.6725）。</summary>
    Unsupported = 0,
    /// <summary>系统支持，但当前进程缺少 Package Identity（需通过 Sparse Package / MSIX 注册身份）。</summary>
    NeedsPackaging = 1,
    /// <summary>具备包身份，但尚未向 Windows 注册为通行密钥提供程序。</summary>
    NotRegistered = 2,
    /// <summary>已向 Windows 注册，但用户尚未在「设置 → 账户 → 通行密钥 → 高级选项」里开启开关。</summary>
    DisabledInSettings = 3,
    /// <summary>已注册且已在系统设置中开启，可直接在浏览器与桌面应用中免插件使用。</summary>
    Enabled = 4,
}

public sealed record NativePasskeyStatus(
    NativePasskeyState State,
    string Summary,
    string? Detail = null,
    int SyncedCredentialCount = 0);

public sealed record NativePasskeyActionResult(
    bool Success,
    string Message,
    int HResult = 0);

/// <summary>同步给系统通行密钥选择器的单条凭据元数据（不含私钥）。</summary>
public sealed record PasskeySyncItem(
    byte[] CredentialId,
    string RpId,
    string RpName,
    byte[] UserId,
    string UserName,
    string UserDisplayName);

/// <summary>
/// 系统级原生通行密钥提供程序抽象（Windows 11 WebAuthn Plugin API）。
/// 非 Windows 平台或测试宿主使用默认 Null 实现（返回 Unsupported，所有操作为安全空操作）。
/// </summary>
public interface INativePasskeyProviderService
{
    /// <summary>是否应在界面上展示系统原生通行密钥管理卡片（Windows 11 / Android 14+ 为 true）。</summary>
    bool IsPlatformSupported { get; }

    /// <summary>
    /// 平台是否需要应用内手动注册/同步/取消注册（Windows 11 WebAuthn Plugin 需要；
    /// Android 14+ 通过 Manifest 声明并由用户在系统设置直接启用，无需手动注册/同步）。
    /// </summary>
    bool SupportsManualRegistration => true;

    /// <summary>查询当前注册/启用状态及系统缓存中的凭据数。</summary>
    NativePasskeyStatus GetStatus();

    /// <summary>向 Windows 注册 Tama 为原生通行密钥提供程序，并在成功后自动同步凭据元数据。</summary>
    Task<NativePasskeyActionResult> RegisterAsync(IReadOnlyList<PasskeySyncItem> credentials);

    /// <summary>更新系统侧的提供程序元数据（名称、图标、支持的算法等）。</summary>
    Task<NativePasskeyActionResult> UpdateRegistrationAsync();

    /// <summary>从 Windows 取消注册 Tama 通行密钥提供程序。</summary>
    Task<NativePasskeyActionResult> UnregisterAsync();

    /// <summary>全量同步本机可用通行密钥元数据到 Windows 系统缓存（用于原生自动填充与选择器）。</summary>
    Task<NativePasskeyActionResult> SyncCredentialsAsync(IReadOnlyList<PasskeySyncItem> credentials);

    /// <summary>打开 Windows 系统设置「通行密钥 → 高级选项」（ms-settings:passkeys-advancedoptions）。</summary>
    void OpenSystemSettings();
}
