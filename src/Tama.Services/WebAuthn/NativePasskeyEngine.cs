using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Tama.Core.Interfaces;
using Tama.Core.Models;
using Tama.Data.Database;
using Tama.Services.Crypto;
using Tama.Services.Passkey;

namespace Tama.Services.WebAuthn;

/// <summary>原生平台插件 MakeCredential 请求（已从 CTAP2 CBOR 解码）。</summary>
public sealed record NativeMakeCredentialRequest(
    byte[] RpIdBytes,
    string RpId,
    string RpName,
    byte[] UserId,
    string UserName,
    string UserDisplayName,
    byte[] ClientDataHash,
    IReadOnlyList<int> RequestedAlgorithms,
    IReadOnlyList<byte[]> ExcludeCredentialIds);

/// <summary>原生平台插件 MakeCredential 产出（供 Windows CTAP2 或 Android Credential Manager 编码）。</summary>
public sealed record NativeMakeCredentialResult(
    byte[] AuthenticatorData,
    byte[] CredentialId,
    PasskeySyncItem SyncItem,
    byte[]? PublicKeySpki = null,
    int PublicKeyAlgorithm = NativePasskeyEngine.CoseAlgEs256);

/// <summary>原生平台插件 GetAssertion 请求（已从 CTAP2 CBOR 解码）。</summary>
public sealed record NativeGetAssertionRequest(
    byte[] RpIdBytes,
    string RpId,
    byte[] ClientDataHash,
    IReadOnlyList<byte[]> AllowCredentialIds);

/// <summary>原生平台插件 GetAssertion 产出（供 WebAuthNEncodeGetAssertionResponse 编码）。</summary>
public sealed record NativeGetAssertionResult(
    byte[] CredentialId,
    byte[] AuthenticatorData,
    byte[] Signature,
    byte[] UserId,
    string UserName,
    string UserDisplayName);

/// <summary>原生 WebAuthn 插件操作失败类型（映射到对应 Windows NTE_* HRESULT）。</summary>
public enum NativePasskeyErrorCode
{
    InvalidParameter,
    UnsupportedAlgorithm,
    CredentialExists,
    CredentialNotFound,
}

public sealed class NativePasskeyEngineException(NativePasskeyErrorCode code, string message) : Exception(message)
{
    public NativePasskeyErrorCode Code { get; } = code;
}

/// <summary>
/// Windows 原生通行密钥插件（IPluginAuthenticator）的纯 .NET 协议与密码学内核。
///
/// 职责边界：
///   · 不碰任何 Win32 / COM API，完全可在单元测试中直接验证；
///   · 复用 Tama 的 <see cref="PasskeyService"/> 与 <see cref="TamaDbContext"/>，私钥仍由主密码派生密钥 AES-GCM 加密落库；
///   · 严格遵守 CTAP2 规范（Canonical CBOR 键序、BE/BS 同步标记、ECDSA DER / RSA PKCS#1 签名）。
/// </summary>
public sealed class NativePasskeyEngine
{
    /// <summary>Tama 软件通行密钥提供程序的固定 AAGUID（16 字节，大端序）。</summary>
    public static readonly byte[] TamaAaguid =
    [
        0x4D, 0x8F, 0x2C, 0x1A,
        0x9B, 0x6E, 0x4F, 0x73,
        0xA5, 0xC2, 0x1E, 0x8B,
        0x4D, 0x7A, 0x9F, 0x03,
    ];

    public const int CoseAlgEs256 = -7;
    public const int CoseAlgRs256 = -257;

    private static readonly ILogger Log = Serilog.Log.ForContext<NativePasskeyEngine>();

    private readonly TamaDbContext _dbVault;
    private readonly PasskeyService _passkey;
    private readonly IVaultDataChangeNotifier? _dataChanges;

    public NativePasskeyEngine(
        TamaDbContext dbVault,
        PasskeyService passkey,
        IVaultDataChangeNotifier? dataChanges = null)
    {
        _dbVault = dbVault;
        _passkey = passkey;
        _dataChanges = dataChanges;
    }

