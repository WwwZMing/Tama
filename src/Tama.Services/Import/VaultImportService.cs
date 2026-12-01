using System.Text.Json;
using Tama.Core.Contracts;
using Tama.Core.Exceptions;
using Tama.Core.Formats;
using Tama.Core.Models;
using Tama.Data.Database;
using Tama.Services.Vault;
using Serilog;

namespace Tama.Services.Import;

/// <summary>
/// Tama 自家 JSON 备份（<c>tama-json</c>）的还原。实现 <see cref="IVaultImportApi"/>。
///
/// 与 <see cref="KeePassImportService"/> 的分工：那个吃 KDBX、只产 Login；
/// 这个吃自家格式、要还原四种类型 + 标签 + 自定义字段 + 文件夹。
///
/// 落库一律走 <see cref="CipherService.Create"/>，不自己写 DbContext——
/// 这样导入的条目和手工新建的走**同一条**乐观写入链路（本地加密落库 + 有账号则推送 +
/// 失败留 pending 给 SyncWorker 重试）。绕过它自己插库的话，导入的条目永远不会被推上云端。
/// </summary>
public class VaultImportService : IVaultImportApi
{
    private readonly CipherService _cipher;
    private readonly FolderService _folders;
    private readonly TamaDbContext _dbVault;
    private static readonly ILogger Log = Serilog.Log.ForContext<VaultImportService>();
    private readonly IPasskeyApi? _passkeys;

    /// <param name="passkeys">
    /// 还原 v3 备份里的通行密钥。可空只为单测方便（只测条目时不必造平台服务）；
    /// 真遇到备份里有通行密钥却没接上时，会写进 <see cref="VaultImportResponse.Warnings"/>，
    /// 不会假装还原成功。
    /// </param>
    public VaultImportService(CipherService cipher, FolderService folders, TamaDbContext dbVault,
        IPasskeyApi? passkeys = null)
    {
        _cipher = cipher;
        _folders = folders;
        _dbVault = dbVault;
        _passkeys = passkeys;
    }

    // ═══════════════════════ 预览 ═══════════════════════

