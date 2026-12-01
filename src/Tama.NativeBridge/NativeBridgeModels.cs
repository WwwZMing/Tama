using System.Buffers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Tama.Core.Contracts;
using Tama.Core.Interfaces;

namespace Tama.NativeBridge;

// ───────────────────────── 桥接专用请求/响应 DTO ─────────────────────────

public sealed record NativeVersionResponse(string Version, string Runtime, string Sqlite);

public sealed record NativeBoolResponse(bool Value);

public sealed record NativeCountResponse(int Count);

public sealed record NativeStringResponse(string Value);

public sealed record NativePendingSyncResponse(
    int Ciphers,
    int Folders,
    int Total,
    bool Busy,
    bool Unlocked);

public sealed record NativeUnlockBiometricRequest
{
    public bool AlreadyVerified { get; init; }
}

public sealed record NativeIdRequest
{
    public string Id { get; init; } = "";
}

public sealed record NativeAccountIdRequest
{
    public string AccountId { get; init; } = "";
}

public sealed record NativeSetFavoriteRequest
{
    public string Id { get; init; } = "";
    public bool Favorite { get; init; }
}

public sealed record NativeDeleteCipherRequest
{
    public string Id { get; init; } = "";
    public bool SoftDelete { get; init; }
}

public sealed record NativeFolderCreateRequest
{
    public string Name { get; init; } = "";
}

public sealed record NativeFolderRenameRequest
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
}

public sealed record NativeAutofillSearchRequest
{
    public string Query { get; init; } = "";
    public int Limit { get; init; } = 3;
}

public sealed record NativeAutofillCredentialDto(
    string Id,
    string Name,
    string Username,
    string Password,
    List<string> Uris,
    string? Notes,
    bool Favorite,
    string? FolderId);

public sealed record NativeAutofillSaveRequest
{
    public string Username { get; init; } = "";
    public string Password { get; init; } = "";
    public string SearchKey { get; init; } = "";
}

public sealed record NativePasskeyDeleteRequest
{
    public string CredentialId { get; init; } = "";
}

public sealed record NativeOptionalCredentialIdRequest
{
    public string? CredentialId { get; init; }
}

public sealed record NativePasskeyParseCreateRequest
{
    public string RequestJson { get; init; } = "";
    public bool RequireChallenge { get; init; } = true;
    public string? FallbackRpId { get; init; }
}

public sealed record NativePasskeyParseCreateResponse(
    string RpId,
    string RpName,
    string UserName,
    string UserDisplayName);

public sealed record NativePasskeyParseGetRequest
{
    public string RequestJson { get; init; } = "";
    public bool RequireChallenge { get; init; } = true;
    public string? FallbackRpId { get; init; }
}

public sealed record NativePasskeyParseGetResponse(string RpId);

public sealed record NativePasskeyBeginGetRequest
{
    public string RequestJson { get; init; } = "";
    public string? FallbackRpId { get; init; }
}

public sealed record NativePasskeyCandidateDto(
    string CredentialId,
    string RpId,
    string RpName,
    string UserName);

public sealed record NativePasskeyBeginGetResponse(
    string RpId,
    List<NativePasskeyCandidateDto> Candidates);

public sealed record NativePasskeyCreateJsonRequest
{
    public string RequestJson { get; init; } = "";
    public string Origin { get; init; } = "";
    public string? AndroidPackageName { get; init; }
    public string? ClientDataHashBase64 { get; init; }
}

public sealed record NativePasskeyGetJsonRequest
{
    public string RequestJson { get; init; } = "";
    public string Origin { get; init; } = "";
    public string? AndroidPackageName { get; init; }
    public string? ClientDataHashBase64 { get; init; }
    public string? SelectedCredentialId { get; init; }
}

public sealed record NativePasskeyJsonResponse(string ResponseJson);

public sealed record NativeFormatAndroidOriginRequest
{
    public string SigningCertBase64 { get; init; } = "";
}

public sealed record NativePasswordStrengthRequest
{
    public string Password { get; init; } = "";
}

