using Tama.Core.Interfaces;
using Tama.Data.Database;
using Tama.Services.Bitwarden;

namespace Tama.Services.Auth;

/// <summary>
/// Bitwarden 账号密钥解析：从 Account 表读取解密后的 enc/mac 密钥与 token。
/// Cipher / Folder 等需要调用 Bitwarden API 的服务共用。
/// </summary>
public class BitwardenAccountService
{
    private readonly AuthDbContext _db;
    private readonly DatabaseKeyService _dbKeyService;
    private readonly IBitwardenApiClient _bitwarden;

    public BitwardenAccountService(AuthDbContext db, DatabaseKeyService dbKeyService, IBitwardenApiClient bitwarden)
    {
        _db = db;
        _dbKeyService = dbKeyService;
        _bitwarden = bitwarden;
    }

    public async Task<(string accountId, string accessToken, byte[] encKey, byte[] macKey)?> FindBitwardenAccount(string? requestedAccountId)
    {
        var account = requestedAccountId != null
            ? await _db.FindAccountAsync(requestedAccountId)
            : await _db.FindFirstAccountByTypeAsync("bitwarden", requireDerivedEncKey: true);

        if (account == null || string.IsNullOrEmpty(account.DerivedEncKey) || string.IsNullOrEmpty(account.DerivedMacKey))
            return null;

        _dbKeyService.UseKey(key => account.DecryptSensitiveFields(key));
        var encKey = Convert.FromBase64String(account.DerivedEncKey);
        var macKey = Convert.FromBase64String(account.DerivedMacKey);
        return (account.Id, account.AccessToken, encKey, macKey);
    }

    public async Task<string?> TryRefreshToken(string accountId)
    {
        try
        {
            var account = await _db.FindAccountAsync(accountId);
            if (account == null || string.IsNullOrEmpty(account.RefreshToken)) return null;

            _dbKeyService.UseKey(key => account.DecryptSensitiveFields(key));
            var result = await _bitwarden.RefreshTokenAsync(account.RefreshToken, account.AccessToken);
            if (result == null) return null;

            account.AccessToken = result.AccessToken;
            account.RefreshToken = result.RefreshToken;
            _dbKeyService.UseKey(key => account.EncryptSensitiveFields(key));   // 存回去之前必须重新加密
            await _db.UpsertAccountAsync(account);

            Serilog.Log.Information("Bitwarden token refreshed for account {AccountId}", accountId);
            return result.AccessToken;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Bitwarden token refresh failed for account {AccountId}", accountId);
            return null;
        }
    }
}
