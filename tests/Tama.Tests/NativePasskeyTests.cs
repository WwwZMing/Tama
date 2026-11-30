using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Tama.Core.Interfaces;
using Tama.Data.Database;
using Tama.Services.Passkey;
using Tama.Services.WebAuthn;

namespace Tama.Tests;

/// <summary>
/// Windows 11 原生通行密钥插件内核（NativePasskeyEngine）行为测试：
///   · CTAP2 authenticatorGetInfo CBOR 结构与 canonical 键序
///   · CTAP2 COSE_Key（ES256 / RS256）编码
///   · MakeCredential（算法协商、excludeList 拒绝、authenticatorData 格式与 BE/BS 标记）
///   · GetAssertion（allowList 与可发现凭据匹配、签名用公钥真实验签）
///   · 凭据元数据同步项（PasskeySyncItem）映射
/// </summary>
public sealed class NativePasskeyTests : IDisposable
{
    private readonly SqliteConnection _authConn;
    private readonly SqliteConnection _vaultConn;
    private readonly AuthDbContext _authDb;
    private readonly TamaDbContext _vaultDb;
    private readonly DatabaseKeyService _keyService;
    private readonly PasskeyService _passkeyService;
    private readonly NativePasskeyEngine _engine;
    private readonly VaultDataChangeNotifier _dataChanges;

    public NativePasskeyTests()
    {
        _authConn = new SqliteConnection("Data Source=:memory:");
        _authConn.Open();
        _vaultConn = new SqliteConnection("Data Source=:memory:");
        _vaultConn.Open();

        _authDb = new AuthDbContext(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_authConn).Options);
        _authDb.Database.EnsureCreated();

        _vaultDb = new TamaDbContext(new DbContextOptionsBuilder<TamaDbContext>().UseSqlite(_vaultConn).Options);
        _vaultDb.Database.EnsureCreated();

        _keyService = new DatabaseKeyService();
        _keyService.SetKey(RandomNumberGenerator.GetBytes(32));