    /// <summary>
    /// 构造 CTAP2 authenticatorGetInfo CBOR（注册给 Windows 时使用）。
    /// 声明支持 FIDO_2_0 / FIDO_2_1、可发现凭据（rk）、UP/UV、internal 传输以及 ES256 (-7) 与 RS256 (-257)。
    /// Map 键严格按 CTAP2 canonical 升序（1, 3, 4, 9, 10）。
    /// </summary>
    public static byte[] BuildAuthenticatorGetInfoCbor()
    {
        var cbor = new CborWriter();
        cbor.WriteMapStart(5);

        // 1: versions
        cbor.WriteInt(1);
        cbor.WriteArrayStart(2);
        cbor.WriteText("FIDO_2_0");
        cbor.WriteText("FIDO_2_1");

        // 3: aaguid (16 bytes)
        cbor.WriteInt(3);
        cbor.WriteBytes(TamaAaguid);

        // 4: options { "rk": true, "up": true, "uv": true } (lexicographical key order: rk < up < uv)
        cbor.WriteInt(4);
        cbor.WriteMapStart(3);
        cbor.WriteText("rk"); cbor.WriteBool(true);
        cbor.WriteText("up"); cbor.WriteBool(true);
        cbor.WriteText("uv"); cbor.WriteBool(true);

        // 9: transports
        cbor.WriteInt(9);
        cbor.WriteArrayStart(1);
        cbor.WriteText("internal");

        // 10: algorithms (ES256 preferred, RS256 supported)
        cbor.WriteInt(10);
        cbor.WriteArrayStart(2);
        cbor.WriteMapStart(2);
        cbor.WriteText("alg"); cbor.WriteInt(CoseAlgEs256);
        cbor.WriteText("type"); cbor.WriteText("public-key");
        cbor.WriteMapStart(2);
        cbor.WriteText("alg"); cbor.WriteInt(CoseAlgRs256);
        cbor.WriteText("type"); cbor.WriteText("public-key");

        return cbor.ToArray();
    }

    /// <summary>
    /// CTAP2 Canonical CBOR COSE_Key（EC2 P-256 / ES256）：
    /// CTAP2 规定按编码字节序排序：正整数 major type 0（1, 3）在前，负整数 major type 1（-1, -2, -3）在后。
    /// </summary>
    public static byte[] EncodeCtap2CoseP256Key(byte[] x, byte[] y)
    {
        var cbor = new CborWriter();
        cbor.WriteMapStart(5);
        cbor.WriteInt(1); cbor.WriteInt(2);      // kty: EC2
        cbor.WriteInt(3); cbor.WriteInt(-7);     // alg: ES256
        cbor.WriteInt(-1); cbor.WriteInt(1);     // crv: P-256
        cbor.WriteInt(-2); cbor.WriteBytes(x);   // x
        cbor.WriteInt(-3); cbor.WriteBytes(y);   // y
        return cbor.ToArray();
    }

    /// <summary>
    /// CTAP2 Canonical CBOR COSE_Key（RSA / RS256）：键序 1, 3, -1, -2。
    /// </summary>
    public static byte[] EncodeCtap2CoseRsaKey(byte[] n, byte[] e)
    {
        var cbor = new CborWriter();
        cbor.WriteMapStart(4);
        cbor.WriteInt(1); cbor.WriteInt(3);       // kty: RSA
        cbor.WriteInt(3); cbor.WriteInt(-257);    // alg: RS256
        cbor.WriteInt(-1); cbor.WriteBytes(n);    // n
        cbor.WriteInt(-2); cbor.WriteBytes(e);    // e
        return cbor.ToArray();
    }

    /// <summary>列出本机全部可用通行密钥并转为系统元数据同步项。</summary>
    public async Task<List<PasskeySyncItem>> ListSyncItemsAsync()
    {
        var records = await _dbVault.PasskeyCredentials.AsNoTracking()
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync();

        var items = new List<PasskeySyncItem>(records.Count);
        foreach (var r in records)
        {
            var item = TryBuildSyncItem(r);
            if (item is not null) items.Add(item);
        }
        return items;
    }