    /// <summary>只读预览；任何解析失败都收成 <see cref="VaultImportPreview.Error"/>，不抛异常（UI 要能显示原因）。</summary>
    public VaultImportPreview Preview(byte[] file)
    {
        if (file == null || file.Length == 0)
            return VaultImportPreview.NotTamaVault("文件为空");

        if (!TryParse(file, out var root, out var error))
            return VaultImportPreview.NotTamaVault(error!);

        var types = root!.Items
            .Where(i => i != null)
            .GroupBy(i => ResolveType(i))
            .Select(g => new VaultImportTypeCount(TypeLabel(g.Key), g.Count()))
            .OrderBy(t => t.Type, StringComparer.Ordinal)
            .ToList();

        var folders = root.Items
            .Where(i => i != null && !string.IsNullOrWhiteSpace(i.Folder))
            .Select(i => i.Folder!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        return new VaultImportPreview(
            IsTamaVault: true,
            Format: root.Format,
            Version: root.Version,
            Error: null,
            Total: root.Items.Count(i => i != null),
            Types: types,
            Folders: folders,
            ExportedAt: root.ExportedAt == default ? null : root.ExportedAt,
            Passkeys: root.Passkeys?.Count ?? 0);
    }

    // ═══════════════════════ 导入 ═══════════════════════

    public async Task<VaultImportResponse> Import(byte[] file, VaultImportOptions? options = null)
    {
        options ??= new VaultImportOptions();

        if (file == null || file.Length == 0)
            throw new TamaException("文件为空");

        if (!TryParse(file, out var root, out var error))
            throw new TamaException(error ?? "无法解析备份文件");

        var items = root!.Items.Where(i => i != null).ToList();
        var warnings = new List<string>();

        // === 文件夹：按名字映射到本地 Id，缺的建出来（同名复用，不重复建）===
        var folderMap = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var foldersCreated = 0;

        if (options.ImportCiphers && options.RestoreFolders)
        {
            var existing = await _dbVault.GetAllFoldersAsync();
            foreach (var f in existing.Where(f => !f.IsPendingDelete))
                folderMap.TryAdd(f.Name, f.Id);

            var wanted = items
                .Select(i => i.Folder)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n!)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            foreach (var name in wanted)
            {
                if (folderMap.ContainsKey(name)) continue;
                var created = await _folders.Create(name);
                if (Guid.TryParse(created.Id, out var gid))
                {
                    folderMap[name] = gid;
                    foldersCreated++;
                }
                else
                {
                    warnings.Add($"文件夹「{name}」创建失败，其中条目归入未分类");
                }
            }
        }

        // === 去重集合：同类型 + 同名称 + 同用户名 ===
        var existingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (options.ImportCiphers && options.SkipDuplicates)
        {
            var existing = await _dbVault.GetAllCiphersAsync(excludeDeleted: true);
            foreach (var e in existing)
                existingKeys.Add(DuplicateKey(e.Type, e.Name, e.Login?.Username));
        }

        var imported = 0;
        var skipped = 0;

        if (options.ImportCiphers)
        {
            foreach (var item in items)
            {
                var type = ResolveType(item);
                var login = ResolveLogin(item);

                if (options.SkipDuplicates &&
                    existingKeys.Contains(DuplicateKey(type, item.Name, login?.Username)))
                {
                    skipped++;
                    continue;
                }

                Guid? folderId = null;
                if (options.RestoreFolders &&
                    !string.IsNullOrWhiteSpace(item.Folder) &&
                    folderMap.TryGetValue(item.Folder!, out var fid))
                {
                    folderId = fid;
                }

                await _cipher.Create(new CreateCipherRequest
                {
                    Type = (int)type,
                    Name = item.Name ?? "",
                    Notes = item.Notes,
                    Favorite = item.Favorite,
                    CreatedAt = item.CreatedAt,
                    UpdatedAt = item.UpdatedAt,
                    FolderId = folderId?.ToString(),
                    Login = login != null ? new CipherLoginRequest
                    {
                        Username = login.Username,
                        Password = login.Password,
                        Totp = login.Totp,
                        Uris = login.Uris,
                    } : null,
                    Card = item.Card != null ? new CipherCardRequest
                    {
                        CardholderName = item.Card.CardholderName,
                        Number = item.Card.Number,
                        Brand = item.Card.Brand,
                        ExpMonth = item.Card.ExpMonth,
                        ExpYear = item.Card.ExpYear,
                        Code = item.Card.Code,
                    } : null,
                    Identity = item.Identity != null ? new CipherIdentityRequest
                    {
                        FirstName = item.Identity.FirstName,
                        LastName = item.Identity.LastName,
                        Email = item.Identity.Email,
                        Phone = item.Identity.Phone,
                        Address = item.Identity.Address,
                        Ssn = item.Identity.Ssn,
                        Username = item.Identity.Username,
                    } : null,
                    Tags = item.Tags,
                    Fields = item.Fields?.Select(f => new CipherFieldRequest
                    {
                        Name = f.Name ?? "",
                        Value = f.Value,
                        Type = f.Type,
                        Hidden = f.Hidden,
                    }).ToList(),
                });

                // 同一份文件里出现两条完全一样的条目时，后一条也要被自己的前一条挡住
                existingKeys.Add(DuplicateKey(type, item.Name, login?.Username));
                imported++;
            }
        }

        // === 通行密钥（v3）：与条目同一次操作里还原，支持按需勾选 ===
        var passkeysImported = 0;
        if (options.ImportPasskeys && root.Passkeys is { Count: > 0 } backupPasskeys)
        {
            if (_passkeys is null)
            {
                warnings.Add($"备份里有 {backupPasskeys.Count} 枚通行密钥，但当前环境没有通行密钥服务，未能还原");
            }
            else
            {
                var pr = await _passkeys.ImportEntries(backupPasskeys.Select(p => new PasskeyBackupEntry(
                    p.CredentialId ?? string.Empty,
                    p.RpId ?? string.Empty,
                    p.RpName,
                    p.UserName,
                    p.UserHandle,
                    p.KeyValue ?? string.Empty,
                    p.Counter,
                    p.CreatedAt ?? DateTime.UtcNow)).ToList());

                passkeysImported = pr.Imported;
                warnings.AddRange(pr.Warnings);
            }
        }

        Log.Information("Vault import (tama-json v{Version}): {Imported} imported, {Skipped} skipped, {Folders} folders, {Passkeys} passkeys created",
            root.Version, imported, skipped, foldersCreated, passkeysImported);

        return new VaultImportResponse(imported, skipped, foldersCreated, warnings, passkeysImported);
    }

