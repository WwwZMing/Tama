using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Tama.Data.Database;

/// <summary>
/// 轻量原生 SQLite 底座（纯 Microsoft.Data.Sqlite + SQLite3MC，无 EF Core 依赖，100% NativeAOT 友好）。
///
/// 支持两种工作模式：
///   1. 生产加密文件库模式（<c>dbPath + DatabaseKeyService</c>）：每次打开连接按需注入当前根密钥作为
///      SQLite3MC 密码，未解锁时抛 <c>"Vault is locked. Unlock first."</c>，并立即应用
///      <c>PRAGMA foreign_keys = ON; PRAGMA temp_store = MEMORY; PRAGMA secure_delete = ON;</c>；
///   2. 外部连接模式（单测 <c>:memory:</c>）：复用调用方传入的已打开连接且不替调用方释放。
/// </summary>
public abstract class SqliteDatabaseBase : IDisposable, IAsyncDisposable
{
    private const string SecurityPragmasSql =
        "PRAGMA foreign_keys = ON; PRAGMA temp_store = MEMORY; PRAGMA secure_delete = ON;";

    private static int s_sqliteInitialized;

    private readonly string? _dbPath;
    private readonly DatabaseKeyService? _keyService;
    private readonly SqliteConnection? _externalConnection;
    private bool _externalPragmasApplied;

    static SqliteDatabaseBase()
    {
        EnsureSqliteInitialized();
    }

    public static void EnsureSqliteInitialized()
    {
        if (Interlocked.Exchange(ref s_sqliteInitialized, 1) == 0)
        {
            SQLitePCL.Batteries_V2.Init();
        }
    }

    protected SqliteDatabaseBase(string dbPath, DatabaseKeyService keyService)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dbPath);
        ArgumentNullException.ThrowIfNull(keyService);
        _dbPath = dbPath;
        _keyService = keyService;
    }

    protected SqliteDatabaseBase(SqliteConnection externalConnection)
    {
        ArgumentNullException.ThrowIfNull(externalConnection);
        _externalConnection = externalConnection;
    }

    /// <summary>打开可用连接（文件模式下带加密密钥与安全 PRAGMA；测试模式下复用外部连接）。</summary>
    public ConnectionLease OpenConnection()
    {
        if (_externalConnection is not null)
        {
            if (_externalConnection.State != System.Data.ConnectionState.Open)
                _externalConnection.Open();
            if (!_externalPragmasApplied)
            {
                ApplySecurityPragmas(_externalConnection);
                _externalPragmasApplied = true;
            }
            return new ConnectionLease(_externalConnection, ownsConnection: false);
        }

        var conn = CreateEncryptedConnection();
        try
        {
            conn.Open();
            ApplySecurityPragmas(conn);
            return new ConnectionLease(conn, ownsConnection: true);
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    /// <summary>异步打开可用连接。</summary>
    public async ValueTask<ConnectionLease> OpenConnectionAsync(CancellationToken ct = default)
    {
        if (_externalConnection is not null)
        {
            if (_externalConnection.State != System.Data.ConnectionState.Open)
                await _externalConnection.OpenAsync(ct);
            if (!_externalPragmasApplied)
            {
                await ApplySecurityPragmasAsync(_externalConnection, ct);
                _externalPragmasApplied = true;
            }
            return new ConnectionLease(_externalConnection, ownsConnection: false);
        }

        var conn = CreateEncryptedConnection();
        try
        {
            await conn.OpenAsync(ct);
            await ApplySecurityPragmasAsync(conn, ct);
            return new ConnectionLease(conn, ownsConnection: true);
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    private SqliteConnection CreateEncryptedConnection()
    {
        if (_keyService is null || !_keyService.IsUnlocked)
            throw new InvalidOperationException("Vault is locked. Unlock first.");

        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath!,
            Password = _keyService.GetDbPassword(),
        };
        return new SqliteConnection(csb.ToString());
    }

    private static void ApplySecurityPragmas(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = SecurityPragmasSql;
        cmd.ExecuteNonQuery();
    }

    private static async Task ApplySecurityPragmasAsync(SqliteConnection conn, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = SecurityPragmasSql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public abstract void EnsureCreated();
    public abstract Task EnsureCreatedAsync(CancellationToken ct = default);

    public void Dispose() => GC.SuppressFinalize(this);

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    // ───────────────────────── EF Core 100% 兼容列编解码 ─────────────────────────

    protected static string FormatGuid(Guid id) => id.ToString("D").ToUpperInvariant();

    protected static object FormatNullableGuid(Guid? id)
        => id.HasValue ? FormatGuid(id.Value) : DBNull.Value;

    protected static Guid ParseGuid(string value) => Guid.Parse(value);

    protected static Guid? ParseNullableGuid(SqliteDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Guid.Parse(reader.GetString(ordinal));

    protected static string FormatDateTime(DateTime value)
        => value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);

    protected static object FormatNullableDateTime(DateTime? value)
        => value.HasValue ? FormatDateTime(value.Value) : DBNull.Value;

    protected static DateTime ParseDateTime(string value)
        => DateTime.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    protected static DateTime? ParseNullableDateTime(SqliteDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : ParseDateTime(reader.GetString(ordinal));

    protected static string? GetNullableString(SqliteDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    protected static object DbValue(string? value) => value is null ? DBNull.Value : value;

    /// <summary>无反射写入 JSON 字符串数组（兼容 EF Core 的 Login_Uris 列格式 ["..."]）。</summary>
    protected static string FormatStringListJson(List<string>? items)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartArray();
            if (items is not null)
            {
                foreach (var item in items)
                    writer.WriteStringValue(item);
            }
            writer.WriteEndArray();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>无反射读取 JSON 字符串数组（兼容 EF Core 的 Login_Uris 列格式）。</summary>
    protected static List<string> ParseStringListJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<string>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return new List<string>();
            var list = new List<string>();
            foreach (var elem in doc.RootElement.EnumerateArray())
            {
                if (elem.ValueKind == JsonValueKind.String)
                {
                    var s = elem.GetString();
                    if (s is not null) list.Add(s);
                }
            }
            return list;
        }
        catch
        {
            return new List<string>();
        }
    }

    public readonly struct ConnectionLease : IDisposable, IAsyncDisposable
    {
        public SqliteConnection Connection { get; }
        private readonly bool _ownsConnection;

        internal ConnectionLease(SqliteConnection connection, bool ownsConnection)
        {
            Connection = connection;
            _ownsConnection = ownsConnection;
        }

        public void Dispose()
        {
            if (_ownsConnection) Connection.Dispose();
        }

        public ValueTask DisposeAsync()
            => _ownsConnection ? Connection.DisposeAsync() : ValueTask.CompletedTask;
    }
}
