using Microsoft.Data.Sqlite;
using Tama.Core.Models;

namespace Tama.Data.Database;

/// <summary>
/// 保险库数据库（vault.db）：纯 Microsoft.Data.Sqlite 实现，与原 EF Core 建表结构、列格式 100% 兼容。
/// 无 EF Core 运行时依赖，零反射、零动态 LINQ，可直接 NativeAOT 静态编译。
/// </summary>
public sealed class TamaDbContext : SqliteDatabaseBase
{
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS "Ciphers" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Ciphers" PRIMARY KEY,
            "Type" TEXT NOT NULL,
            "Name" TEXT NOT NULL,
            "Notes" TEXT NULL,
            "Favorite" INTEGER NOT NULL,
            "CreatedAt" TEXT NOT NULL,
            "UpdatedAt" TEXT NOT NULL,
            "DeletedAt" TEXT NULL,
            "FolderId" TEXT NULL,
            "Login_Username" TEXT NULL,
            "Login_Password" TEXT NULL,
            "Login_Uris" TEXT NULL,
            "Login_Totp" TEXT NULL,
            "Card_CardholderName" TEXT NULL,
            "Card_Number" TEXT NULL,
            "Card_Brand" TEXT NULL,
            "Card_ExpMonth" TEXT NULL,
            "Card_ExpYear" TEXT NULL,
            "Card_Code" TEXT NULL,
            "Identity_FirstName" TEXT NULL,
            "Identity_LastName" TEXT NULL,
            "Identity_Email" TEXT NULL,
            "Identity_Phone" TEXT NULL,
            "Identity_Address" TEXT NULL,
            "Identity_Ssn" TEXT NULL,
            "Identity_Username" TEXT NULL,
            "SecureNote_Text" TEXT NULL,
            "Tags" TEXT NOT NULL,
            "SyncStatus" TEXT NOT NULL,
            "PendingOp" TEXT NULL,
            "RetryCount" INTEGER NOT NULL,
            "LastAttempt" TEXT NULL
        );

        CREATE TABLE IF NOT EXISTS "Folders" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Folders" PRIMARY KEY,
            "Name" TEXT NOT NULL,
            "CreatedAt" TEXT NOT NULL,
            "UpdatedAt" TEXT NOT NULL,
            "SyncStatus" TEXT NOT NULL,
            "PendingOp" TEXT NULL,
            "RetryCount" INTEGER NOT NULL,
            "LastAttempt" TEXT NULL
        );

        CREATE TABLE IF NOT EXISTS "PasskeyCredentials" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_PasskeyCredentials" PRIMARY KEY,
            "CredentialId" TEXT NOT NULL,
            "RpId" TEXT NOT NULL,
            "RpName" TEXT NULL,
            "UserName" TEXT NULL,
            "UserHandle" TEXT NULL,
            "PublicKey" TEXT NOT NULL,
            "EncryptedPrivateKey" TEXT NOT NULL,
            "Counter" INTEGER NOT NULL,
            "CreatedAt" TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS "Profiles" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_Profiles" PRIMARY KEY,
            "Email" TEXT NOT NULL,
            "Name" TEXT NULL,
            "Premium" INTEGER NOT NULL,
            "CreatedAt" TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS "CipherField" (
            "Id" INTEGER NOT NULL,
            "CipherId" TEXT NOT NULL,
            "Name" TEXT NOT NULL,
            "Value" TEXT NULL,
            "Type" INTEGER NOT NULL,
            "Hidden" INTEGER NOT NULL,
            CONSTRAINT "PK_CipherField" PRIMARY KEY ("CipherId", "Id"),
            CONSTRAINT "FK_CipherField_Ciphers_CipherId" FOREIGN KEY ("CipherId") REFERENCES "Ciphers" ("Id") ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS "Fido2Credential" (
            "Id" INTEGER NOT NULL,
            "CipherId" TEXT NOT NULL,
            "CredentialId" TEXT NOT NULL,
            "KeyType" TEXT NOT NULL,
            "KeyAlgorithm" TEXT NOT NULL,
            "KeyCurve" TEXT NOT NULL,
            "KeyValue" TEXT NOT NULL,
            "RpId" TEXT NOT NULL,
            "RpName" TEXT NULL,
            "UserName" TEXT NULL,
            "UserHandle" TEXT NULL,
            "UserDisplayName" TEXT NULL,
            "Counter" INTEGER NOT NULL,
            "Discoverable" INTEGER NOT NULL,
            "CreationDate" TEXT NOT NULL,
            CONSTRAINT "PK_Fido2Credential" PRIMARY KEY ("CipherId", "Id"),
            CONSTRAINT "FK_Fido2Credential_Ciphers_CipherId" FOREIGN KEY ("CipherId") REFERENCES "Ciphers" ("Id") ON DELETE CASCADE
        );

        CREATE UNIQUE INDEX IF NOT EXISTS "IX_PasskeyCredentials_CredentialId" ON "PasskeyCredentials" ("CredentialId");
        """;

    private const string CipherSelectColumns = """
        "Id", "Type", "Name", "Notes", "Favorite", "CreatedAt", "UpdatedAt", "DeletedAt", "FolderId",
        "Login_Username", "Login_Password", "Login_Uris", "Login_Totp",
        "Card_CardholderName", "Card_Number", "Card_Brand", "Card_ExpMonth", "Card_ExpYear", "Card_Code",
        "Identity_FirstName", "Identity_LastName", "Identity_Email", "Identity_Phone", "Identity_Address", "Identity_Ssn", "Identity_Username",
        "SecureNote_Text", "Tags", "SyncStatus", "PendingOp", "RetryCount", "LastAttempt"
        """;

    public TamaDbContext(string dbPath, DatabaseKeyService keyService)
        : base(dbPath, keyService)
    {
    }

    public TamaDbContext(SqliteConnection externalConnection)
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

    // ───────────────────────────── Ciphers ─────────────────────────────

    public async Task<Cipher?> FindCipherAsync(Guid id, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        Cipher? cipher = null;
        await using (var cmd = lease.Connection.CreateCommand())
        {
            cmd.CommandText = $"SELECT {CipherSelectColumns} FROM \"Ciphers\" WHERE \"Id\" = $id COLLATE NOCASE LIMIT 1;";
            cmd.Parameters.AddWithValue("$id", FormatGuid(id));
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
                cipher = ReadCipher(reader);
        }

        if (cipher is null) return null;
        cipher.Fields = await LoadCipherFieldsAsync(lease.Connection, cipher.Id, ct);
        cipher.Fido2Credentials = await LoadFido2CredentialsAsync(lease.Connection, cipher.Id, ct);
        return cipher;
    }

    public async Task<List<Cipher>> GetAllCiphersAsync(bool excludeDeleted = false, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        return await QueryCiphersCoreAsync(
            lease.Connection,
            excludeDeleted ? "WHERE \"DeletedAt\" IS NULL" : "",
            null,
            ct);
    }

    public List<Cipher> GetActiveCiphersOrderedByName()
    {
        using var lease = OpenConnection();
        var list = new List<Cipher>();
        using (var cmd = lease.Connection.CreateCommand())
        {
            cmd.CommandText = $"SELECT {CipherSelectColumns} FROM \"Ciphers\" WHERE \"DeletedAt\" IS NULL ORDER BY \"Name\";";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                list.Add(ReadCipher(reader));
        }
        AttachChildrenSync(lease.Connection, list);
        return list;
    }

    public async Task<List<Cipher>> GetPendingOrFailedCiphersAsync(int limit, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        return await QueryCiphersCoreAsync(
            lease.Connection,
            "WHERE \"SyncStatus\" IN ('pending', 'failed') ORDER BY \"LastAttempt\" ASC LIMIT $limit",
            cmd => cmd.Parameters.AddWithValue("$limit", limit),
            ct);
    }

    public async Task<List<Cipher>> GetCiphersByFolderAsync(Guid folderId, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        return await QueryCiphersCoreAsync(
            lease.Connection,
            "WHERE \"FolderId\" = $fid COLLATE NOCASE",
            cmd => cmd.Parameters.AddWithValue("$fid", FormatGuid(folderId)),
            ct);
    }

    public async Task UpsertCipherAsync(Cipher cipher, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await lease.Connection.BeginTransactionAsync(ct);
        await UpsertCipherInTxAsync(lease.Connection, tx, cipher, ct);
        await tx.CommitAsync(ct);
    }

    public async Task UpsertCiphersAsync(IEnumerable<Cipher> ciphers, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await lease.Connection.BeginTransactionAsync(ct);
        foreach (var cipher in ciphers)
            await UpsertCipherInTxAsync(lease.Connection, tx, cipher, ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>在单个事务中把离线创建的本地主键替换为服务端主键（删旧行 + 写新行）。</summary>
    public async Task ReplaceCipherKeyAsync(Guid oldId, Cipher replacement, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await lease.Connection.BeginTransactionAsync(ct);
        await DeleteCipherInTxAsync(lease.Connection, tx, oldId, ct);
        await UpsertCipherInTxAsync(lease.Connection, tx, replacement, ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteCipherAsync(Guid id, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await lease.Connection.BeginTransactionAsync(ct);
        await DeleteCipherInTxAsync(lease.Connection, tx, id, ct);
        await tx.CommitAsync(ct);
    }

    public async Task DeleteCiphersAsync(IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await lease.Connection.BeginTransactionAsync(ct);
        foreach (var id in ids)
            await DeleteCipherInTxAsync(lease.Connection, tx, id, ct);
        await tx.CommitAsync(ct);
    }

    public async Task<int> ClearFolderOnCiphersAsync(Guid folderId, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "UPDATE \"Ciphers\" SET \"FolderId\" = NULL WHERE \"FolderId\" = $fid COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$fid", FormatGuid(folderId));
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<int> ReassignFolderOnCiphersAsync(Guid oldFolderId, Guid newFolderId, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "UPDATE \"Ciphers\" SET \"FolderId\" = $newFid WHERE \"FolderId\" = $oldFid COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$newFid", FormatGuid(newFolderId));
        cmd.Parameters.AddWithValue("$oldFid", FormatGuid(oldFolderId));
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<List<Cipher>> QueryCiphersCoreAsync(
        SqliteConnection conn,
        string clause,
        Action<SqliteCommand>? bindParams,
        CancellationToken ct)
    {
        var list = new List<Cipher>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"SELECT {CipherSelectColumns} FROM \"Ciphers\" {clause};";
            bindParams?.Invoke(cmd);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                list.Add(ReadCipher(reader));
        }

        if (list.Count > 0)
            await AttachChildrenAsync(conn, list, ct);
        return list;
    }

    private static async Task AttachChildrenAsync(SqliteConnection conn, List<Cipher> ciphers, CancellationToken ct)
    {
        var byId = ciphers.ToDictionary(c => c.Id);
        foreach (var c in ciphers)
        {
            c.Fields = new List<CipherField>();
            c.Fido2Credentials = new List<Fido2Credential>();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT "Id", "CipherId", "Name", "Value", "Type", "Hidden"
                FROM "CipherField" ORDER BY "CipherId", "Id";
                """;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var cid = ParseGuid(reader.GetString(1));
                if (byId.TryGetValue(cid, out var owner))
                    owner.Fields!.Add(ReadCipherField(reader));
            }
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT "Id", "CipherId", "CredentialId", "KeyType", "KeyAlgorithm", "KeyCurve", "KeyValue",
                       "RpId", "RpName", "UserName", "UserHandle", "UserDisplayName", "Counter", "Discoverable", "CreationDate"
                FROM "Fido2Credential" ORDER BY "CipherId", "Id";
                """;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var cid = ParseGuid(reader.GetString(1));
                if (byId.TryGetValue(cid, out var owner))
                    owner.Fido2Credentials!.Add(ReadFido2Credential(reader));
            }
        }
    }

    private static void AttachChildrenSync(SqliteConnection conn, List<Cipher> ciphers)
    {
        if (ciphers.Count == 0) return;
        var byId = ciphers.ToDictionary(c => c.Id);
        foreach (var c in ciphers)
        {
            c.Fields = new List<CipherField>();
            c.Fido2Credentials = new List<Fido2Credential>();
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT "Id", "CipherId", "Name", "Value", "Type", "Hidden"
                FROM "CipherField" ORDER BY "CipherId", "Id";
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var cid = ParseGuid(reader.GetString(1));
                if (byId.TryGetValue(cid, out var owner))
                    owner.Fields!.Add(ReadCipherField(reader));
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT "Id", "CipherId", "CredentialId", "KeyType", "KeyAlgorithm", "KeyCurve", "KeyValue",
                       "RpId", "RpName", "UserName", "UserHandle", "UserDisplayName", "Counter", "Discoverable", "CreationDate"
                FROM "Fido2Credential" ORDER BY "CipherId", "Id";
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var cid = ParseGuid(reader.GetString(1));
                if (byId.TryGetValue(cid, out var owner))
                    owner.Fido2Credentials!.Add(ReadFido2Credential(reader));
            }
        }
    }

    private static async Task<List<CipherField>> LoadCipherFieldsAsync(SqliteConnection conn, Guid cipherId, CancellationToken ct)
    {
        var list = new List<CipherField>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT "Id", "CipherId", "Name", "Value", "Type", "Hidden"
            FROM "CipherField" WHERE "CipherId" = $cid COLLATE NOCASE ORDER BY "Id";
            """;
        cmd.Parameters.AddWithValue("$cid", FormatGuid(cipherId));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadCipherField(reader));
        return list;
    }

    private static async Task<List<Fido2Credential>> LoadFido2CredentialsAsync(SqliteConnection conn, Guid cipherId, CancellationToken ct)
    {
        var list = new List<Fido2Credential>();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT "Id", "CipherId", "CredentialId", "KeyType", "KeyAlgorithm", "KeyCurve", "KeyValue",
                   "RpId", "RpName", "UserName", "UserHandle", "UserDisplayName", "Counter", "Discoverable", "CreationDate"
            FROM "Fido2Credential" WHERE "CipherId" = $cid COLLATE NOCASE ORDER BY "Id";
            """;
        cmd.Parameters.AddWithValue("$cid", FormatGuid(cipherId));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadFido2Credential(reader));
        return list;
    }

    private static async Task UpsertCipherInTxAsync(SqliteConnection conn, SqliteTransaction tx, Cipher c, CancellationToken ct)
    {
        var cid = FormatGuid(c.Id);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO "Ciphers" (
                    "Id", "Type", "Name", "Notes", "Favorite", "CreatedAt", "UpdatedAt", "DeletedAt", "FolderId",
                    "Login_Username", "Login_Password", "Login_Uris", "Login_Totp",
                    "Card_CardholderName", "Card_Number", "Card_Brand", "Card_ExpMonth", "Card_ExpYear", "Card_Code",
                    "Identity_FirstName", "Identity_LastName", "Identity_Email", "Identity_Phone", "Identity_Address", "Identity_Ssn", "Identity_Username",
                    "SecureNote_Text", "Tags", "SyncStatus", "PendingOp", "RetryCount", "LastAttempt"
                ) VALUES (
                    $id, $type, $name, $notes, $fav, $created, $updated, $deleted, $folderId,
                    $lu, $lp, $luris, $ltotp,
                    $ccn, $cnum, $cbrand, $cem, $cey, $ccode,
                    $ifn, $iln, $iem, $iph, $iad, $issn, $iun,
                    $snt, $tags, $sync, $pop, $retry, $lastAtt
                )
                ON CONFLICT("Id") DO UPDATE SET
                    "Type" = excluded."Type",
                    "Name" = excluded."Name",
                    "Notes" = excluded."Notes",
                    "Favorite" = excluded."Favorite",
                    "CreatedAt" = excluded."CreatedAt",
                    "UpdatedAt" = excluded."UpdatedAt",
                    "DeletedAt" = excluded."DeletedAt",
                    "FolderId" = excluded."FolderId",
                    "Login_Username" = excluded."Login_Username",
                    "Login_Password" = excluded."Login_Password",
                    "Login_Uris" = excluded."Login_Uris",
                    "Login_Totp" = excluded."Login_Totp",
                    "Card_CardholderName" = excluded."Card_CardholderName",
                    "Card_Number" = excluded."Card_Number",
                    "Card_Brand" = excluded."Card_Brand",
                    "Card_ExpMonth" = excluded."Card_ExpMonth",
                    "Card_ExpYear" = excluded."Card_ExpYear",
                    "Card_Code" = excluded."Card_Code",
                    "Identity_FirstName" = excluded."Identity_FirstName",
                    "Identity_LastName" = excluded."Identity_LastName",
                    "Identity_Email" = excluded."Identity_Email",
                    "Identity_Phone" = excluded."Identity_Phone",
                    "Identity_Address" = excluded."Identity_Address",
                    "Identity_Ssn" = excluded."Identity_Ssn",
                    "Identity_Username" = excluded."Identity_Username",
                    "SecureNote_Text" = excluded."SecureNote_Text",
                    "Tags" = excluded."Tags",
                    "SyncStatus" = excluded."SyncStatus",
                    "PendingOp" = excluded."PendingOp",
                    "RetryCount" = excluded."RetryCount",
                    "LastAttempt" = excluded."LastAttempt";
                """;
            cmd.Parameters.AddWithValue("$id", cid);
            cmd.Parameters.AddWithValue("$type", c.Type.ToString());
            cmd.Parameters.AddWithValue("$name", c.Name ?? string.Empty);
            cmd.Parameters.AddWithValue("$notes", DbValue(c.Notes));
            cmd.Parameters.AddWithValue("$fav", c.Favorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$created", FormatDateTime(c.CreatedAt));
            cmd.Parameters.AddWithValue("$updated", FormatDateTime(c.UpdatedAt));
            cmd.Parameters.AddWithValue("$deleted", FormatNullableDateTime(c.DeletedAt));
            cmd.Parameters.AddWithValue("$folderId", FormatNullableGuid(c.FolderId));

            cmd.Parameters.AddWithValue("$lu", DbValue(c.Login?.Username));
            cmd.Parameters.AddWithValue("$lp", DbValue(c.Login?.Password));
            cmd.Parameters.AddWithValue("$luris", c.Login is null ? DBNull.Value : FormatStringListJson(c.Login.Uris));
            cmd.Parameters.AddWithValue("$ltotp", DbValue(c.Login?.Totp));

            cmd.Parameters.AddWithValue("$ccn", DbValue(c.Card?.CardholderName));
            cmd.Parameters.AddWithValue("$cnum", DbValue(c.Card?.Number));
            cmd.Parameters.AddWithValue("$cbrand", DbValue(c.Card?.Brand));
            cmd.Parameters.AddWithValue("$cem", DbValue(c.Card?.ExpMonth));
            cmd.Parameters.AddWithValue("$cey", DbValue(c.Card?.ExpYear));
            cmd.Parameters.AddWithValue("$ccode", DbValue(c.Card?.Code));

            cmd.Parameters.AddWithValue("$ifn", DbValue(c.Identity?.FirstName));
            cmd.Parameters.AddWithValue("$iln", DbValue(c.Identity?.LastName));
            cmd.Parameters.AddWithValue("$iem", DbValue(c.Identity?.Email));
            cmd.Parameters.AddWithValue("$iph", DbValue(c.Identity?.Phone));
            cmd.Parameters.AddWithValue("$iad", DbValue(c.Identity?.Address));
            cmd.Parameters.AddWithValue("$issn", DbValue(c.Identity?.Ssn));
            cmd.Parameters.AddWithValue("$iun", DbValue(c.Identity?.Username));

            cmd.Parameters.AddWithValue("$snt", DbValue(c.SecureNote?.Text));
            cmd.Parameters.AddWithValue("$tags", string.Join(",", c.Tags ?? new List<string>()));
            cmd.Parameters.AddWithValue("$sync", c.SyncStatus ?? "synced");
            cmd.Parameters.AddWithValue("$pop", DbValue(c.PendingOp));
            cmd.Parameters.AddWithValue("$retry", c.RetryCount);
            cmd.Parameters.AddWithValue("$lastAtt", FormatNullableDateTime(c.LastAttempt));

            await cmd.ExecuteNonQueryAsync(ct);
        }

        // 重写子表（Fields）
        await using (var delFields = conn.CreateCommand())
        {
            delFields.Transaction = tx;
            delFields.CommandText = "DELETE FROM \"CipherField\" WHERE \"CipherId\" = $cid COLLATE NOCASE;";
            delFields.Parameters.AddWithValue("$cid", cid);
            await delFields.ExecuteNonQueryAsync(ct);
        }
        if (c.Fields is { Count: > 0 })
        {
            var idx = 0;
            foreach (var f in c.Fields)
            {
                await using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO "CipherField" ("Id", "CipherId", "Name", "Value", "Type", "Hidden")
                    VALUES ($id, $cid, $name, $val, $type, $hidden);
                    """;
                ins.Parameters.AddWithValue("$id", f.Id == 0 && idx > 0 ? idx : f.Id);
                ins.Parameters.AddWithValue("$cid", cid);
                ins.Parameters.AddWithValue("$name", f.Name ?? string.Empty);
                ins.Parameters.AddWithValue("$val", DbValue(f.Value));
                ins.Parameters.AddWithValue("$type", f.Type);
                ins.Parameters.AddWithValue("$hidden", f.Hidden ? 1 : 0);
                await ins.ExecuteNonQueryAsync(ct);
                idx++;
            }
        }

        // 重写子表（Fido2Credentials）
        await using (var delFido = conn.CreateCommand())
        {
            delFido.Transaction = tx;
            delFido.CommandText = "DELETE FROM \"Fido2Credential\" WHERE \"CipherId\" = $cid COLLATE NOCASE;";
            delFido.Parameters.AddWithValue("$cid", cid);
            await delFido.ExecuteNonQueryAsync(ct);
        }
        if (c.Fido2Credentials is { Count: > 0 })
        {
            var idx = 0;
            foreach (var f in c.Fido2Credentials)
            {
                await using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO "Fido2Credential" (
                        "Id", "CipherId", "CredentialId", "KeyType", "KeyAlgorithm", "KeyCurve", "KeyValue",
                        "RpId", "RpName", "UserName", "UserHandle", "UserDisplayName", "Counter", "Discoverable", "CreationDate"
                    ) VALUES (
                        $id, $cid, $credId, $kt, $ka, $kc, $kv,
                        $rpId, $rpName, $un, $uh, $udn, $counter, $disc, $cdate
                    );
                    """;
                ins.Parameters.AddWithValue("$id", f.Id == 0 && idx > 0 ? idx : f.Id);
                ins.Parameters.AddWithValue("$cid", cid);
                ins.Parameters.AddWithValue("$credId", f.CredentialId ?? string.Empty);
                ins.Parameters.AddWithValue("$kt", f.KeyType ?? "public-key");
                ins.Parameters.AddWithValue("$ka", f.KeyAlgorithm ?? "ECDSA");
                ins.Parameters.AddWithValue("$kc", f.KeyCurve ?? "P-256");
                ins.Parameters.AddWithValue("$kv", f.KeyValue ?? string.Empty);
                ins.Parameters.AddWithValue("$rpId", f.RpId ?? string.Empty);
                ins.Parameters.AddWithValue("$rpName", DbValue(f.RpName));
                ins.Parameters.AddWithValue("$un", DbValue(f.UserName));
                ins.Parameters.AddWithValue("$uh", DbValue(f.UserHandle));
                ins.Parameters.AddWithValue("$udn", DbValue(f.UserDisplayName));
                ins.Parameters.AddWithValue("$counter", f.Counter);
                ins.Parameters.AddWithValue("$disc", f.Discoverable ? 1 : 0);
                ins.Parameters.AddWithValue("$cdate", FormatDateTime(f.CreationDate));
                await ins.ExecuteNonQueryAsync(ct);
                idx++;
            }
        }
    }

    private static async Task DeleteCipherInTxAsync(SqliteConnection conn, SqliteTransaction tx, Guid id, CancellationToken ct)
    {
        var cid = FormatGuid(id);
        // 显式清理子表（防外部连接未开 FK 时遗留孤儿）再删主表
        await using (var cmd1 = conn.CreateCommand())
        {
            cmd1.Transaction = tx;
            cmd1.CommandText = "DELETE FROM \"CipherField\" WHERE \"CipherId\" = $cid COLLATE NOCASE;";
            cmd1.Parameters.AddWithValue("$cid", cid);
            await cmd1.ExecuteNonQueryAsync(ct);
        }
        await using (var cmd2 = conn.CreateCommand())
        {
            cmd2.Transaction = tx;
            cmd2.CommandText = "DELETE FROM \"Fido2Credential\" WHERE \"CipherId\" = $cid COLLATE NOCASE;";
            cmd2.Parameters.AddWithValue("$cid", cid);
            await cmd2.ExecuteNonQueryAsync(ct);
        }
        await using (var cmd3 = conn.CreateCommand())
        {
            cmd3.Transaction = tx;
            cmd3.CommandText = "DELETE FROM \"Ciphers\" WHERE \"Id\" = $cid COLLATE NOCASE;";
            cmd3.Parameters.AddWithValue("$cid", cid);
            await cmd3.ExecuteNonQueryAsync(ct);
        }
    }

    private static Cipher ReadCipher(SqliteDataReader r)
    {
        var lu = GetNullableString(r, 9);
        var lp = GetNullableString(r, 10);
        var luris = GetNullableString(r, 11);
        var ltotp = GetNullableString(r, 12);
        CipherLogin? login = (lu is not null || lp is not null || luris is not null || ltotp is not null)
            ? new CipherLogin { Username = lu, Password = lp, Uris = ParseStringListJson(luris), Totp = ltotp }
            : null;

        var ccn = GetNullableString(r, 13);
        var cnum = GetNullableString(r, 14);
        var cbrand = GetNullableString(r, 15);
        var cem = GetNullableString(r, 16);
        var cey = GetNullableString(r, 17);
        var ccode = GetNullableString(r, 18);
        CipherCard? card = (ccn is not null || cnum is not null || cbrand is not null || cem is not null || cey is not null || ccode is not null)
            ? new CipherCard { CardholderName = ccn, Number = cnum, Brand = cbrand, ExpMonth = cem, ExpYear = cey, Code = ccode }
            : null;

        var ifn = GetNullableString(r, 19);
        var iln = GetNullableString(r, 20);
        var iem = GetNullableString(r, 21);
        var iph = GetNullableString(r, 22);
        var iad = GetNullableString(r, 23);
        var issn = GetNullableString(r, 24);
        var iun = GetNullableString(r, 25);
        CipherIdentity? identity = (ifn is not null || iln is not null || iem is not null || iph is not null || iad is not null || issn is not null || iun is not null)
            ? new CipherIdentity { FirstName = ifn, LastName = iln, Email = iem, Phone = iph, Address = iad, Ssn = issn, Username = iun }
            : null;

        var snt = GetNullableString(r, 26);
        CipherNote? secureNote = snt is not null ? new CipherNote { Text = snt } : null;

        var tagsStr = r.IsDBNull(27) ? string.Empty : r.GetString(27);
        var tags = tagsStr.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

        return new Cipher
        {
            Id = ParseGuid(r.GetString(0)),
            Type = Enum.Parse<CipherType>(r.GetString(1), ignoreCase: true),
            Name = r.GetString(2),
            Notes = GetNullableString(r, 3),
            Favorite = r.GetInt64(4) != 0,
            CreatedAt = ParseDateTime(r.GetString(5)),
            UpdatedAt = ParseDateTime(r.GetString(6)),
            DeletedAt = ParseNullableDateTime(r, 7),
            FolderId = ParseNullableGuid(r, 8),
            Login = login,
            Card = card,
            Identity = identity,
            SecureNote = secureNote,
            Tags = tags,
            SyncStatus = r.GetString(28),
            PendingOp = GetNullableString(r, 29),
            RetryCount = r.GetInt32(30),
            LastAttempt = ParseNullableDateTime(r, 31),
        };
    }

    private static CipherField ReadCipherField(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(0),
        Name = r.GetString(2),
        Value = GetNullableString(r, 3),
        Type = r.GetInt32(4),
        Hidden = r.GetInt64(5) != 0,
    };

    private static Fido2Credential ReadFido2Credential(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(0),
        CredentialId = r.GetString(2),
        KeyType = r.GetString(3),
        KeyAlgorithm = r.GetString(4),
        KeyCurve = r.GetString(5),
        KeyValue = r.GetString(6),
        RpId = r.GetString(7),
        RpName = GetNullableString(r, 8),
        UserName = GetNullableString(r, 9),
        UserHandle = GetNullableString(r, 10),
        UserDisplayName = GetNullableString(r, 11),
        Counter = r.GetInt32(12),
        Discoverable = r.GetInt64(13) != 0,
        CreationDate = ParseDateTime(r.GetString(14)),
    };

    // ───────────────────────────── Folders ─────────────────────────────

    public async Task<Folder?> FindFolderAsync(Guid id, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT "Id", "Name", "CreatedAt", "UpdatedAt", "SyncStatus", "PendingOp", "RetryCount", "LastAttempt"
            FROM "Folders" WHERE "Id" = $id COLLATE NOCASE LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", FormatGuid(id));
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadFolder(reader) : null;
    }

    public async Task<bool> FolderExistsAsync(Guid id, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM \"Folders\" WHERE \"Id\" = $id COLLATE NOCASE LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", FormatGuid(id));
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    public async Task<List<Folder>> GetAllFoldersAsync(bool excludePendingDelete = false, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        var list = new List<Folder>();
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = excludePendingDelete
            ? """
              SELECT "Id", "Name", "CreatedAt", "UpdatedAt", "SyncStatus", "PendingOp", "RetryCount", "LastAttempt"
              FROM "Folders" WHERE "SyncStatus" != 'pending' OR "PendingOp" IS NULL OR "PendingOp" != 'delete';
              """
            : """
              SELECT "Id", "Name", "CreatedAt", "UpdatedAt", "SyncStatus", "PendingOp", "RetryCount", "LastAttempt"
              FROM "Folders";
              """;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadFolder(reader));
        return list;
    }

    public List<Folder> GetActiveFolders()
    {
        using var lease = OpenConnection();
        var list = new List<Folder>();
        using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT "Id", "Name", "CreatedAt", "UpdatedAt", "SyncStatus", "PendingOp", "RetryCount", "LastAttempt"
            FROM "Folders" WHERE "SyncStatus" != 'pending' OR "PendingOp" IS NULL OR "PendingOp" != 'delete';
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(ReadFolder(reader));
        return list;
    }

    public async Task<List<Folder>> GetPendingOrFailedFoldersAsync(int limit, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        var list = new List<Folder>();
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT "Id", "Name", "CreatedAt", "UpdatedAt", "SyncStatus", "PendingOp", "RetryCount", "LastAttempt"
            FROM "Folders"
            WHERE "SyncStatus" IN ('pending', 'failed')
            ORDER BY "LastAttempt" ASC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadFolder(reader));
        return list;
    }

    public async Task UpsertFolderAsync(Folder folder, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        BindUpsertFolderCommand(cmd, folder);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpsertFoldersAsync(IEnumerable<Folder> folders, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await lease.Connection.BeginTransactionAsync(ct);
        foreach (var f in folders)
        {
            await using var cmd = lease.Connection.CreateCommand();
            cmd.Transaction = tx;
            BindUpsertFolderCommand(cmd, f);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task ReplaceFolderKeyAsync(Guid oldId, Folder replacement, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await lease.Connection.BeginTransactionAsync(ct);
        await using (var del = lease.Connection.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM \"Folders\" WHERE \"Id\" = $id COLLATE NOCASE;";
            del.Parameters.AddWithValue("$id", FormatGuid(oldId));
            await del.ExecuteNonQueryAsync(ct);
        }
        await using (var ins = lease.Connection.CreateCommand())
        {
            ins.Transaction = tx;
            BindUpsertFolderCommand(ins, replacement);
            await ins.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task DeleteFolderAsync(Guid id, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM \"Folders\" WHERE \"Id\" = $id COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$id", FormatGuid(id));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteFoldersAsync(IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await lease.Connection.BeginTransactionAsync(ct);
        foreach (var id in ids)
        {
            await using var cmd = lease.Connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM \"Folders\" WHERE \"Id\" = $id COLLATE NOCASE;";
            cmd.Parameters.AddWithValue("$id", FormatGuid(id));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    private static void BindUpsertFolderCommand(SqliteCommand cmd, Folder f)
    {
        cmd.CommandText = """
            INSERT INTO "Folders" ("Id", "Name", "CreatedAt", "UpdatedAt", "SyncStatus", "PendingOp", "RetryCount", "LastAttempt")
            VALUES ($id, $name, $created, $updated, $sync, $pop, $retry, $lastAtt)
            ON CONFLICT("Id") DO UPDATE SET
                "Name" = excluded."Name",
                "CreatedAt" = excluded."CreatedAt",
                "UpdatedAt" = excluded."UpdatedAt",
                "SyncStatus" = excluded."SyncStatus",
                "PendingOp" = excluded."PendingOp",
                "RetryCount" = excluded."RetryCount",
                "LastAttempt" = excluded."LastAttempt";
            """;
        cmd.Parameters.AddWithValue("$id", FormatGuid(f.Id));
        cmd.Parameters.AddWithValue("$name", f.Name ?? string.Empty);
        cmd.Parameters.AddWithValue("$created", FormatDateTime(f.CreatedAt));
        cmd.Parameters.AddWithValue("$updated", FormatDateTime(f.UpdatedAt));
        cmd.Parameters.AddWithValue("$sync", f.SyncStatus ?? "synced");
        cmd.Parameters.AddWithValue("$pop", DbValue(f.PendingOp));
        cmd.Parameters.AddWithValue("$retry", f.RetryCount);
        cmd.Parameters.AddWithValue("$lastAtt", FormatNullableDateTime(f.LastAttempt));
    }

    private static Folder ReadFolder(SqliteDataReader r) => new()
    {
        Id = ParseGuid(r.GetString(0)),
        Name = r.GetString(1),
        CreatedAt = ParseDateTime(r.GetString(2)),
        UpdatedAt = ParseDateTime(r.GetString(3)),
        SyncStatus = r.GetString(4),
        PendingOp = GetNullableString(r, 5),
        RetryCount = r.GetInt32(6),
        LastAttempt = ParseNullableDateTime(r, 7),
    };

    // ───────────────────────────── PasskeyCredentials ─────────────────────────────

    public async Task<PasskeyCredentialRecord?> FindPasskeyByCredentialIdAsync(string credentialId, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT "Id", "CredentialId", "RpId", "RpName", "UserName", "UserHandle", "PublicKey", "EncryptedPrivateKey", "Counter", "CreatedAt"
            FROM "PasskeyCredentials" WHERE "CredentialId" = $cid LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$cid", credentialId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadPasskey(reader) : null;
    }

    public async Task<List<PasskeyCredentialRecord>> GetAllPasskeysAsync(bool descending = true, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        var list = new List<PasskeyCredentialRecord>();
        await using var cmd = lease.Connection.CreateCommand();
        var dir = descending ? "DESC" : "ASC";
        cmd.CommandText = $"""
            SELECT "Id", "CredentialId", "RpId", "RpName", "UserName", "UserHandle", "PublicKey", "EncryptedPrivateKey", "Counter", "CreatedAt"
            FROM "PasskeyCredentials" ORDER BY "CreatedAt" {dir};
            """;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadPasskey(reader));
        return list;
    }

    public List<PasskeyCredentialRecord> GetAllPasskeysOrderedAsc()
    {
        using var lease = OpenConnection();
        var list = new List<PasskeyCredentialRecord>();
        using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            SELECT "Id", "CredentialId", "RpId", "RpName", "UserName", "UserHandle", "PublicKey", "EncryptedPrivateKey", "Counter", "CreatedAt"
            FROM "PasskeyCredentials" ORDER BY "CreatedAt" ASC;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(ReadPasskey(reader));
        return list;
    }

    public async Task<List<PasskeyCredentialRecord>> GetPasskeysByRpIdAsync(string rpId, bool ignoreCase = false, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        var list = new List<PasskeyCredentialRecord>();
        await using var cmd = lease.Connection.CreateCommand();
        var collate = ignoreCase ? " COLLATE NOCASE" : "";
        cmd.CommandText = $"""
            SELECT "Id", "CredentialId", "RpId", "RpName", "UserName", "UserHandle", "PublicKey", "EncryptedPrivateKey", "Counter", "CreatedAt"
            FROM "PasskeyCredentials" WHERE "RpId" = $rpId{collate} ORDER BY "CreatedAt" DESC;
            """;
        cmd.Parameters.AddWithValue("$rpId", rpId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadPasskey(reader));
        return list;
    }

    public bool AnyPasskeys()
    {
        using var lease = OpenConnection();
        using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM \"PasskeyCredentials\" LIMIT 1;";
        return cmd.ExecuteScalar() is not null;
    }

    public async Task<bool> PasskeyExistsAsync(string credentialId, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM \"PasskeyCredentials\" WHERE \"CredentialId\" = $cid LIMIT 1;";
        cmd.Parameters.AddWithValue("$cid", credentialId);
        return await cmd.ExecuteScalarAsync(ct) is not null;
    }

    public async Task UpsertPasskeyAsync(PasskeyCredentialRecord p, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO "PasskeyCredentials" (
                "Id", "CredentialId", "RpId", "RpName", "UserName", "UserHandle",
                "PublicKey", "EncryptedPrivateKey", "Counter", "CreatedAt"
            ) VALUES (
                $id, $cid, $rpId, $rpName, $un, $uh, $pk, $epk, $counter, $created
            )
            ON CONFLICT("Id") DO UPDATE SET
                "CredentialId" = excluded."CredentialId",
                "RpId" = excluded."RpId",
                "RpName" = excluded."RpName",
                "UserName" = excluded."UserName",
                "UserHandle" = excluded."UserHandle",
                "PublicKey" = excluded."PublicKey",
                "EncryptedPrivateKey" = excluded."EncryptedPrivateKey",
                "Counter" = excluded."Counter",
                "CreatedAt" = excluded."CreatedAt";
            """;
        cmd.Parameters.AddWithValue("$id", FormatGuid(p.Id));
        cmd.Parameters.AddWithValue("$cid", p.CredentialId);
        cmd.Parameters.AddWithValue("$rpId", p.RpId);
        cmd.Parameters.AddWithValue("$rpName", DbValue(p.RpName));
        cmd.Parameters.AddWithValue("$un", DbValue(p.UserName));
        cmd.Parameters.AddWithValue("$uh", DbValue(p.UserHandle));
        cmd.Parameters.AddWithValue("$pk", p.PublicKey);
        cmd.Parameters.AddWithValue("$epk", p.EncryptedPrivateKey);
        cmd.Parameters.AddWithValue("$counter", p.Counter);
        cmd.Parameters.AddWithValue("$created", FormatDateTime(p.CreatedAt));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdatePasskeyCounterAsync(Guid id, int counter, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "UPDATE \"PasskeyCredentials\" SET \"Counter\" = $counter WHERE \"Id\" = $id COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$counter", counter);
        cmd.Parameters.AddWithValue("$id", FormatGuid(id));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeletePasskeyByCredentialIdAsync(string credentialId, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM \"PasskeyCredentials\" WHERE \"CredentialId\" = $cid;";
        cmd.Parameters.AddWithValue("$cid", credentialId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeletePasskeyAsync(Guid id, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var cmd = lease.Connection.CreateCommand();
        cmd.CommandText = "DELETE FROM \"PasskeyCredentials\" WHERE \"Id\" = $id COLLATE NOCASE;";
        cmd.Parameters.AddWithValue("$id", FormatGuid(id));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpsertPasskeysAsync(IEnumerable<PasskeyCredentialRecord> records, CancellationToken ct = default)
    {
        await using var lease = await OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await lease.Connection.BeginTransactionAsync(ct);
        foreach (var p in records)
        {
            await using var cmd = lease.Connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO "PasskeyCredentials" (
                    "Id", "CredentialId", "RpId", "RpName", "UserName", "UserHandle",
                    "PublicKey", "EncryptedPrivateKey", "Counter", "CreatedAt"
                ) VALUES (
                    $id, $cid, $rpId, $rpName, $un, $uh, $pk, $epk, $counter, $created
                )
                ON CONFLICT("Id") DO UPDATE SET
                    "CredentialId" = excluded."CredentialId",
                    "RpId" = excluded."RpId",
                    "RpName" = excluded."RpName",
                    "UserName" = excluded."UserName",
                    "UserHandle" = excluded."UserHandle",
                    "PublicKey" = excluded."PublicKey",
                    "EncryptedPrivateKey" = excluded."EncryptedPrivateKey",
                    "Counter" = excluded."Counter",
                    "CreatedAt" = excluded."CreatedAt";
                """;
            cmd.Parameters.AddWithValue("$id", FormatGuid(p.Id));
            cmd.Parameters.AddWithValue("$cid", p.CredentialId);
            cmd.Parameters.AddWithValue("$rpId", p.RpId);
            cmd.Parameters.AddWithValue("$rpName", DbValue(p.RpName));
            cmd.Parameters.AddWithValue("$un", DbValue(p.UserName));
            cmd.Parameters.AddWithValue("$uh", DbValue(p.UserHandle));
            cmd.Parameters.AddWithValue("$pk", p.PublicKey);
            cmd.Parameters.AddWithValue("$epk", p.EncryptedPrivateKey);
            cmd.Parameters.AddWithValue("$counter", p.Counter);
            cmd.Parameters.AddWithValue("$created", FormatDateTime(p.CreatedAt));
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    private static PasskeyCredentialRecord ReadPasskey(SqliteDataReader r) => new()
    {
        Id = ParseGuid(r.GetString(0)),
        CredentialId = r.GetString(1),
        RpId = r.GetString(2),
        RpName = GetNullableString(r, 3),
        UserName = GetNullableString(r, 4),
        UserHandle = GetNullableString(r, 5),
        PublicKey = r.GetString(6),
        EncryptedPrivateKey = r.GetString(7),
        Counter = r.GetInt32(8),
        CreatedAt = ParseDateTime(r.GetString(9)),
    };
}