        _dataChanges = new VaultDataChangeNotifier();
        _passkeyService = new PasskeyService(_authDb, _vaultDb, _keyService, new DummyPasskeyPlatform(), dataChanges: _dataChanges);
        _engine = new NativePasskeyEngine(_vaultDb, _passkeyService, _dataChanges);
    }

    [Fact]
    public void BuildAuthenticatorGetInfoCbor_ProducesExactCtap2CanonicalBytes()
    {
        var bytes = NativePasskeyEngine.BuildAuthenticatorGetInfoCbor();

        // {
        //   1: ["FIDO_2_0", "FIDO_2_1"],
        //   3: h'<TamaAaguid>',
        //   4: {"rk": true, "up": true, "uv": true},
        //   9: ["internal"],
        //   10: [{"alg": -7, "type": "public-key"}, {"alg": -257, "type": "public-key"}]
        // }
        var expectedHex =
            "A5" +
            "0182684649444F5F325F30684649444F5F325F31" +
            "0350" + Convert.ToHexString(NativePasskeyEngine.TamaAaguid) +
            "04A362726BF5627570F5627576F5" +
            "098168696E7465726E616C" +
            "0A82" +
            "A263616C672664747970656A7075626C69632D6B6579" +
            "A263616C6739010064747970656A7075626C69632D6B6579";
        Assert.Equal(Convert.FromHexString(expectedHex), bytes);
    }

    [Fact]
    public void EncodeCtap2CoseKeys_ConformsToCtap2CanonicalByteOrder()
    {
        var x = Enumerable.Repeat((byte)0x11, 32).ToArray();
        var y = Enumerable.Repeat((byte)0x22, 32).ToArray();
        var p256 = NativePasskeyEngine.EncodeCtap2CoseP256Key(x, y);

        // CTAP2 canonical byte order: 1(0x01) < 3(0x03) < -1(0x20) < -2(0x21) < -3(0x22)
        var expectedEc = Convert.FromHexString(
            "A5" +
            "0102" +
            "0326" +
            "2001" +
            "215820" + new string('1', 64) +
            "225820" + new string('2', 64));
        Assert.Equal(expectedEc, p256);

        var n = new byte[] { 0xAA, 0xBB, 0xCC };
        var e = new byte[] { 0x01, 0x00, 0x01 };
        var rsa = NativePasskeyEngine.EncodeCtap2CoseRsaKey(n, e);

        var expectedRsa = Convert.FromHexString(
            "A4" +
            "0103" +
            "03390100" +
            "2043AABBCC" +
            "2143010001");
        Assert.Equal(expectedRsa, rsa);
    }

    [Fact]
    public async Task MakeCredential_And_GetAssertion_Es256_RoundTripsAndVerifiesSignature()
    {
        var rpId = "webauthn.io";
        var rpIdBytes = Encoding.UTF8.GetBytes(rpId);
        var userId = Encoding.UTF8.GetBytes("user-handle-42");
        var clientDataHash = SHA256.HashData("{\"type\":\"webauthn.create\"}"u8);

        var created = await _engine.MakeCredentialAsync(new NativeMakeCredentialRequest(
            RpIdBytes: rpIdBytes,
            RpId: rpId,
            RpName: "WebAuthn.io",
            UserId: userId,
            UserName: "alice@example.com",
            UserDisplayName: "Alice",
            ClientDataHash: clientDataHash,
            RequestedAlgorithms: [-7, -257],
            ExcludeCredentialIds: []));

        // authenticatorData: rpIdHash(32) + flags(0x5D) + signCount(4) + AAGUID(16) + credIdLen(2) + credId + COSE
        Assert.True(created.AuthenticatorData.Length > 55 + created.CredentialId.Length);
        Assert.Equal(SHA256.HashData(rpIdBytes), created.AuthenticatorData[..32]);
        Assert.Equal(0x5D, created.AuthenticatorData[32]);
        Assert.Equal(NativePasskeyEngine.TamaAaguid, created.AuthenticatorData[37..53]);

        var credIdLen = (created.AuthenticatorData[53] << 8) | created.AuthenticatorData[54];
        Assert.Equal(created.CredentialId.Length, credIdLen);
        Assert.Equal(created.CredentialId, created.AuthenticatorData[55..(55 + credIdLen)]);

        // 验证内嵌 COSE 公钥前导字节符合 CTAP2 Canonical ES256 (A5 01 02 03 26 20 01)
        var coseBytes = created.AuthenticatorData[(55 + credIdLen)..];
        Assert.Equal(Convert.FromHexString("A5010203262001"), coseBytes[..7]);

        // GetAssertion 并用数据库中的 SPKI 公钥真实验签
        var getClientDataHash = SHA256.HashData("{\"type\":\"webauthn.get\"}"u8);
        var assertion = await _engine.GetAssertionAsync(new NativeGetAssertionRequest(
            RpIdBytes: rpIdBytes,
            RpId: rpId,
            ClientDataHash: getClientDataHash,
            AllowCredentialIds: [created.CredentialId]));

        Assert.Equal(created.CredentialId, assertion.CredentialId);
        Assert.Equal(userId, assertion.UserId);
        Assert.Equal(0x1D, assertion.AuthenticatorData[32]);

        var stored = await _vaultDb.PasskeyCredentials.SingleAsync();
        using var verifyEcdsa = ECDsa.Create();
        verifyEcdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(stored.PublicKey), out _);
        var signedPayload = assertion.AuthenticatorData.Concat(getClientDataHash).ToArray();
        Assert.True(verifyEcdsa.VerifyData(signedPayload, assertion.Signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    [Fact]
    public async Task MakeCredential_Rs256Only_And_GetAssertion_VerifiesRsaSignature()
    {
        var rpId = "login.microsoft.com";
        var rpIdBytes = Encoding.UTF8.GetBytes(rpId);
        var userId = RandomNumberGenerator.GetBytes(16);

        var created = await _engine.MakeCredentialAsync(new NativeMakeCredentialRequest(
            RpIdBytes: rpIdBytes,
            RpId: rpId,
            RpName: "Microsoft",
            UserId: userId,
            UserName: "bob@outlook.com",
            UserDisplayName: "Bob",
            ClientDataHash: SHA256.HashData("create"u8),
            RequestedAlgorithms: [-257],
            ExcludeCredentialIds: []));

        var getHash = SHA256.HashData("get"u8);
        var assertion = await _engine.GetAssertionAsync(new NativeGetAssertionRequest(
            RpIdBytes: rpIdBytes,
            RpId: rpId,
            ClientDataHash: getHash,
            AllowCredentialIds: []));

        var stored = await _vaultDb.PasskeyCredentials.SingleAsync();
        using var verifyRsa = RSA.Create();
        verifyRsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(stored.PublicKey), out _);
        var signedPayload = assertion.AuthenticatorData.Concat(getHash).ToArray();
        Assert.True(verifyRsa.VerifyData(signedPayload, assertion.Signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        Assert.Equal(created.CredentialId, assertion.CredentialId);
    }

    [Fact]
    public async Task MakeCredential_ExcludedCredentialPresent_ThrowsCredentialExists()
    {
        var rpId = "github.com";
        var rpIdBytes = Encoding.UTF8.GetBytes(rpId);
        var first = await _engine.MakeCredentialAsync(new NativeMakeCredentialRequest(
            rpIdBytes, rpId, "GitHub", Encoding.UTF8.GetBytes("u1"), "dev", "Dev",
            SHA256.HashData("c1"u8), [-7], []));

        var ex = await Assert.ThrowsAsync<NativePasskeyEngineException>(() =>
            _engine.MakeCredentialAsync(new NativeMakeCredentialRequest(
                rpIdBytes, rpId, "GitHub", Encoding.UTF8.GetBytes("u1"), "dev", "Dev",
                SHA256.HashData("c2"u8), [-7], [first.CredentialId])));

        Assert.Equal(NativePasskeyErrorCode.CredentialExists, ex.Code);
    }

    [Fact]
    public async Task ListSyncItems_ReturnsMetadataForAllLocalPasskeys()
    {
        var rpIdBytes = Encoding.UTF8.GetBytes("example.com");
        var created = await _engine.MakeCredentialAsync(new NativeMakeCredentialRequest(
            rpIdBytes, "example.com", "Example", Encoding.UTF8.GetBytes("uid-1"), "me@example.com", "Me",
            SHA256.HashData("c"u8), [-7], []));

        var items = await _passkeyService.ListLocalSyncItems();
        var item = Assert.Single(items);
        Assert.Equal(created.CredentialId, item.CredentialId);
        Assert.Equal("example.com", item.RpId);
        Assert.Equal("Example", item.RpName);
        Assert.Equal("me@example.com", item.UserName);
    }

    [Fact]
    public async Task WebAuthnCredentialJsonEngine_CreateAndGet_NativeAppRoundTripVerifiesSignature()
    {
        var challenge = PasskeyService.Base64Url(RandomNumberGenerator.GetBytes(32));
        var userId = PasskeyService.Base64Url(Encoding.UTF8.GetBytes("android-user-1"));
        var createJson = $$"""
        {
          "rp": { "id": "passkeys.example", "name": "Passkeys Example" },
          "user": { "id": "{{userId}}", "name": "alice@passkeys.example", "displayName": "Alice" },
          "challenge": "{{challenge}}",
          "pubKeyCredParams": [
            { "type": "public-key", "alg": -7 },
            { "type": "public-key", "alg": -257 }
          ]
        }
        """;

        var fakeCert = Encoding.UTF8.GetBytes("sample-apk-signing-cert");
        var origin = WebAuthnCredentialJsonEngine.FormatAndroidApkOrigin(fakeCert);
        Assert.StartsWith("android:apk-key-hash:", origin, StringComparison.Ordinal);

        var registrationJson = await WebAuthnCredentialJsonEngine.CreateCredentialJsonAsync(
            _engine,
            createJson,
            origin,
            androidPackageName: "com.example.client",
            providedClientDataHash: null);

        using var regDoc = System.Text.Json.JsonDocument.Parse(registrationJson);
        var regRoot = regDoc.RootElement;
        var credId = regRoot.GetProperty("id").GetString()!;
        Assert.Equal(credId, regRoot.GetProperty("rawId").GetString());
        Assert.Equal("public-key", regRoot.GetProperty("type").GetString());
        Assert.Equal("platform", regRoot.GetProperty("authenticatorAttachment").GetString());
        Assert.DoesNotContain('=', credId);

        var regResp = regRoot.GetProperty("response");
        Assert.Equal(-7, regResp.GetProperty("publicKeyAlgorithm").GetInt32());
        var attestationBytes = PasskeyService.DecodeBase64Url(regResp.GetProperty("attestationObject").GetString()!);
        // CTAP2 / Chromium Canonical CBOR 键序：长度优先 → "fmt"(3) < "attStmt"(7) < "authData"(8)
        // A3 63 "fmt" 64 "none" 67 "attStmt" A0 68 "authData" ...
        var expectedAttestationPrefix = Convert.FromHexString("A363666D74646E6F6E656761747453746D74A0686175746844617461");
        Assert.Equal(expectedAttestationPrefix, attestationBytes[..expectedAttestationPrefix.Length]);
        var spki = PasskeyService.DecodeBase64Url(regResp.GetProperty("publicKey").GetString()!);
        var regClientDataBytes = PasskeyService.DecodeBase64Url(regResp.GetProperty("clientDataJSON").GetString()!);
        using (var cdDoc = System.Text.Json.JsonDocument.Parse(regClientDataBytes))
        {
            Assert.Equal("webauthn.create", cdDoc.RootElement.GetProperty("type").GetString());
            Assert.Equal(challenge, cdDoc.RootElement.GetProperty("challenge").GetString());
            Assert.Equal(origin, cdDoc.RootElement.GetProperty("origin").GetString());
            Assert.Equal("com.example.client", cdDoc.RootElement.GetProperty("androidPackageName").GetString());
        }

        // 再建同站第二个账号，验证 selectedCredentialId 精确命中指定凭据
        var userId2 = PasskeyService.Base64Url(Encoding.UTF8.GetBytes("android-user-2"));
        var createJson2 = createJson.Replace(userId, userId2).Replace("alice@passkeys.example", "bob@passkeys.example");
        var registrationJson2 = await WebAuthnCredentialJsonEngine.CreateCredentialJsonAsync(
            _engine, createJson2, origin, androidPackageName: "com.example.client", providedClientDataHash: null);
        using var regDoc2 = System.Text.Json.JsonDocument.Parse(registrationJson2);
        var credId2 = regDoc2.RootElement.GetProperty("id").GetString()!;
        Assert.NotEqual(credId, credId2);

        var candidates = await _engine.ListAssertionCandidatesAsync("passkeys.example");
        Assert.Equal(2, candidates.Count);

        var getChallenge = PasskeyService.Base64Url(RandomNumberGenerator.GetBytes(32));
        var getJson = $$"""
        {
          "rpId": "passkeys.example",
          "challenge": "{{getChallenge}}"
        }
        """;

        var assertionJson = await WebAuthnCredentialJsonEngine.GetAssertionJsonAsync(
            _engine,
            getJson,
            origin,
            androidPackageName: "com.example.client",
            providedClientDataHash: null,
            selectedCredentialId: credId);

        using var assertDoc = System.Text.Json.JsonDocument.Parse(assertionJson);
        var assertRoot = assertDoc.RootElement;
        Assert.Equal(credId, assertRoot.GetProperty("id").GetString());
        var assertResp = assertRoot.GetProperty("response");
        var assertClientData = PasskeyService.DecodeBase64Url(assertResp.GetProperty("clientDataJSON").GetString()!);
        var authData = PasskeyService.DecodeBase64Url(assertResp.GetProperty("authenticatorData").GetString()!);
        var signature = PasskeyService.DecodeBase64Url(assertResp.GetProperty("signature").GetString()!);
        var returnedUserHandle = PasskeyService.DecodeBase64Url(assertResp.GetProperty("userHandle").GetString()!);
        Assert.Equal("android-user-1", Encoding.UTF8.GetString(returnedUserHandle));

        using var verifyEcdsa = ECDsa.Create();
        verifyEcdsa.ImportSubjectPublicKeyInfo(spki, out _);
        var signedPayload = authData.Concat(SHA256.HashData(assertClientData)).ToArray();
        Assert.True(verifyEcdsa.VerifyData(signedPayload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
    }

    [Fact]
    public async Task WebAuthnCredentialJsonEngine_BrowserProvidedClientDataHash_SignsExactProvidedHash()
    {
        var challenge = PasskeyService.Base64Url(RandomNumberGenerator.GetBytes(32));
        var userId = PasskeyService.Base64Url(Encoding.UTF8.GetBytes("browser-user"));
        var createJson = $$"""
        {
          "rp": { "id": "github.com", "name": "GitHub" },
          "user": { "id": "{{userId}}", "name": "octocat", "displayName": "Octocat" },
          "challenge": "{{challenge}}",
          "pubKeyCredParams": [{ "type": "public-key", "alg": -7 }]
        }
        """;

        var createHash = SHA256.HashData("{\"type\":\"webauthn.create\",\"origin\":\"https://github.com\"}"u8);
        var regJson = await WebAuthnCredentialJsonEngine.CreateCredentialJsonAsync(
            _engine, createJson, "https://github.com", androidPackageName: null, providedClientDataHash: createHash);
        using var regDoc = System.Text.Json.JsonDocument.Parse(regJson);
        var spki = PasskeyService.DecodeBase64Url(regDoc.RootElement.GetProperty("response").GetProperty("publicKey").GetString()!);

        var browserClientDataHash = SHA256.HashData("{\"type\":\"webauthn.get\",\"challenge\":\"browser-exact\",\"origin\":\"https://github.com\"}"u8);
        // Phase 1（BeginGetPublicKeyCredentialOption）在 Chromium 中可能不带 challenge
        var beginParsed = WebAuthnCredentialJsonEngine.ParseBeginGetOptions("""{ "rpId": "github.com", "allowCredentials": [] }""");
        Assert.Equal("github.com", beginParsed.RpId);
        Assert.Empty(beginParsed.AllowCredentialIds);

        // Phase 2 当浏览器已提供 clientDataHash 时，即便 requestJson 不含 challenge 也应顺利签名，且 clientDataJSON 为标准占位符
        var getJson = """{ "rpId": "github.com" }""";
        var assertJson = await WebAuthnCredentialJsonEngine.GetAssertionJsonAsync(
            _engine, getJson, "https://github.com", androidPackageName: null, providedClientDataHash: browserClientDataHash);

        using var assertDoc = System.Text.Json.JsonDocument.Parse(assertJson);
        var resp = assertDoc.RootElement.GetProperty("response");
        Assert.Equal(WebAuthnCredentialJsonEngine.PlaceholderClientDataJsonB64Url, resp.GetProperty("clientDataJSON").GetString());
        var authData = PasskeyService.DecodeBase64Url(resp.GetProperty("authenticatorData").GetString()!);
        var signature = PasskeyService.DecodeBase64Url(resp.GetProperty("signature").GetString()!);

        using var verifyEcdsa = ECDsa.Create();
        verifyEcdsa.ImportSubjectPublicKeyInfo(spki, out _);
        Assert.True(verifyEcdsa.VerifyData(
            authData.Concat(browserClientDataHash).ToArray(),
            signature,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence));
    }

    [Fact]
    public async Task DataChangeNotifier_FiresPasskeysChangedOnCreateAndDelete()
    {
        var events = new List<VaultDataKind>();
        _dataChanges.Changed += kind => events.Add(kind);

        var created = await _engine.MakeCredentialAsync(new NativeMakeCredentialRequest(
            Encoding.UTF8.GetBytes("notify.example"), "notify.example", "Notify",
            Encoding.UTF8.GetBytes("u1"), "alice", "Alice",
            SHA256.HashData("c"u8), [-7], []));

        Assert.Single(events, VaultDataKind.Passkeys);

        await _passkeyService.Delete(PasskeyService.Base64Url(created.CredentialId));
        Assert.Equal(2, events.Count);
        Assert.All(events, k => Assert.Equal(VaultDataKind.Passkeys, k));
    }

    public void Dispose()
    {
        _keyService.Lock();
        _vaultDb.Dispose();
        _authDb.Dispose();
        _vaultConn.Dispose();
        _authConn.Dispose();
    }

    private sealed class DummyPasskeyPlatform : IPasskeyPlatformService
    {
        public bool IsAvailable() => true;
        public Task<bool> AuthenticateAsync(string title, string subtitle) => Task.FromResult(true);
    }
}
