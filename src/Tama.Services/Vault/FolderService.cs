using System.Security.Cryptography;
using System.Text.Json;
using Tama.Core.Contracts;
using Tama.Core.Interfaces;
using Tama.Core.Models;
using Tama.Data.Database;
using Tama.Services.Auth;
using Tama.Services.Bitwarden;

using Tama.Core.Exceptions;
using Serilog;

namespace Tama.Services.Vault;

/// <summary>
/// 文件夹：离线优先——本地 Folders 表始终可用（无 Bitwarden 账号时纯本地 CRUD），
/// 有账号时创建/更新/删除加密推送到 Bitwarden，成功才写 SyncCache；
/// 列表 = 本地表 ∪ 同步缓存（按 Id 去重）。
/// 实现 <see cref="IFolderApi"/>。
/// </summary>
public class FolderService : IFolderApi
{
    private readonly AuthDbContext _db;
    private readonly TamaDbContext _dbVault;
    private readonly BitwardenAccountService _accounts;
    private readonly IBitwardenApiClient _bitwarden;
    private static readonly ILogger Log = Serilog.Log.ForContext<FolderService>();

    public FolderService(AuthDbContext db, TamaDbContext dbVault, BitwardenAccountService accounts, IBitwardenApiClient bitwarden)
    {
        _db = db;
        _dbVault = dbVault;
        _accounts = accounts;
        _bitwarden = bitwarden;
    }

    public async Task<List<FolderDto>> List(string? accountId = null)
    {
        // 本地表始终参与（离线也能建文件夹）；有账号时并入 SyncCache 里的远端文件夹
        var result = new List<FolderDto>();
        var seen = new HashSet<Guid>();

        var localFolders = await _dbVault.GetAllFoldersAsync();
        var deleting = localFolders.Where(f => f.IsPendingDelete).Select(f => f.Id).ToHashSet();

        foreach (var f in localFolders)
        {
            if (deleting.Contains(f.Id)) continue;
            if (seen.Add(f.Id)) result.Add(new FolderDto(f.Id.ToString(), f.Name, f.SyncStatus));
        }

        var account = !string.IsNullOrEmpty(accountId)
            ? await _db.FindAccountAsync(accountId)
            : await _db.FindFirstAccountByTypeAsync("bitwarden");
        if (account != null)
        {
            var cache = await _db.FindSyncCacheByAccountIdAsync(account.Id);
            if (cache != null)
            {
                var folders = JsonSerializer.Deserialize(cache.FoldersJson, TamaCompactJsonContext.Default.ListBitwardenFolderResponse) ?? new();
                foreach (var f in folders)
                {
                    // 缓存里还留着待删的文件夹（要等推成功才清），这里必须挡住，否则它会从缓存"复活"
                    if (Guid.TryParse(f.Id, out var gid))
                    {
                        if (deleting.Contains(gid)) continue;
                        if (!seen.Add(gid)) continue;
                    }
                    result.Add(new FolderDto(f.Id, f.Name, "synced"));   // 缓存里那份来自服务器快照
                }
            }
        }

        return result;
    }

    public async Task<FolderCreateResponse> Create(string name)
    {
        if (string.IsNullOrEmpty(name)) throw new TamaException("Name required");

        var keys = await _accounts.FindBitwardenAccount(null);
        if (keys != null)
        {
            var (accountId, accessToken, encKey, macKey) = keys.Value;
            try
            {
                var result = await _bitwarden.CreateFolderAsync(accessToken, name, encKey, macKey);
                if (result != null)
                {
                    if (Guid.TryParse(result.Id, out var newFolderGuid) && !await _dbVault.FolderExistsAsync(newFolderGuid))
                    {
                        await _dbVault.UpsertFolderAsync(new Folder
                        {
                            Id = newFolderGuid,
                            Name = name,
                            SyncStatus = "synced",
                        });
                    }

                    var cache = await _db.FindSyncCacheByAccountIdAsync(accountId);
                    if (cache != null)
                    {
                        var folders = JsonSerializer.Deserialize(cache.FoldersJson, TamaCompactJsonContext.Default.ListBitwardenFolderResponse) ?? new();
                        folders.RemoveAll(f => f.Id == result.Id);
                        folders.Add(new BitwardenFolderResponse { Id = result.Id, Name = name });
                        cache.FoldersJson = JsonSerializer.Serialize(folders, TamaCompactJsonContext.Default.ListBitwardenFolderResponse);
                        await _db.UpsertSyncCacheAsync(cache);
                    }

                    return new FolderCreateResponse(result.Id, name);
                }
            }
            catch (Exception ex)
            {
                // 断网是最常见的"离线"，而它在这里是**抛异常**（不是返回 null）。
                // 不接住的话：界面报错、本地什么都不落 —— 与条目的行为（catch 住留 pending）不一致，
                // 也违背了"离线也能用"。
                Log.Warning(ex, "Folder create push failed, keeping it local and queued");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encKey);
                CryptographicOperations.ZeroMemory(macKey);
            }
        }

