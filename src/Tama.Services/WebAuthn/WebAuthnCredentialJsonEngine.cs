using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Tama.Services.Passkey;

namespace Tama.Services.WebAuthn;

/// <summary>已解析的 WebAuthn PublicKeyCredentialCreationOptionsJSON。</summary>
public sealed record ParsedCreatePasskeyOptions(
    string RpId,
    string RpName,
    byte[] UserId,
    string UserName,
    string UserDisplayName,
    string ChallengeB64Url,
    IReadOnlyList<int> RequestedAlgorithms,
    IReadOnlyList<byte[]> ExcludeCredentialIds);

/// <summary>Phase 1（OnBeginGetCredentialRequest）候选查询解析结果：Android/Chromium 在此阶段可能省略 challenge。</summary>
public sealed record ParsedBeginGetPasskeyOptions(
    string RpId,
    IReadOnlyList<byte[]> AllowCredentialIds);

/// <summary>已解析的 WebAuthn PublicKeyCredentialRequestOptionsJSON。</summary>
public sealed record ParsedGetPasskeyOptions(
    string RpId,
    string ChallengeB64Url,
    IReadOnlyList<byte[]> AllowCredentialIds);

/// <summary>
/// W3C WebAuthn Level 3 JSON ↔ <see cref="NativePasskeyEngine"/> 协议适配器（供 Android Credential Manager 使用）。
///
/// 职责：
///   · 解析 Android 传来的 `PublicKeyCredentialCreationOptions` / `PublicKeyCredentialRequestOptions` JSON；
///   · 按 WebAuthn 规范构造 `clientDataJSON`（浏览器已给 `clientDataHash` 时直接用其哈希签名；原生 App 用
///     `android:apk-key-hash:&lt;base64url(sha256(cert))&gt;` 作为 origin）；
///   · 复用 <see cref="NativePasskeyEngine"/> 完成密钥生成/签名与落库（与 Windows 原生通行密钥共用同一套 AAGUID/算法/库表）；
///   · 输出严格符合 W3C WebAuthn L3 JSON（无 `=` 填充的 base64url）的 `RegistrationResponseJSON` 与 `AuthenticationResponseJSON`。
/// </summary>
public static class WebAuthnCredentialJsonEngine
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Indented = false,
    };

    /// <summary>将 Android 签名证书字节编码为 FIDO2 / WebAuthn 原生应用 origin。</summary>
    public static string FormatAndroidApkOrigin(byte[] signingCertBytes)
    {
        if (signingCertBytes is null || signingCertBytes.Length == 0)
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "signing certificate required");

        return "android:apk-key-hash:" + PasskeyService.Base64Url(SHA256.HashData(signingCertBytes));
    }

    /// <summary>
    /// Google Android Credential Manager 规范建议：当浏览器已通过 <c>clientDataHash</c> 提供客户端数据哈希时，
    /// <c>response.clientDataJSON</c> 填 base64url("&lt;placeholder&gt;")，浏览器会用自己真实的 clientDataJSON 替换。
    /// </summary>
    public static readonly string PlaceholderClientDataJsonB64Url =
        PasskeyService.Base64Url(Encoding.UTF8.GetBytes("<placeholder>"));

    public static ParsedCreatePasskeyOptions ParseCreateOptions(
        string requestJson,
        bool requireChallenge = true,
        string? fallbackRpId = null)
    {
        if (string.IsNullOrWhiteSpace(requestJson))
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "requestJson is empty");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(requestJson);
        }
        catch (JsonException ex)
        {
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, $"Invalid create requestJson: {ex.Message}");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "create requestJson must be a JSON object");

            if (!root.TryGetProperty("rp", out var rp) || rp.ValueKind != JsonValueKind.Object)
                throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "rp object is required");

            var rpId = ReadOptionalString(rp, "id") ?? fallbackRpId;
            if (string.IsNullOrWhiteSpace(rpId))
                throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "Missing required field 'rp.id'");
            var rpName = ReadOptionalString(rp, "name") ?? rpId;

            if (!root.TryGetProperty("user", out var user) || user.ValueKind != JsonValueKind.Object)
                throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "user object is required");

            var userIdB64 = ReadRequiredString(user, "id");
            var userId = DecodeBase64UrlChecked(userIdB64, "user.id");
            var userName = ReadOptionalString(user, "name") ?? ReadOptionalString(user, "displayName") ?? "user";
            var userDisplayName = ReadOptionalString(user, "displayName") ?? userName;

            var challengeB64 = ReadOptionalString(root, "challenge");
            string challengeNormalized;
            if (!string.IsNullOrWhiteSpace(challengeB64))
                challengeNormalized = PasskeyService.Base64Url(DecodeBase64UrlChecked(challengeB64, "challenge"));
            else if (requireChallenge)
                throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "Missing required field 'challenge'");
            else
                challengeNormalized = "";

            var algorithms = new List<int>();
            if (root.TryGetProperty("pubKeyCredParams", out var paramsEl) && paramsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in paramsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var type = ReadOptionalString(item, "type");
                    if (type is not null && !string.Equals(type, "public-key", StringComparison.Ordinal))
                        continue;
                    if (item.TryGetProperty("alg", out var algEl) && algEl.TryGetInt32(out var alg))
                        algorithms.Add(alg);
                }
            }

            var excludeIds = ReadCredentialDescriptors(root, "excludeCredentials");

            return new ParsedCreatePasskeyOptions(
                rpId,
                rpName,
                userId,
                userName,
                userDisplayName,
                challengeNormalized,
                algorithms,
                excludeIds);
        }
    }

    /// <summary>
    /// 解析 Phase 1（<c>BeginGetPublicKeyCredentialOption</c>）候选查询 JSON。
    /// Chromium（Chrome/Edge）在 Phase 1 会出于隐私剥离 <c>challenge</c> 字段，这里绝不能强求 <c>challenge</c>。
    /// </summary>
    public static ParsedBeginGetPasskeyOptions ParseBeginGetOptions(string requestJson, string? fallbackRpId = null)
    {
        if (string.IsNullOrWhiteSpace(requestJson))
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "requestJson is empty");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(requestJson);
        }
        catch (JsonException ex)
        {
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, $"Invalid begin-get requestJson: {ex.Message}");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "begin-get requestJson must be a JSON object");

            var rpId = ReadOptionalString(root, "rpId") ?? fallbackRpId;
            if (string.IsNullOrWhiteSpace(rpId))
                throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "Missing required field 'rpId'");

            var allowIds = ReadCredentialDescriptors(root, "allowCredentials");
            return new ParsedBeginGetPasskeyOptions(rpId, allowIds);
        }
    }

    public static ParsedGetPasskeyOptions ParseGetOptions(
        string requestJson,
        bool requireChallenge = true,
        string? fallbackRpId = null)
    {
        if (string.IsNullOrWhiteSpace(requestJson))
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "requestJson is empty");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(requestJson);
        }
        catch (JsonException ex)
        {
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, $"Invalid get requestJson: {ex.Message}");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "get requestJson must be a JSON object");

            var rpId = ReadOptionalString(root, "rpId") ?? fallbackRpId;
            if (string.IsNullOrWhiteSpace(rpId))
                throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "Missing required field 'rpId'");

            var challengeB64 = ReadOptionalString(root, "challenge");
            string challengeNormalized;
            if (!string.IsNullOrWhiteSpace(challengeB64))
                challengeNormalized = PasskeyService.Base64Url(DecodeBase64UrlChecked(challengeB64, "challenge"));
            else if (requireChallenge)
                throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, "Missing required field 'challenge'");
            else
                challengeNormalized = "";

            var allowIds = ReadCredentialDescriptors(root, "allowCredentials");

            return new ParsedGetPasskeyOptions(rpId, challengeNormalized, allowIds);
        }
    }

    /// <summary>按 WebAuthn 规范构造 clientDataJSON UTF-8 字节。</summary>
    public static byte[] BuildClientDataJson(
        string type,
        string challengeB64Url,
        string origin,
        string? androidPackageName = null)
    {
        using var ms = new MemoryStream(256);
        using (var w = new Utf8JsonWriter(ms, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("type", type);
            w.WriteString("challenge", challengeB64Url);
            w.WriteString("origin", origin);
            if (!string.IsNullOrWhiteSpace(androidPackageName))
                w.WriteString("androidPackageName", androidPackageName);
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    /// <summary>执行 WebAuthn Create 并返回 `CreatePublicKeyCredentialResponse` 所需的 RegistrationResponseJSON。</summary>
    public static async Task<string> CreateCredentialJsonAsync(
        NativePasskeyEngine engine,
        string requestJson,
        string origin,
        string? androidPackageName = null,
        byte[]? providedClientDataHash = null)
    {
        var hasProvidedHash = providedClientDataHash is { Length: > 0 };
        var parsed = ParseCreateOptions(
            requestJson,
            requireChallenge: !hasProvidedHash,
            fallbackRpId: TryExtractHost(origin));
        var effectiveOrigin = string.IsNullOrWhiteSpace(origin) ? $"https://{parsed.RpId}" : origin;

        byte[] clientDataHash;
        string clientDataJsonB64Url;
        if (hasProvidedHash)
        {
            clientDataHash = providedClientDataHash!;
            clientDataJsonB64Url = PlaceholderClientDataJsonB64Url;
        }
        else
        {
            var clientDataJson = BuildClientDataJson(
                "webauthn.create",
                parsed.ChallengeB64Url,
                effectiveOrigin,
                androidPackageName);
            clientDataHash = SHA256.HashData(clientDataJson);
            clientDataJsonB64Url = PasskeyService.Base64Url(clientDataJson);
        }

        var rpIdBytes = Encoding.UTF8.GetBytes(parsed.RpId);
        var makeReq = new NativeMakeCredentialRequest(
            rpIdBytes,
            parsed.RpId,
            parsed.RpName,
            parsed.UserId,
            parsed.UserName,
            parsed.UserDisplayName,
            clientDataHash,
            parsed.RequestedAlgorithms,
            parsed.ExcludeCredentialIds);

        var result = await engine.MakeCredentialAsync(makeReq);
        var attestationObject = NativePasskeyEngine.BuildNoneAttestationObject(result.AuthenticatorData);
        var credIdB64 = PasskeyService.Base64Url(result.CredentialId);

        using var ms = new MemoryStream(1024);
        using (var w = new Utf8JsonWriter(ms, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("id", credIdB64);
            w.WriteString("rawId", credIdB64);
            w.WriteString("type", "public-key");
            w.WriteString("authenticatorAttachment", "platform");

            w.WritePropertyName("response");
            w.WriteStartObject();
            w.WriteString("clientDataJSON", clientDataJsonB64Url);
            w.WriteString("attestationObject", PasskeyService.Base64Url(attestationObject));
            w.WriteString("authenticatorData", PasskeyService.Base64Url(result.AuthenticatorData));
            if (result.PublicKeySpki is { Length: > 0 })
                w.WriteString("publicKey", PasskeyService.Base64Url(result.PublicKeySpki));
            w.WriteNumber("publicKeyAlgorithm", result.PublicKeyAlgorithm);
            w.WritePropertyName("transports");
            w.WriteStartArray();
            w.WriteStringValue("internal");
            w.WriteStringValue("hybrid");
            w.WriteEndArray();
            w.WriteEndObject();

            w.WritePropertyName("clientExtensionResults");
            w.WriteStartObject();
            w.WritePropertyName("credProps");
            w.WriteStartObject();
            w.WriteBoolean("rk", true);
            w.WriteEndObject();
            w.WriteEndObject();

            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>执行 WebAuthn Get 并返回 `PublicKeyCredential` 所需的 AuthenticationResponseJSON。</summary>
    public static async Task<string> GetAssertionJsonAsync(
        NativePasskeyEngine engine,
        string requestJson,
        string origin,
        string? androidPackageName = null,
        byte[]? providedClientDataHash = null,
        string? selectedCredentialId = null)
    {
        var hasProvidedHash = providedClientDataHash is { Length: > 0 };
        var parsed = ParseGetOptions(
            requestJson,
            requireChallenge: !hasProvidedHash,
            fallbackRpId: TryExtractHost(origin));
        var effectiveOrigin = string.IsNullOrWhiteSpace(origin) ? $"https://{parsed.RpId}" : origin;

        byte[] clientDataHash;
        string clientDataJsonB64Url;
        if (hasProvidedHash)
        {
            clientDataHash = providedClientDataHash!;
            clientDataJsonB64Url = PlaceholderClientDataJsonB64Url;
        }
        else
        {
            var clientDataJson = BuildClientDataJson(
                "webauthn.get",
                parsed.ChallengeB64Url,
                effectiveOrigin,
                androidPackageName);
            clientDataHash = SHA256.HashData(clientDataJson);
            clientDataJsonB64Url = PasskeyService.Base64Url(clientDataJson);
        }

        var rpIdBytes = Encoding.UTF8.GetBytes(parsed.RpId);
        var assertReq = new NativeGetAssertionRequest(
            rpIdBytes,
            parsed.RpId,
            clientDataHash,
            parsed.AllowCredentialIds);

        var result = await engine.GetAssertionAsync(assertReq, selectedCredentialId);
        var credIdB64 = PasskeyService.Base64Url(result.CredentialId);

        using var ms = new MemoryStream(1024);
        using (var w = new Utf8JsonWriter(ms, WriterOptions))
        {
            w.WriteStartObject();
            w.WriteString("id", credIdB64);
            w.WriteString("rawId", credIdB64);
            w.WriteString("type", "public-key");
            w.WriteString("authenticatorAttachment", "platform");

            w.WritePropertyName("response");
            w.WriteStartObject();
            w.WriteString("clientDataJSON", clientDataJsonB64Url);
            w.WriteString("authenticatorData", PasskeyService.Base64Url(result.AuthenticatorData));
            w.WriteString("signature", PasskeyService.Base64Url(result.Signature));
            if (result.UserId.Length > 0)
                w.WriteString("userHandle", PasskeyService.Base64Url(result.UserId));
            w.WriteEndObject();

            w.WritePropertyName("clientExtensionResults");
            w.WriteStartObject();
            w.WriteEndObject();

            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static string? TryExtractHost(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return null;
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host)
            ? uri.Host
            : null;
    }

    private static List<byte[]> ReadCredentialDescriptors(JsonElement root, string propertyName)
    {
        var result = new List<byte[]>();
        if (!root.TryGetProperty(propertyName, out var listEl) || listEl.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var item in listEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var idStr = ReadOptionalString(item, "id");
            if (string.IsNullOrWhiteSpace(idStr)) continue;
            try
            {
                var bytes = PasskeyService.DecodeBase64Url(idStr.TrimEnd('='));
                if (bytes.Length > 0) result.Add(bytes);
            }
            catch (FormatException)
            {
                // 忽略格式异常的单个描述符，避免整个请求崩溃
            }
        }
        return result;
    }

    private static string ReadRequiredString(JsonElement obj, string name)
    {
        var value = ReadOptionalString(obj, name);
        if (string.IsNullOrWhiteSpace(value))
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, $"Missing required field '{name}'");
        return value;
    }

    private static string? ReadOptionalString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String && el.GetString() is { Length: > 0 } s
            ? s
            : null;

    private static byte[] DecodeBase64UrlChecked(string value, string fieldName)
    {
        try
        {
            var bytes = PasskeyService.DecodeBase64Url(value.TrimEnd('='));
            if (bytes.Length == 0)
                throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, $"Field '{fieldName}' cannot be empty");
            return bytes;
        }
        catch (FormatException)
        {
            throw new NativePasskeyEngineException(NativePasskeyErrorCode.InvalidParameter, $"Field '{fieldName}' is not valid base64url");
        }
    }
}