public sealed record NativeTotpRequest
{
    public string Secret { get; init; } = "";
    public long? Timestamp { get; init; }
}

public sealed record NativeWatchtowerRequest
{
    public string? AccountId { get; init; }
    public bool ForceRefresh { get; init; }
}

public sealed record NativeBase64FileRequest
{
    public string FileBase64 { get; init; } = "";
}

public sealed record NativeImportTamaRequest
{
    public string FileBase64 { get; init; } = "";
    public bool ImportCiphers { get; init; } = true;
    public bool ImportPasskeys { get; init; } = true;
    public bool RestoreFolders { get; init; } = true;
    public bool SkipDuplicates { get; init; } = true;
}

public sealed record NativeKdbxRequest
{
    public string FileBase64 { get; init; } = "";
    public string? Password { get; init; }
    public string? Group { get; init; }
}

public sealed record NativeClockSyncRequest
{
    public bool Force { get; init; }
}

public sealed record NativeClockSnapshotDto(
    string NetworkUtc,
    string LocalUtc,
    double SkewSeconds,
    string CheckedAt,
    int Sources,
    bool IsDrifted);

public sealed record NativeQrPayloadRequest
{
    public string QrPayload { get; init; } = "";
}

public sealed record NativeRemovePairedDeviceRequest
{
    public string Id { get; init; } = "";
    public int Side { get; init; }
}

