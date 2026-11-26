using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Tama.Data.Database;

/// <summary>
/// 在连接打开时注入当前 DB 密钥作为 SQLite 密码（sqleet 加密）。
///
/// 为什么需要它：`AddDbContext` 把 DbContextOptions 注册为 Singleton，工厂 lambda 在
/// **服务图构造时**（首次解析 AuthService → AuthDbContext）就执行，
/// 此时用户尚未 setup/unlock，GetDbPassword() 直接抛 "Vault is locked. Unlock first."，
/// 导致所有 bridge 调用在进入业务代码前全部失败——应用整体不可用。
///
/// 修复：连接串不再携带 Password，密码改为在 **连接打开时**（ConnectionOpening）从
/// DatabaseKeyService 取当前密钥注入。解锁后访问数据库照常；未解锁时访问数据库仍抛
/// 同样的异常（语义正确），但 auth/status、auth/setup 等服务构造不再被阻断。
/// </summary>
public sealed class VaultDbConnectionInterceptor : DbConnectionInterceptor
{
    private readonly DatabaseKeyService _keyService;

    public VaultDbConnectionInterceptor(DatabaseKeyService keyService)
    {
        _keyService = keyService;
    }

    public override InterceptionResult ConnectionOpening(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
    {
        ApplyPassword(connection);
        return result;
    }

    public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
        DbConnection connection, ConnectionEventData eventData, InterceptionResult result,
        CancellationToken cancellationToken = default)
    {
        ApplyPassword(connection);
        return new ValueTask<InterceptionResult>(result);
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        ApplySecurityPragmas(connection);
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await ApplySecurityPragmasAsync(connection, cancellationToken);
    }

    private void ApplyPassword(DbConnection connection)
    {
        if (connection is not SqliteConnection sqlite) return;

        if (!_keyService.IsUnlocked)
            throw new InvalidOperationException("Vault is locked. Unlock first.");

        var builder = new SqliteConnectionStringBuilder(sqlite.ConnectionString)
        {
            Password = _keyService.GetDbPassword(),
        };
        sqlite.ConnectionString = builder.ToString();
    }

    /// <summary>
    /// 连接打开后立即生效的安全 PRAGMA：
    ///   · <c>temp_store = MEMORY</c>：禁止 SQLite 将复杂查询/排序产生的临时表落盘到明文 %TEMP%；
    ///   · <c>secure_delete = ON</c>：删除条目/字段时将释放页清零覆写，避免密文库空闲页残留旧内容。
    /// </summary>
    private static void ApplySecurityPragmas(DbConnection connection)
    {
        if (connection is not SqliteConnection sqlite) return;
        using var cmd = sqlite.CreateCommand();
        cmd.CommandText = "PRAGMA temp_store = MEMORY; PRAGMA secure_delete = ON;";
        cmd.ExecuteNonQuery();
    }

    private static async Task ApplySecurityPragmasAsync(DbConnection connection, CancellationToken ct)
    {
        if (connection is not SqliteConnection sqlite) return;
        await using var cmd = sqlite.CreateCommand();
        cmd.CommandText = "PRAGMA temp_store = MEMORY; PRAGMA secure_delete = ON;";
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