    // ═══════════════════════ 统一 JSON 预览与选择性导入（Tama + Bitwarden） ═══════════════════════

    /// <summary>
    /// 统一 JSON 预览（NativeAOT 零反射）：
    /// 自动识别 Tama JSON 备份（tama-json v1~v3）与 Bitwarden 明文 JSON 导出。
    /// </summary>
    public UnifiedImportPreview PreviewUnified(byte[] file)
    {
        if (file == null || file.Length == 0)
            return UnifiedImportPreview.Failed("文件为空");

        // 1. 优先尝试 Tama 备份格式
        var tamaPreview = Preview(file);
        if (tamaPreview.IsTamaVault)
        {
            return new UnifiedImportPreview(
                Format: "tama-json",
                FormatLabel: $"Tama 备份 (v{tamaPreview.Version})",
                Version: tamaPreview.Version,
                Error: null,
                TotalCiphers: tamaPreview.Total,
                Types: tamaPreview.Types,
                Folders: tamaPreview.Folders,
                Passkeys: tamaPreview.Passkeys,
                ExportedAt: tamaPreview.ExportedAt);
        }

        // 2. 识别 Bitwarden 明文 JSON 导出（encrypted: false + items[]）
        try
        {
            using var doc = JsonDocument.Parse(file);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return UnifiedImportPreview.Failed("JSON 根节点必须是对象");

            if (root.TryGetProperty("encrypted", out var encProp) && encProp.ValueKind == JsonValueKind.True)
                return UnifiedImportPreview.Failed("该 Bitwarden 导出文件已加密，请重新导出「未加密 JSON」后再导入");

            if (!root.TryGetProperty("items", out var itemsProp) || itemsProp.ValueKind != JsonValueKind.Array)
                return UnifiedImportPreview.Failed(tamaPreview.Error ?? "无法识别的 JSON 格式（支持 Tama 备份或 Bitwarden 明文 JSON）");

            var folders = new List<string>();
            if (root.TryGetProperty("folders", out var foldersProp) && foldersProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in foldersProp.EnumerateArray())
                {
                    if (f.ValueKind == JsonValueKind.Object &&
                        f.TryGetProperty("name", out var np) &&
                        np.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(np.GetString()))
                    {
                        folders.Add(np.GetString()!);
                    }
                }
            }

            var typeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            var totalCiphers = 0;
            var passkeys = 0;

            foreach (var item in itemsProp.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                totalCiphers++;
                var typeInt = item.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.Number
                    ? tp.GetInt32()
                    : 1;
                var label = TypeLabel(typeInt is >= 1 and <= 4 ? (CipherType)typeInt : CipherType.SecureNote);
                if (typeInt is < 1 or > 4) label = "其它";
                typeCounts[label] = typeCounts.GetValueOrDefault(label) + 1;

                if (item.TryGetProperty("login", out var login) &&
                    login.ValueKind == JsonValueKind.Object &&
                    login.TryGetProperty("fido2Credentials", out var fido) &&
                    fido.ValueKind == JsonValueKind.Array)
                {
                    passkeys += fido.GetArrayLength();
                }
            }

            var typeList = typeCounts
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new VaultImportTypeCount(kv.Key, kv.Value))
                .ToList();