// ───────────────────────── Source-Generated JSON Context ─────────────────────────

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(NativeVersionResponse))]
[JsonSerializable(typeof(NativeBoolResponse))]
[JsonSerializable(typeof(NativeCountResponse))]
[JsonSerializable(typeof(NativeStringResponse))]
[JsonSerializable(typeof(NativePendingSyncResponse))]
[JsonSerializable(typeof(AuthStatusResponse))]
[JsonSerializable(typeof(SetupRequest))]
[JsonSerializable(typeof(UnlockRequest))]
[JsonSerializable(typeof(LoginRequest))]
[JsonSerializable(typeof(BitwardenLoginResponse))]
[JsonSerializable(typeof(List<AccountSummaryDto>))]
[JsonSerializable(typeof(VaultSyncResult))]
[JsonSerializable(typeof(NativeAccountIdRequest))]
[JsonSerializable(typeof(NativeUnlockBiometricRequest))]
[JsonSerializable(typeof(VaultAccessStatus))]
[JsonSerializable(typeof(ConfigurePasskeyRequest))]
[JsonSerializable(typeof(SetRecoveryPassphraseRequest))]
[JsonSerializable(typeof(RecoverWithPassphraseRequest))]
[JsonSerializable(typeof(RecoveryKitDto))]
[JsonSerializable(typeof(CommitRecoveryKitRequest))]
[JsonSerializable(typeof(RecoverVaultRequest))]
[JsonSerializable(typeof(List<PairedTrustedDevice>))]
[JsonSerializable(typeof(NativeRemovePairedDeviceRequest))]
[JsonSerializable(typeof(CreateTrustedDevicePairingOfferRequest))]
[JsonSerializable(typeof(TrustedDevicePairingOffer))]
[JsonSerializable(typeof(CommitTrustedDevicePairingRequest))]
[JsonSerializable(typeof(ImportTrustedDevicePairingRequest))]
[JsonSerializable(typeof(TrustedDeviceImportResult))]
[JsonSerializable(typeof(TrustedDeviceLoginPrompt))]
[JsonSerializable(typeof(TrustedDeviceRecoveryCode))]
[JsonSerializable(typeof(UnlockWithTrustedDeviceCodeRequest))]
[JsonSerializable(typeof(NativeQrPayloadRequest))]
[JsonSerializable(typeof(CipherSearchRequest))]
[JsonSerializable(typeof(CipherSearchResponse))]
[JsonSerializable(typeof(CipherDto))]
[JsonSerializable(typeof(CreateCipherRequest))]
[JsonSerializable(typeof(CipherCreateResponse))]
[JsonSerializable(typeof(UpdateCipherRequest))]
[JsonSerializable(typeof(VaultExportPayload))]
[JsonSerializable(typeof(VaultImportPreview))]
[JsonSerializable(typeof(VaultImportResponse))]
[JsonSerializable(typeof(NativeBase64FileRequest))]
[JsonSerializable(typeof(NativeImportTamaRequest))]
[JsonSerializable(typeof(UnifiedImportPreview))]
[JsonSerializable(typeof(NativeKdbxRequest))]
[JsonSerializable(typeof(List<KdbxGroupDto>))]
[JsonSerializable(typeof(PasswordGenerateRequest))]
[JsonSerializable(typeof(PasswordGenerateResponse))]
[JsonSerializable(typeof(NativePasswordStrengthRequest))]
[JsonSerializable(typeof(PasswordStrengthResponse))]
[JsonSerializable(typeof(NativeTotpRequest))]
[JsonSerializable(typeof(TotpNowResponse))]
[JsonSerializable(typeof(NativeWatchtowerRequest))]
[JsonSerializable(typeof(WatchtowerReportResponse))]
[JsonSerializable(typeof(NativeClockSyncRequest))]
[JsonSerializable(typeof(NativeClockSnapshotDto))]
[JsonSerializable(typeof(NativeIdRequest))]
[JsonSerializable(typeof(NativeSetFavoriteRequest))]
[JsonSerializable(typeof(NativeDeleteCipherRequest))]
[JsonSerializable(typeof(NativeAutofillSearchRequest))]
[JsonSerializable(typeof(List<NativeAutofillCredentialDto>))]
[JsonSerializable(typeof(NativeAutofillSaveRequest))]
[JsonSerializable(typeof(List<FolderDto>))]
[JsonSerializable(typeof(NativeFolderCreateRequest))]
[JsonSerializable(typeof(FolderCreateResponse))]
[JsonSerializable(typeof(NativeFolderRenameRequest))]
[JsonSerializable(typeof(List<PasskeyEntryDto>))]
[JsonSerializable(typeof(PasskeyImportResult))]
[JsonSerializable(typeof(NativePasskeyDeleteRequest))]
[JsonSerializable(typeof(NativeOptionalCredentialIdRequest))]
[JsonSerializable(typeof(NativePasskeyParseCreateRequest))]
[JsonSerializable(typeof(NativePasskeyParseCreateResponse))]
[JsonSerializable(typeof(NativePasskeyParseGetRequest))]
[JsonSerializable(typeof(NativePasskeyParseGetResponse))]
[JsonSerializable(typeof(NativePasskeyBeginGetRequest))]
[JsonSerializable(typeof(NativePasskeyBeginGetResponse))]
[JsonSerializable(typeof(NativePasskeyCreateJsonRequest))]
[JsonSerializable(typeof(NativePasskeyGetJsonRequest))]
[JsonSerializable(typeof(NativePasskeyJsonResponse))]
[JsonSerializable(typeof(NativeFormatAndroidOriginRequest))]
internal partial class NativeBridgeJsonContext : JsonSerializerContext
{
}

/// <summary>零反射统一 JSON 响应封包器：{"ok":true,"data":...} / {"ok":false,"error":"...","code":"..."}。</summary>
internal static class NativeJsonEnvelope
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    public static string OkEmpty() => """{"ok":true}""";

    public static string Ok<T>(T value, JsonTypeInfo<T> typeInfo)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", true);
            w.WritePropertyName("data");
            if (value is null)
                w.WriteNullValue();
            else
                JsonSerializer.Serialize(w, value, typeInfo);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string Error(string message, string? code = null)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", false);
            w.WriteString("error", message ?? "Unknown error");
            if (!string.IsNullOrEmpty(code))
                w.WriteString("code", code);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static T Deserialize<T>(string? json, JsonTypeInfo<T> typeInfo) where T : class, new()
    {
        if (string.IsNullOrWhiteSpace(json)) return new T();
        return JsonSerializer.Deserialize(json, typeInfo) ?? new T();
    }
}