        // 离线/无账号/推送失败：纯本地文件夹（pending/create，等后台队列 PendingSyncProcessor 推）。
        // 这种行**必须**被队列消费掉：以前队列只查 Ciphers，于是"离线建的文件夹"永远只存在本机，
        // 界面上一切正常、云端却永远看不到它（连后来才登录 Bitwarden 也补不上去）。
        var localId = Guid.NewGuid();
        await _dbVault.UpsertFolderAsync(new Folder
        {
            Id = localId,
            Name = name,
            SyncStatus = "pending",
            PendingOp = "create",
        });
        return new FolderCreateResponse(localId.ToString(), name);
    }

    public async Task Rename(string id, string name)
    {
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name)) throw new TamaException("Id and name required");
        if (!Guid.TryParse(id, out var folderGuid)) throw new TamaException("Invalid folder id");

        var keys = await _accounts.FindBitwardenAccount(null);
        if (keys != null)
        {
            var (accountId, accessToken, encKey, macKey) = keys.Value;
            try
            {
                var result = await _bitwarden.UpdateFolderAsync(accessToken, id, name, encKey, macKey);
                if (result)
                {
                    // 本地一致性：更新本地表 + SyncCache JSON
                    var local = await _dbVault.FindFolderAsync(folderGuid);
                    if (local != null && local.SyncStatus != "pending")
                    {
                        local.Name = name;
                        local.SyncStatus = "synced";
                        await _dbVault.UpsertFolderAsync(local);
                    }

                    var cache = await _db.FindSyncCacheByAccountIdAsync(accountId);
                    if (cache != null)
                    {
                        var folders = JsonSerializer.Deserialize(cache.FoldersJson, TamaCompactJsonContext.Default.ListBitwardenFolderResponse) ?? new();
                        var existing = folders.FirstOrDefault(f => f.Id == id);
                        if (existing != null) existing.Name = name;
                        else folders.Add(new BitwardenFolderResponse { Id = id, Name = name });
                        cache.FoldersJson = JsonSerializer.Serialize(folders, TamaCompactJsonContext.Default.ListBitwardenFolderResponse);
                        await _db.UpsertSyncCacheAsync(cache);
                    }

                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Folder rename push failed, queuing it");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encKey);
                CryptographicOperations.ZeroMemory(macKey);
            }
        }

        // 离线/无账号/推送失败：改本地行 + 落下操作字段，交给后台队列（PendingSyncProcessor）
        var pending = await _dbVault.FindFolderAsync(folderGuid) ?? throw new TamaException("Folder not found");
        pending.Name = name;
        if (pending.PendingOp != "create") pending.PendingOp = "update";
        if (pending.SyncStatus != "pending") pending.SyncStatus = "pending";
        pending.RetryCount = 0;
        pending.LastAttempt = null;
        await _dbVault.UpsertFolderAsync(pending);
    }

    public async Task Delete(string id)
    {
        if (string.IsNullOrEmpty(id)) throw new TamaException("Id required");
        if (!Guid.TryParse(id, out var folderGuid)) throw new TamaException("Invalid folder id");

        var folder = await _dbVault.FindFolderAsync(folderGuid)
            ?? throw new TamaException("Folder not found");

        if (folder.SyncStatus != "synced" && folder.PendingOp == "create")
        {
            await RemoveLocallyAsync(null, folderGuid);
            return;
        }

        var keys = await _accounts.FindBitwardenAccount(null);
        if (keys != null)
        {
            var (accountId, accessToken, encKey, macKey) = keys.Value;
            try
            {
                if (await _bitwarden.DeleteFolderAsync(accessToken, id))
                {
                    await RemoveLocallyAsync(accountId, folderGuid);
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Folder delete push failed for {Id}, queuing it", folder.Id);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(encKey);
                CryptographicOperations.ZeroMemory(macKey);
            }

            folder.SyncStatus = "pending";
            folder.PendingOp = "delete";
            folder.RetryCount = 0;
            folder.LastAttempt = null;
            await _dbVault.UpsertFolderAsync(folder);
            return;
        }

        await RemoveLocallyAsync(null, folderGuid);
    }

    internal async Task RemoveLocallyAsync(string? accountId, Guid id)
    {
        await _dbVault.DeleteFolderAsync(id);
        await _dbVault.ClearFolderOnCiphersAsync(id);

        if (accountId == null) return;
        var cache = await _db.FindSyncCacheByAccountIdAsync(accountId);
        if (cache != null)
        {
            var folders = JsonSerializer.Deserialize(cache.FoldersJson, TamaCompactJsonContext.Default.ListBitwardenFolderResponse) ?? new();
            var updated = folders.Where(f => f.Id != id.ToString()).ToList();
            cache.FoldersJson = JsonSerializer.Serialize(updated, TamaCompactJsonContext.Default.ListBitwardenFolderResponse);
            await _db.UpsertSyncCacheAsync(cache);
        }
    }
}
