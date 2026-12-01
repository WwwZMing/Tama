using Microsoft.Data.Sqlite;
using Tama.Core.Models;

namespace Tama.Data.Database;

/// <summary>
/// 账号与同步缓存数据库（auth.db）：纯 Microsoft.Data.Sqlite 实现，与原 EF Core 表结构 100% 兼容。
/// 无变更跟踪器：读取后就地解密 AccountData 绝不会被意外写回磁盘。
/// </summary>
public sealed class AuthDbContext : SqliteDatabaseBase
{
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS "Accounts" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Accounts" PRIMARY KEY,
            "Email" TEXT NOT NULL,
            "Type" TEXT NOT NULL,
            "ServerUrl" TEXT NULL,
            "AccessToken" TEXT NOT NULL,
            "RefreshToken" TEXT NULL,
            "EncryptionKey" TEXT NOT NULL,
            "RawTokenKey" TEXT NULL,
            "DerivedEncKey" TEXT NULL,
            "DerivedMacKey" TEXT NULL,
            "KdfIterations" INTEGER NOT NULL,
            "RawTokenResponse" TEXT NULL,
            "CreatedAt" TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS "SyncCaches" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_SyncCaches" PRIMARY KEY,
            "AccountId" TEXT NOT NULL,
            "CiphersJson" TEXT NOT NULL,
            "FoldersJson" TEXT NOT NULL,
            "SyncedAt" TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS "WatchtowerReports" (
            "AccountId" TEXT NOT NULL CONSTRAINT "PK_WatchtowerReports" PRIMARY KEY,
            "ReportJson" TEXT NOT NULL,
            "GeneratedAt" TEXT NOT NULL
        );
        """;

    public AuthDbContext(string dbPath, DatabaseKeyService keyService)
        : base(dbPath, keyService)
    {
    }

    public AuthDbContext(SqliteConnection externalConnection)
        : base(externalConnection)
    {
    }

    public override void EnsureCreated()
    {
        using var lease = OpenConnection();
        using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = SchemaSql;
        cmd.ExecuteNonQuery();
    }

    public override async Task EnsureCreatedAsync(CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = SchemaSql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ───────────────────────────── Accounts ─────────────────────────────

    public async Task<AccountData?> FindAccountAsync(string id, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT "Id", "Email", "Type", "ServerUrl", "AccessToken", "RefreshToken",
                   "EncryptionKey", "RawTokenKey", "DerivedEncKey", "DerivedMacKey",
                   "KdfIterations", "RawTokenResponse", "CreatedAt"
            FROM "Accounts" WHERE "Id" = $id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadAccount(reader) : null;
    }

    public async Task<AccountData?> FindFirstAccountByTypeAsync(string type, bool requireDerivedEncKey = false, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = requireDerivedEncKey
            ? """
              SELECT "Id", "Email", "Type", "ServerUrl", "AccessToken", "RefreshToken",
                     "EncryptionKey", "RawTokenKey", "DerivedEncKey", "DerivedMacKey",
                     "KdfIterations", "RawTokenResponse", "CreatedAt"
              FROM "Accounts"
              WHERE "Type" = $type AND "DerivedEncKey" IS NOT NULL AND "DerivedEncKey" != ''
              LIMIT 1;
              """
            : """
              SELECT "Id", "Email", "Type", "ServerUrl", "AccessToken", "RefreshToken",
                     "EncryptionKey", "RawTokenKey", "DerivedEncKey", "DerivedMacKey",
                     "KdfIterations", "RawTokenResponse", "CreatedAt"
              FROM "Accounts" WHERE "Type" = $type LIMIT 1;
              """;
        cmd.Parameters.AddWithValue("$type", type);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadAccount(reader) : null;
    }

    public async Task<List<AccountData>> GetAllAccountsAsync(CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        var list = new List<AccountData>();
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT "Id", "Email", "Type", "ServerUrl", "AccessToken", "RefreshToken",
                   "EncryptionKey", "RawTokenKey", "DerivedEncKey", "DerivedMacKey",
                   "KdfIterations", "RawTokenResponse", "CreatedAt"
            FROM "Accounts";
            """;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadAccount(reader));
        return list;
    }

    public async Task UpsertAccountAsync(AccountData a, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO "Accounts" (
                "Id", "Email", "Type", "ServerUrl", "AccessToken", "RefreshToken",
                "EncryptionKey", "RawTokenKey", "DerivedEncKey", "DerivedMacKey",
                "KdfIterations", "RawTokenResponse", "CreatedAt"
            ) VALUES (
                $id, $email, $type, $url, $at, $rt, $ek, $rtk, $dek, $dmk, $kdf, $rtr, $created
            )
            ON CONFLICT("Id") DO UPDATE SET
                "Email" = excluded."Email",
                "Type" = excluded."Type",
                "ServerUrl" = excluded."ServerUrl",
                "AccessToken" = excluded."AccessToken",
                "RefreshToken" = excluded."RefreshToken",
                "EncryptionKey" = excluded."EncryptionKey",
                "RawTokenKey" = excluded."RawTokenKey",
                "DerivedEncKey" = excluded."DerivedEncKey",
                "DerivedMacKey" = excluded."DerivedMacKey",
                "KdfIterations" = excluded."KdfIterations",
                "RawTokenResponse" = excluded."RawTokenResponse",
                "CreatedAt" = excluded."CreatedAt";
            """;
        cmd.Parameters.AddWithValue("$id", a.Id);
        cmd.Parameters.AddWithValue("$email", a.Email ?? string.Empty);
        cmd.Parameters.AddWithValue("$type", a.Type ?? "bitwarden");
        cmd.Parameters.AddWithValue("$url", DbValue(a.ServerUrl));
        cmd.Parameters.AddWithValue("$at", a.AccessToken ?? string.Empty);
        cmd.Parameters.AddWithValue("$rt", DbValue(a.RefreshToken));
        cmd.Parameters.AddWithValue("$ek", a.EncryptionKey ?? string.Empty);
        cmd.Parameters.AddWithValue("$rtk", DbValue(a.RawTokenKey));
        cmd.Parameters.AddWithValue("$dek", DbValue(a.DerivedEncKey));
        cmd.Parameters.AddWithValue("$dmk", DbValue(a.DerivedMacKey));
        cmd.Parameters.AddWithValue("$kdf", a.KdfIterations);
        cmd.Parameters.AddWithValue("$rtr", DbValue(a.RawTokenResponse));
        cmd.Parameters.AddWithValue("$created", FormatDateTime(a.CreatedAt));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAccountAsync(string id, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM \"Accounts\" WHERE \"Id\" = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static AccountData ReadAccount(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Email = r.GetString(1),
        Type = r.GetString(2),
        ServerUrl = GetNullableString(r, 3),
        AccessToken = r.GetString(4),
        RefreshToken = GetNullableString(r, 5),
        EncryptionKey = r.GetString(6),
        RawTokenKey = GetNullableString(r, 7),
        DerivedEncKey = GetNullableString(r, 8),
        DerivedMacKey = GetNullableString(r, 9),
        KdfIterations = r.GetInt32(10),
        RawTokenResponse = GetNullableString(r, 11),
        CreatedAt = ParseDateTime(r.GetString(12)),
    };

    // ───────────────────────────── SyncCaches ─────────────────────────────

    public async Task<SyncCache?> FindSyncCacheByAccountIdAsync(string accountId, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT "Id", "AccountId", "CiphersJson", "FoldersJson", "SyncedAt"
            FROM "SyncCaches" WHERE "AccountId" = $aid LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$aid", accountId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadSyncCache(reader) : null;
    }

    public async Task UpsertSyncCacheAsync(SyncCache cache, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO "SyncCaches" ("Id", "AccountId", "CiphersJson", "FoldersJson", "SyncedAt")
            VALUES ($id, $aid, $cj, $fj, $syncedAt)
            ON CONFLICT("Id") DO UPDATE SET
                "AccountId" = excluded."AccountId",
                "CiphersJson" = excluded."CiphersJson",
                "FoldersJson" = excluded."FoldersJson",
                "SyncedAt" = excluded."SyncedAt";
            """;
        cmd.Parameters.AddWithValue("$id", cache.Id);
        cmd.Parameters.AddWithValue("$aid", cache.AccountId);
        cmd.Parameters.AddWithValue("$cj", cache.CiphersJson ?? "[]");
        cmd.Parameters.AddWithValue("$fj", cache.FoldersJson ?? "[]");
        cmd.Parameters.AddWithValue("$syncedAt", FormatDateTime(cache.SyncedAt));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteSyncCachesByAccountIdAsync(string accountId, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM \"SyncCaches\" WHERE \"AccountId\" = $aid;";
        cmd.Parameters.AddWithValue("$aid", accountId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static SyncCache ReadSyncCache(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        AccountId = r.GetString(1),
        CiphersJson = r.GetString(2),
        FoldersJson = r.GetString(3),
        SyncedAt = ParseDateTime(r.GetString(4)),
    };

    // ───────────────────────────── WatchtowerReports ─────────────────────────────

    public async Task<WatchtowerReportCache?> FindWatchtowerReportAsync(string accountId, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT "AccountId", "ReportJson", "GeneratedAt"
            FROM "WatchtowerReports" WHERE "AccountId" = $aid LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$aid", accountId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadWatchtowerReport(reader) : null;
    }

    public async Task UpsertWatchtowerReportAsync(WatchtowerReportCache report, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO "WatchtowerReports" ("AccountId", "ReportJson", "GeneratedAt")
            VALUES ($aid, $rj, $gen)
            ON CONFLICT("AccountId") DO UPDATE SET
                "ReportJson" = excluded."ReportJson",
                "GeneratedAt" = excluded."GeneratedAt";
            """;
        cmd.Parameters.AddWithValue("$aid", report.AccountId);
        cmd.Parameters.AddWithValue("$rj", report.ReportJson ?? string.Empty);
        cmd.Parameters.AddWithValue("$gen", FormatDateTime(report.GeneratedAt));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteWatchtowerReportAsync(string accountId, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM \"WatchtowerReports\" WHERE \"AccountId\" = $aid;";
        cmd.Parameters.AddWithValue("$aid", accountId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAllWatchtowerReportsAsync(CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM \"WatchtowerReports\";";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static WatchtowerReportCache ReadWatchtowerReport(SqliteDataReader r) => new()
    {
        AccountId = r.GetString(0),
        ReportJson = r.GetString(1),
        GeneratedAt = ParseDateTime(r.GetString(2)),
    };
}
