using Tama.Core;
using Tama.Core.Contracts;
using Tama.Core.Interfaces;
using Tama.Data.Database;
using Tama.Services.Auth;
using Tama.Services.Bitwarden;
using Tama.Services.Bridge;
using Tama.Services.Import;
using Tama.Services.Passkey;
using Tama.Services.Passwords;
using Tama.Services.Sync;
using Tama.Services.Time;
using Tama.Services.Vault;
using Tama.Services.Watchtower;
using Tama.Services.WebAuthn;
using Microsoft.Extensions.DependencyInjection;

namespace Tama.Services;

/// <summary>
/// 领域服务的 DI 注册——Desktop 与 Android 宿主共用这一份（NativeHost 不需要）。
///
/// 宿主自己负责的部分：
///   • 平台能力：<see cref="IBiometricService"/>、<see cref="IPasskeyPlatformService"/>（Windows Hello / Android / Null 降级）
///   • 后台 Worker（<c>SyncWorker</c>）与桌面专属服务（<c>LocalBridgeServer</c>）
///     —— ⚠ **每个 UI 宿主**（桌面 / Android）都**必须** <c>AddHostedService&lt;SyncWorker&gt;()</c>：
///     它是离线写入队列唯一的消费者，漏注册的那个宿主里，离线改的东西永远推不上去
///   • 数据目录初始化：启动时先调 <see cref="AppPaths.Initialize"/>（内含旧目录迁移）
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddTamaServices(this IServiceCollection services)
    {
        // === 会话与密钥（纯内存；密钥由 AuthSessionService 在验证主密码后写入）===
        services.AddSingleton<DatabaseKeyService>();
        services.AddSingleton<DatabaseProtectionService>();
        services.AddSingleton<IVaultCrypto, VaultCryptoService>();
        services.AddSingleton<VaultAccessStore>();
        services.AddSingleton<OfflineTrustedDeviceLinkStore>();
        services.AddSingleton<IAuthSession, AuthSessionService>();
        services.AddSingleton<IBitwardenApiClient>(new BitwardenApiClient());
        // 后台同步完成的通知面：发布方在 Services、订阅方在 UI，本身无状态，刻意 Singleton
        // （架构规则 7 的"服务是 Scoped"针对领域服务；这里是个事件汇总点）
        services.AddSingleton<IVaultSyncNotifier, VaultSyncNotifier>();
        services.AddSingleton<IVaultDataChangeNotifier, VaultDataChangeNotifier>();
        // 全量拉取的进程级闸门：解锁同步 / 账号页手动同步 / 定时轮询可能落在不同 scope，必须共用一把
        services.AddSingleton<VaultSyncGate>();
        services.AddSingleton<SyncWorker>();

        // === 领域服务（具体类型；部分服务之间互相注入）===
        services.AddScoped<BitwardenAccountService>();
        services.AddScoped<AuthService>();
        services.AddScoped<VaultAccessService>();
        services.AddScoped<CipherService>();
        services.AddScoped<FolderService>();
        services.AddScoped<WatchtowerService>();
        services.AddScoped<PasswordService>();
        services.AddScoped<PasskeyService>();
        services.AddScoped<WebAuthnService>();
        services.AddScoped<NativePasskeyEngine>();
        services.AddScoped<KeePassImportService>();
        // 网络校时：TOTP 必须用真实时间算（本机钟错了验证码就全错，见 ClockContracts 注释）。
        services.AddScoped<NetworkClockService>();

        // 自家 tama-json / Bitwarden-json 备份的还原（导出的对侧）。与 KeePass 那个分开：
        // 格式、载荷范围都不同。
        services.AddScoped<VaultImportService>();
        // 离线写入队列的消费者（条目 + 文件夹）。由宿主的 SyncWorker 每轮调一次，
        // 抽成 Scoped 服务是为了能被单测直接驱动（BackgroundService 的 while 循环没法测）。
        services.AddScoped<PendingSyncProcessor>();

        // === 领域契约接口 → 上面的具体服务（同一实例）===
        // 页面只注入接口，于是 UI 工程不需要引用 Tama.Services。
        services.AddScoped<IAuthApi>(sp => sp.GetRequiredService<AuthService>());
        services.AddScoped<IVaultAccessApi>(sp => sp.GetRequiredService<VaultAccessService>());
        services.AddScoped<IVaultApi>(sp => sp.GetRequiredService<CipherService>());
        services.AddScoped<IFolderApi>(sp => sp.GetRequiredService<FolderService>());
        services.AddScoped<IWatchtowerApi>(sp => sp.GetRequiredService<WatchtowerService>());
        services.AddScoped<IPasswordApi>(sp => sp.GetRequiredService<PasswordService>());
        services.AddScoped<IPasskeyApi>(sp => sp.GetRequiredService<PasskeyService>());
        services.AddScoped<IWebAuthnApi>(sp => sp.GetRequiredService<WebAuthnService>());
        services.AddScoped<IImportApi>(sp => sp.GetRequiredService<KeePassImportService>());
        services.AddScoped<IClockApi>(sp => sp.GetRequiredService<NetworkClockService>());
        services.AddScoped<IVaultImportApi>(sp => sp.GetRequiredService<VaultImportService>());

        // === 扩展 native-host 的 JSON 边界（唯一字符串 JSON 入口）===
        services.AddScoped<ExtensionBridge>();

        return services;
    }

    /// <summary>
    /// 注册两个加密 SQLite 库（保险库 / 账号）。
    /// 纯 Microsoft.Data.Sqlite + SQLite3MC 实现：构造时不打开连接，连接打开时按需从
    /// <see cref="DatabaseKeyService"/> 注入加密密钥并开启安全 PRAGMA。
    /// </summary>
    public static IServiceCollection AddTamaDataStores(this IServiceCollection services,
        Action<string>? sqlLog = null, bool sensitiveDataLogging = false)
    {
        _ = sqlLog;
        _ = sensitiveDataLogging;

        services.AddScoped(sp => new TamaDbContext(AppPaths.VaultDbPath, sp.GetRequiredService<DatabaseKeyService>()));
        services.AddScoped(sp => new AuthDbContext(AppPaths.AuthDbPath, sp.GetRequiredService<DatabaseKeyService>()));

        return services;
    }
}
