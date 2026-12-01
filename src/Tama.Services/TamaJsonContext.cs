using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tama.Core.Contracts;
using Tama.Core.Formats;
using Tama.Core.Interfaces;
using Tama.Services.Auth;
using Tama.Services.Bitwarden;

namespace Tama.Services;

/// <summary>
/// System.Text.Json Source Generation 上下文（NativeAOT 零反射序列化）。
/// 覆盖会话状态、vault-access.json、离线可信设备、同步缓存与备份格式。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = true)]
[JsonSerializable(typeof(VaultAccessFile))]
[JsonSerializable(typeof(RecoveryEnvelope))]
[JsonSerializable(typeof(OfflineDeviceLinkFile))]
[JsonSerializable(typeof(SessionStatePayload))]
[JsonSerializable(typeof(FingerprintPayload))]
[JsonSerializable(typeof(TamaVaultFile))]
[JsonSerializable(typeof(BitwardenVaultFile))]
[JsonSerializable(typeof(WatchtowerReportResponse))]
[JsonSerializable(typeof(List<BitwardenCipherResponse>))]
[JsonSerializable(typeof(List<BitwardenFolderResponse>))]
internal partial class TamaServicesJsonContext : JsonSerializerContext
{
    /// <summary>与 TamaVaultJson.WriteOptions / BitwardenVaultJson.WriteOptions 等价（保留中文不转义、零反射）。</summary>
    public static readonly TamaServicesJsonContext RelaxedExport = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });
}

/// <summary>紧凑版 Source Generation 上下文（用于数据库 SyncCache、session.json 与 WebAuthn clientDataJSON）。</summary>
[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(SessionStatePayload))]
[JsonSerializable(typeof(FingerprintPayload))]
[JsonSerializable(typeof(WebAuthnClientDataPayload))]
[JsonSerializable(typeof(List<BitwardenCipherResponse>))]
[JsonSerializable(typeof(List<BitwardenFolderResponse>))]
internal partial class TamaCompactJsonContext : JsonSerializerContext
{
}

/// <summary>Bitwarden HTTP API 专用 Source Generation 上下文（零反射，完整覆盖登录、同步、推拉条目与文件夹）。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(BitwardenPreloginRequest))]
[JsonSerializable(typeof(PreloginResult))]
[JsonSerializable(typeof(BitwardenErrorResponse))]
[JsonSerializable(typeof(BitwardenTokenResponse))]
[JsonSerializable(typeof(BitwardenRawSyncResponse))]
[JsonSerializable(typeof(BitwardenRawFolder))]
[JsonSerializable(typeof(BitwardenFolderUploadBody))]
[JsonSerializable(typeof(BitwardenCipherUploadBody))]
internal partial class BitwardenApiJsonContext : JsonSerializerContext
{
}

internal sealed class SessionStatePayload
{
    [JsonPropertyName("lastMasterPasswordVerifiedAt")]
    public DateTime? LastMasterPasswordVerifiedAt { get; set; }
}

internal sealed class FingerprintPayload
{
    [JsonPropertyName("format")]
    public string? Format { get; set; }

    [JsonPropertyName("salt")]
    public string Salt { get; set; } = "";

    [JsonPropertyName("kdfIterations")]
    public int KdfIterations { get; set; } = 100_000;
}

internal sealed class OfflineDeviceLinkFile
{
    public int Version { get; set; } = 1;
    public List<OfflineDeviceLinkRecord> Links { get; set; } = [];
}

internal sealed class OfflineDeviceLinkRecord
{
    public string Id { get; set; } = "";
    public string SourceDeviceId { get; set; } = "";
    public string SourceDeviceName { get; set; } = "";
    public string VaultTag { get; set; } = "";
    public DateTimeOffset PairedAt { get; set; }
    public string MutualCode { get; set; } = "";
    public string EncryptedPairingCode { get; set; } = "";
}

internal sealed class WebAuthnClientDataPayload
{
    [JsonPropertyName("type")]
    public string Type { get; set; } = "";

    [JsonPropertyName("challenge")]
    public string Challenge { get; set; } = "";

    [JsonPropertyName("origin")]
    public string Origin { get; set; } = "";

    [JsonPropertyName("crossOrigin")]
    public bool CrossOrigin { get; set; }
}