    public static PasskeySyncItem? TryBuildSyncItem(PasskeyCredentialRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.CredentialId) || string.IsNullOrWhiteSpace(record.RpId))
            return null;

        byte[] credId;
        try
        {
            credId = PasskeyService.DecodeBase64Url(record.CredentialId);
        }
        catch
        {
            return null;
        }
        if (credId.Length == 0) return null;

        var userName = string.IsNullOrWhiteSpace(record.UserName) ? record.RpId : record.UserName;
        byte[] userId;
        if (!string.IsNullOrWhiteSpace(record.UserHandle))
        {
            try { userId = PasskeyService.DecodeBase64Url(record.UserHandle); }
            catch { userId = Encoding.UTF8.GetBytes(userName); }
        }
        else
        {
            userId = Encoding.UTF8.GetBytes(userName);
        }
        if (userId.Length == 0) userId = Encoding.UTF8.GetBytes(userName);

        var rpName = string.IsNullOrWhiteSpace(record.RpName) ? record.RpId : record.RpName;
        return new PasskeySyncItem(credId, record.RpId, rpName, userId, userName, userName);
    }

    /// <summary>
    /// 处理原生 MakeCredential：检查 excludeList → 选择算法 → 生成密钥并落库 → 组装 authenticatorData。
    /// </summary>
    public async Task<NativeMakeCredentialResult> MakeCredentialAsync(NativeMakeCredentialRequest req)
    {
        if (req.RpIdBytes.Length == 0 || string.IsNullOrWhiteSpace(req.RpId))
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "rpId required");

        // 1. excludeCredentials 校验：若同一 RP 下已有被排除的凭据，按 CTAP2 规范返回 CredentialExists (NTE_EXISTS)
        if (req.ExcludeCredentialIds.Count > 0)
        {
            var excludeSet = req.ExcludeCredentialIds
                .Where(id => id.Length > 0)
                .Select(PasskeyService.Base64Url)
                .ToHashSet(StringComparer.Ordinal);
            if (excludeSet.Count > 0)
            {
                var exists = await _dbVault.PasskeyCredentials.AsNoTracking()
                    .AnyAsync(p => p.RpId == req.RpId && excludeSet.Contains(p.CredentialId));
                if (exists)
                {
                    throw new NativePasskeyEngineException(
                        NativePasskeyErrorCode.CredentialExists,
                        $"Excluded credential already exists for {req.RpId}");
                }
            }
        }

        // 2. 算法协商：优先按 RP 顺序选首个支持的算法（ES256 / RS256）；未传列表时默认 ES256
        var keyType = SelectKeyType(req.RequestedAlgorithms);
        var userName = string.IsNullOrWhiteSpace(req.UserName)
            ? (string.IsNullOrWhiteSpace(req.UserDisplayName) ? "user" : req.UserDisplayName)
            : req.UserName;
        var userHandle = req.UserId.Length > 0
            ? PasskeyService.Base64Url(req.UserId)
            : PasskeyService.Base64Url(Encoding.UTF8.GetBytes(userName));

        var record = await _passkey.CreateNativeCredentialAsync(
            req.RpId,
            string.IsNullOrWhiteSpace(req.RpName) ? req.RpId : req.RpName,
            userName,
            userHandle,
            keyType);

        var spki = Convert.FromBase64String(record.PublicKey);
        byte[] coseKey;
        if (PasskeyService.IsRsaKey(record))
        {
            using var rsa = RSA.Create();
            rsa.ImportSubjectPublicKeyInfo(spki, out _);
            var p = rsa.ExportParameters(false);
            coseKey = EncodeCtap2CoseRsaKey(p.Modulus!, p.Exponent!);
        }
        else
        {
            var (x, y) = KeyEncoding.ExtractP256Raw(spki);
            coseKey = EncodeCtap2CoseP256Key(x, y);
        }

        // authenticatorData: rpIdHash(32) || flags(1) || signCount(4) || AAGUID(16) || credIdLen(2) || credId || COSE pubkey
        // flags = 0x5D: UP(0x01) | UV(0x04) | BE(0x08) | BS(0x10) | AT(0x40)
        var rpIdHash = SHA256.HashData(req.RpIdBytes);
        var credId = PasskeyService.DecodeBase64Url(record.CredentialId);
        var authData = new byte[37 + 16 + 2 + credId.Length + coseKey.Length];
        rpIdHash.CopyTo(authData, 0);
        authData[32] = 0x5D;
        // signCount = 0（同步/可备份型软件通行密钥）
        TamaAaguid.CopyTo(authData, 37);
        authData[53] = (byte)(credId.Length >> 8);
        authData[54] = (byte)credId.Length;
        credId.CopyTo(authData, 55);
        coseKey.CopyTo(authData, 55 + credId.Length);

        Log.Information("Native passkey MakeCredential: rpId={RpId} user={User} keyType={KeyType} credId={CredId}",
            req.RpId, userName, keyType, record.CredentialId);

        var syncItem = new PasskeySyncItem(
            credId,
            req.RpId,
            string.IsNullOrWhiteSpace(req.RpName) ? req.RpId : req.RpName,
            req.UserId.Length > 0 ? req.UserId : Encoding.UTF8.GetBytes(userName),
            userName,
            string.IsNullOrWhiteSpace(req.UserDisplayName) ? userName : req.UserDisplayName);

        var publicKeyAlgorithm = PasskeyService.IsRsaKey(record) ? CoseAlgRs256 : CoseAlgEs256;
        return new NativeMakeCredentialResult(authData, credId, syncItem, spki, publicKeyAlgorithm);
    }

    /// <summary>
    /// 编码 WebAuthn `fmt: "none"` 的 CBOR attestationObject。
    /// 必须严格遵守 CTAP2 / RFC 7049 Canonical CBOR 键序（短键在前，同长按字典序）：
    /// `"fmt"`(3) &lt; `"attStmt"`(7) &lt; `"authData"`(8)。
    /// Chromium 的 <c>cbor::Reader::Read</c> 强制校验该顺序，乱序会导致 Edge/Chrome 直接报 UnknownError。
    /// </summary>
    public static byte[] BuildNoneAttestationObject(byte[] authenticatorData)
    {
        var cbor = new CborWriter();
        cbor.WriteMapStart(3);
        cbor.WriteText("fmt"); cbor.WriteText("none");
        cbor.WriteText("attStmt"); cbor.WriteMapStart(0);
        cbor.WriteText("authData"); cbor.WriteBytes(authenticatorData);
        return cbor.ToArray();
    }

    /// <summary>列出指定 rpId 下匹配 allowCredentials（若提供）的全部可用通行密钥（供 Android 系统选择器展示多账号）。</summary>
    public async Task<List<PasskeyCredentialRecord>> ListAssertionCandidatesAsync(
        string rpId,
        IReadOnlyList<byte[]>? allowCredentialIds = null)
    {
        if (string.IsNullOrWhiteSpace(rpId))
            return [];

        List<PasskeyCredentialRecord> allForRp;
        if (allowCredentialIds is { Count: > 0 })
        {
            var allowSet = allowCredentialIds
                .Where(id => id.Length > 0)
                .Select(PasskeyService.Base64Url)
                .ToHashSet(StringComparer.Ordinal);
            if (allowSet.Count > 0)
            {
                allForRp = await _dbVault.PasskeyCredentials.AsNoTracking()
                    .OrderByDescending(p => p.CreatedAt)
                    .ToListAsync();
                return allForRp
                    .Where(p => string.Equals(p.RpId, rpId, StringComparison.OrdinalIgnoreCase)
                                && allowSet.Contains(p.CredentialId))
                    .ToList();
            }
        }

        allForRp = await _dbVault.PasskeyCredentials.AsNoTracking()
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync();
        return allForRp
            .Where(p => string.Equals(p.RpId, rpId, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    /// <summary>在执行系统验证前先查出匹配的凭据（用于把用户名展示给系统验证窗，无匹配时立刻返回未找到）。</summary>
    public Task<PasskeyCredentialRecord?> FindAssertionCandidateAsync(NativeGetAssertionRequest req)
        => FindAssertionCandidateAsync(req, selectedCredentialId: null);

    public async Task<PasskeyCredentialRecord?> FindAssertionCandidateAsync(
        NativeGetAssertionRequest req,
        string? selectedCredentialId)
    {
        if (string.IsNullOrWhiteSpace(req.RpId))
            return null;

        List<string>? allowSet = null;
        if (req.AllowCredentialIds.Count > 0)
        {
            allowSet = req.AllowCredentialIds
                .Where(id => id.Length > 0)
                .Select(PasskeyService.Base64Url)
                .ToList();
        }

        if (!string.IsNullOrWhiteSpace(selectedCredentialId))
        {
            if (allowSet is { Count: > 0 } && !allowSet.Contains(selectedCredentialId, StringComparer.Ordinal))
                return null;

            return await _dbVault.PasskeyCredentials
                .FirstOrDefaultAsync(p => p.RpId == req.RpId && p.CredentialId == selectedCredentialId);
        }

        if (allowSet is { Count: > 0 })
        {
            return await _dbVault.PasskeyCredentials
                .Where(p => p.RpId == req.RpId && allowSet.Contains(p.CredentialId))
                .OrderByDescending(p => p.CreatedAt)
                .FirstOrDefaultAsync();
        }

        return await _dbVault.PasskeyCredentials
            .Where(p => p.RpId == req.RpId)
            .OrderByDescending(p => p.CreatedAt)
            .FirstOrDefaultAsync();
    }

    /// <summary>
    /// 处理原生 GetAssertion：定位凭据 → 更新计数器 → 签名 authenticatorData || clientDataHash。
    /// </summary>
    public Task<NativeGetAssertionResult> GetAssertionAsync(NativeGetAssertionRequest req)
        => GetAssertionAsync(req, selectedCredentialId: null);

    public async Task<NativeGetAssertionResult> GetAssertionAsync(
        NativeGetAssertionRequest req,
        string? selectedCredentialId)
    {
        if (req.RpIdBytes.Length == 0 || string.IsNullOrWhiteSpace(req.RpId) || req.ClientDataHash.Length == 0)
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "rpId and clientDataHash required");

        var record = await FindAssertionCandidateAsync(req, selectedCredentialId);
        if (record is null)
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.CredentialNotFound, $"No passkey found for {req.RpId}");

        // 同步/可备份凭据若 counter 为 0 则保持 0（RFC 8809），否则单调递增
        if (record.Counter > 0)
        {
            record.Counter++;
            await _dbVault.SaveChangesAsync();
            _dataChanges?.NotifyChanged(VaultDataKind.Passkeys);
        }

        var rpIdHash = SHA256.HashData(req.RpIdBytes);
        var authData = new byte[37];
        rpIdHash.CopyTo(authData, 0);
        authData[32] = 0x1D; // UP(0x01) | UV(0x04) | BE(0x08) | BS(0x10)
        authData[33] = (byte)(record.Counter >> 24);
        authData[34] = (byte)(record.Counter >> 16);
        authData[35] = (byte)(record.Counter >> 8);
        authData[36] = (byte)record.Counter;

        var signedData = new byte[authData.Length + req.ClientDataHash.Length];
        authData.CopyTo(signedData, 0);
        req.ClientDataHash.CopyTo(signedData, authData.Length);

        byte[] signature;
        if (PasskeyService.IsRsaKey(record))
        {
            using var rsa = _passkey.LoadRsaPrivateKey(record);
            signature = rsa.SignData(signedData, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        else
        {
            using var ecdsa = _passkey.LoadPrivateKey(record);
            signature = ecdsa.SignData(signedData, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }

        var credId = PasskeyService.DecodeBase64Url(record.CredentialId);
        var userName = string.IsNullOrWhiteSpace(record.UserName) ? record.RpId : record.UserName;
        var userId = !string.IsNullOrWhiteSpace(record.UserHandle)
            ? PasskeyService.DecodeBase64Url(record.UserHandle)
            : Encoding.UTF8.GetBytes(userName);

        Log.Information("Native passkey GetAssertion: rpId={RpId} user={User} credId={CredId} counter={Counter} sigLen={SigLen}",
            req.RpId, userName, record.CredentialId, record.Counter, signature.Length);

        return new NativeGetAssertionResult(credId, authData, signature, userId, userName, userName);
    }

    private static string SelectKeyType(IReadOnlyList<int> requestedAlgorithms)
    {
        if (requestedAlgorithms.Count == 0) return "ec";

        foreach (var alg in requestedAlgorithms)
        {
            if (alg == CoseAlgEs256) return "ec";
            if (alg == CoseAlgRs256) return "rsa";
        }

        throw new NativePasskeyEngineException(
            NativePasskeyErrorCode.UnsupportedAlgorithm,
            $"No supported COSE algorithm requested ({string.Join(", ", requestedAlgorithms)})");
    }
}

/// <summary>非 Windows 平台或测试宿主的默认空实现。</summary>
public sealed class NullNativePasskeyProviderService : INativePasskeyProviderService
{
    public bool IsPlatformSupported => false;

    public NativePasskeyStatus GetStatus() =>
        new(NativePasskeyState.Unsupported, "仅 Windows 11 24H2+ 支持系统原生通行密钥提供程序");

    public Task<NativePasskeyActionResult> RegisterAsync(IReadOnlyList<PasskeySyncItem> credentials) =>
        Task.FromResult(new NativePasskeyActionResult(false, "当前平台不支持系统原生通行密钥提供程序"));

    public Task<NativePasskeyActionResult> UpdateRegistrationAsync() =>
        Task.FromResult(new NativePasskeyActionResult(false, "当前平台不支持系统原生通行密钥提供程序"));

    public Task<NativePasskeyActionResult> UnregisterAsync() =>
        Task.FromResult(new NativePasskeyActionResult(false, "当前平台不支持系统原生通行密钥提供程序"));

    public Task<NativePasskeyActionResult> SyncCredentialsAsync(IReadOnlyList<PasskeySyncItem> credentials) =>
        Task.FromResult(new NativePasskeyActionResult(false, "当前平台不支持系统原生通行密钥提供程序"));

    public void OpenSystemSettings() { }
}