            return new UnifiedImportPreview(
                Format: "bitwarden-json",
                FormatLabel: "Bitwarden 明文 JSON",
                Version: 1,
                Error: null,
                TotalCiphers: totalCiphers,
                Types: typeList,
                Folders: folders.Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToList(),
                Passkeys: passkeys);
        }
        catch (JsonException ex)
        {
            return UnifiedImportPreview.Failed("不是有效的 JSON 文件：" + ex.Message);
        }
    }

    public async Task<VaultImportResponse> ImportUnified(byte[] file, VaultImportOptions? options = null)
    {
        options ??= new VaultImportOptions();

        var preview = PreviewUnified(file);
        if (!preview.IsValid)
            throw new TamaException(preview.Error ?? "无法解析备份文件");

        if (preview.Format == "tama-json")
            return await Import(file, options);

        // Bitwarden 明文 JSON 选择性导入（纯 JsonDocument，AOT 零反射）
        var warnings = new List<string>();
        var imported = 0;
        var skipped = 0;
        var foldersCreated = 0;
        var passkeysImported = 0;

        if (options.ImportCiphers)
        {
            using var doc = JsonDocument.Parse(file);
            var root = doc.RootElement;

            // 1. 文件夹映射（Bitwarden folderId -> 本地 Guid 字符串）
            var bwFolderIdToLocal = new Dictionary<string, string>(StringComparer.Ordinal);
            if (options.RestoreFolders &&
                root.TryGetProperty("folders", out var foldersProp) &&
                foldersProp.ValueKind == JsonValueKind.Array)
            {
                var existingByName = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var ef in await _dbVault.GetAllFoldersAsync())
                {
                    if (!ef.IsPendingDelete)
                        existingByName.TryAdd(ef.Name, ef.Id.ToString());
                }

                foreach (var f in foldersProp.EnumerateArray())
                {
                    if (f.ValueKind != JsonValueKind.Object) continue;
                    var bwId = GetJsonString(f, "id");
                    var name = GetJsonString(f, "name");
                    if (string.IsNullOrWhiteSpace(bwId) || string.IsNullOrWhiteSpace(name)) continue;

                    if (existingByName.TryGetValue(name, out var existingId))
                    {
                        bwFolderIdToLocal[bwId] = existingId;
                    }
                    else
                    {
                        var created = await _folders.Create(name);
                        existingByName[name] = created.Id;
                        bwFolderIdToLocal[bwId] = created.Id;
                        foldersCreated++;
                    }
                }
            }

            // 2. 去重键集合（与 Tama 导入同一规则：同类型 + 同名称 + 同用户名）
            var existingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (options.SkipDuplicates)
            {
                foreach (var e in await _dbVault.GetAllCiphersAsync(excludeDeleted: true))
                    existingKeys.Add(DuplicateKey(e.Type, e.Name, e.Login?.Username));
            }

            // 3. 逐条走 CipherService.Create（本地加密落库 + 离线队列推送）
            if (root.TryGetProperty("items", out var itemsProp) && itemsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in itemsProp.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var type = item.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.Number
                        ? tp.GetInt32()
                        : 1;
                    if (type is < 1 or > 4) type = 2;

                    var name = GetJsonString(item, "name") ?? "";
                    var notes = GetJsonString(item, "notes");
                    var favorite = item.TryGetProperty("favorite", out var fp) && fp.ValueKind == JsonValueKind.True;
                    var bwFolderId = GetJsonString(item, "folderId");
                    string? localFolderId = null;
                    if (options.RestoreFolders && !string.IsNullOrEmpty(bwFolderId))
                        bwFolderIdToLocal.TryGetValue(bwFolderId, out localFolderId);

                    CipherLoginRequest? loginReq = null;
                    if (type == 1 && item.TryGetProperty("login", out var loginEl) && loginEl.ValueKind == JsonValueKind.Object)
                    {
                        var uris = new List<string>();
                        if (loginEl.TryGetProperty("uris", out var urisEl) && urisEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var u in urisEl.EnumerateArray())
                            {
                                var uriStr = u.ValueKind == JsonValueKind.Object
                                    ? GetJsonString(u, "uri")
                                    : (u.ValueKind == JsonValueKind.String ? u.GetString() : null);
                                if (!string.IsNullOrWhiteSpace(uriStr)) uris.Add(uriStr);
                            }
                        }
                        loginReq = new CipherLoginRequest
                        {
                            Username = GetJsonString(loginEl, "username"),
                            Password = GetJsonString(loginEl, "password"),
                            Totp = GetJsonString(loginEl, "totp"),
                            Uris = uris.Count > 0 ? uris : null,
                        };
                    }

                    var dupKey = DuplicateKey((CipherType)type, name, loginReq?.Username);
                    if (options.SkipDuplicates && existingKeys.Contains(dupKey))
                    {
                        skipped++;
                        continue;
                    }

                    CipherCardRequest? cardReq = null;
                    if (type == 3 && item.TryGetProperty("card", out var cardEl) && cardEl.ValueKind == JsonValueKind.Object)
                    {
                        cardReq = new CipherCardRequest
                        {
                            CardholderName = GetJsonString(cardEl, "cardholderName"),
                            Number = GetJsonString(cardEl, "number"),
                            Brand = GetJsonString(cardEl, "brand"),
                            ExpMonth = GetJsonString(cardEl, "expMonth"),
                            ExpYear = GetJsonString(cardEl, "expYear"),
                            Code = GetJsonString(cardEl, "code"),
                        };
                    }

                    CipherIdentityRequest? idReq = null;
                    if (type == 4 && item.TryGetProperty("identity", out var idEl) && idEl.ValueKind == JsonValueKind.Object)
                    {
                        var addr = string.Join(" ", new[]
                        {
                            GetJsonString(idEl, "address1"),
                            GetJsonString(idEl, "address2"),
                            GetJsonString(idEl, "address3"),
                            GetJsonString(idEl, "city"),
                            GetJsonString(idEl, "state"),
                            GetJsonString(idEl, "postalCode"),
                            GetJsonString(idEl, "country"),
                        }.Where(s => !string.IsNullOrWhiteSpace(s)));
                        idReq = new CipherIdentityRequest
                        {
                            FirstName = GetJsonString(idEl, "firstName"),
                            LastName = GetJsonString(idEl, "lastName"),
                            Email = GetJsonString(idEl, "email"),
                            Phone = GetJsonString(idEl, "phone"),
                            Address = string.IsNullOrWhiteSpace(addr) ? null : addr,
                            Ssn = GetJsonString(idEl, "ssn"),
                            Username = GetJsonString(idEl, "username"),
                        };
                    }

                    List<CipherFieldRequest>? fieldsReq = null;
                    if (item.TryGetProperty("fields", out var fieldsEl) && fieldsEl.ValueKind == JsonValueKind.Array)
                    {
                        fieldsReq = new List<CipherFieldRequest>();
                        foreach (var f in fieldsEl.EnumerateArray())
                        {
                            if (f.ValueKind != JsonValueKind.Object) continue;
                            var fn = GetJsonString(f, "name");
                            if (string.IsNullOrWhiteSpace(fn)) continue;
                            var ft = f.TryGetProperty("type", out var ftp) && ftp.ValueKind == JsonValueKind.Number ? ftp.GetInt32() : 0;
                            fieldsReq.Add(new CipherFieldRequest
                            {
                                Name = fn,
                                Value = GetJsonString(f, "value"),
                                Type = ft,
                                Hidden = ft == 1,
                            });
                        }
                    }

                    await _cipher.Create(new CreateCipherRequest
                    {
                        Type = type,
                        Name = name,
                        Notes = notes,
                        Favorite = favorite,
                        FolderId = localFolderId,
                        Login = loginReq,
                        Card = cardReq,
                        Identity = idReq,
                        Fields = fieldsReq is { Count: > 0 } ? fieldsReq : null,
                    });

                    existingKeys.Add(dupKey);
                    imported++;
                }
            }
        }

        if (options.ImportPasskeys && preview.Passkeys > 0)
        {
            if (_passkeys is null)
            {
                warnings.Add($"备份里有 {preview.Passkeys} 枚通行密钥，但当前环境没有通行密钥服务，未能还原");
            }
            else
            {
                var pr = await _passkeys.ImportFromBitwardenJson(file);
                passkeysImported = pr.Imported;
                warnings.AddRange(pr.Warnings);
            }
        }

        Log.Information("Vault import (bitwarden-json): {Imported} imported, {Skipped} skipped, {Folders} folders, {Passkeys} passkeys created",
            imported, skipped, foldersCreated, passkeysImported);

        return new VaultImportResponse(imported, skipped, foldersCreated, warnings, passkeysImported);
    }

    private static string? GetJsonString(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.String)
            return null;
        return el.GetString();
    }

    // ═══════════════════════ 解析与映射 ═══════════════════════

    /// <summary>解析并校验是自家备份。失败时给出**能直接给用户看**的原因。</summary>
    private static bool TryParse(byte[] file, out TamaVaultFile? root, out string? error)
    {
        root = null;
        error = null;

        TamaVaultFile? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(file, TamaServicesJsonContext.Default.TamaVaultFile);
        }
        catch (JsonException ex)
        {
            error = "不是有效的 JSON 文件：" + ex.Message;
            return false;
        }

        if (parsed == null)
        {
            error = "文件内容为空";
            return false;
        }

        // 格式标记是唯一的判据：用户很容易把别家的导出（Bitwarden/1Password）选到这里来，
        // 那些文件也是合法 JSON，不挡住的话会被当成"0 条"静默导入成功。
        if (!string.Equals(parsed.Format, TamaVaultJson.Format, StringComparison.OrdinalIgnoreCase))
        {
            error = string.IsNullOrWhiteSpace(parsed.Format)
                ? "缺少 format 标记，不是 Tama 备份文件"
                : $"不是 Tama 备份文件（format=\"{parsed.Format}\"）";
            return false;
        }

        if (parsed.Version > TamaVaultJson.CurrentVersion)
        {
            error = $"备份版本 v{parsed.Version} 比当前应用（v{TamaVaultJson.CurrentVersion}）新，请先升级应用";
            return false;
        }

        parsed.Items ??= new();
        root = parsed;
        return true;
    }

    /// <summary>
    /// 定类型：先认 <c>type</c> 字段，认不出就**按带回来的段落反推**。
    /// 反推存在的意义：缺了 type 的老文件里，一张银行卡不能因为没写类型就被塞成登录条目。
    /// </summary>
    private static CipherType ResolveType(TamaVaultItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Type) &&
            Enum.TryParse<CipherType>(item.Type, ignoreCase: true, out var parsed) &&
            Enum.IsDefined(parsed))
        {
            return parsed;
        }

        if (item.Card != null) return CipherType.Card;
        if (item.Identity != null) return CipherType.Identity;
        if (item.Login != null || item.Username != null || item.Password != null || item.Totp != null)
            return CipherType.Login;
        return CipherType.SecureNote;
    }

    /// <summary>登录载荷：优先 v2 的嵌套段，回退 v1 的扁平字段。两者都没有则返回 null。</summary>
    private static TamaVaultLogin? ResolveLogin(TamaVaultItem item)
    {
        if (item.Login != null) return item.Login;

        var hasFlat = item.Username != null || item.Password != null ||
                      item.Totp != null || item.Uris is { Count: > 0 };
        if (!hasFlat) return null;

        return new TamaVaultLogin
        {
            Username = item.Username,
            Password = item.Password,
            Totp = item.Totp,
            Uris = item.Uris,
        };
    }

    private static string DuplicateKey(CipherType type, string? name, string? username) =>
        $"{(int)type}\u0001{name?.Trim()}\u0001{username?.Trim()}";

    private static string TypeLabel(CipherType t) => t switch
    {
        CipherType.Login => "登录",
        CipherType.SecureNote => "安全笔记",
        CipherType.Card => "银行卡",
        CipherType.Identity => "身份信息",
        _ => "其它",
    };
}
