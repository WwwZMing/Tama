using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tama.NativeBridge;
using Xunit;

namespace Tama.Tests;

/// <summary>
/// C# NativeAOT C ABI 垂直切片端到端测试（不触碰真实数据目录，全程隔离在临时目录）：
/// 覆盖 init / version / setup / lock / unlock / 宿主生物识别回调 / vault CRUD / autofill /
/// Android 14+ 原生通行密钥（parse_create / create_json / begin_get / get_json）。
/// </summary>
[Collection("NativeBridgeSequential")]
public sealed unsafe class NativeBridgeTests : IDisposable
{
    private readonly string _tempDir;
    private static string? s_savedBioCiphertext;
    private static bool s_bioAvailable;
    private static bool s_bioAuthResult;

    public NativeBridgeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "tama-nativebridge-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        s_savedBioCiphertext = null;
        s_bioAvailable = true;
        s_bioAuthResult = true;
    }

    private static readonly delegate* unmanaged[Cdecl]<byte*, int> FnInit = &NativeExports.TamaInit;
    private static readonly delegate* unmanaged[Cdecl]<void> FnShutdown = &NativeExports.TamaShutdown;
    private static readonly delegate* unmanaged[Cdecl]<int> FnIsUnlocked = &NativeExports.TamaIsUnlocked;
    private static readonly delegate* unmanaged[Cdecl]<void> FnLock = &NativeExports.TamaLock;
    private static readonly delegate* unmanaged[Cdecl]<NativeBiometricCallbacks*, void> FnRegisterBio = &NativeExports.TamaRegisterBiometricCallbacks;
    private static readonly delegate* unmanaged[Cdecl]<byte*, byte*, byte*> FnInvoke = &NativeExports.TamaInvoke;
    private static readonly delegate* unmanaged[Cdecl]<byte*, void> FnFreeString = &NativeExports.TamaFreeString;

    public void Dispose()
    {
        FnShutdown();
        FnRegisterBio(null);
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* 忽略临时目录清理竞争 */ }
        }
    }

    private static string CallNative(string method, string? paramsJson = null)
    {
        var methodPtr = (byte*)Marshal.StringToCoTaskMemUTF8(method);
        var paramsPtr = paramsJson is null ? null : (byte*)Marshal.StringToCoTaskMemUTF8(paramsJson);
        byte* resPtr = null;
        try
        {
            resPtr = FnInvoke(methodPtr, paramsPtr);
            return Marshal.PtrToStringUTF8((nint)resPtr) ?? "";
        }
        finally
        {
            if (resPtr is not null) FnFreeString(resPtr);
            if (paramsPtr is not null) Marshal.FreeCoTaskMem((nint)paramsPtr);
            Marshal.FreeCoTaskMem((nint)methodPtr);
        }
    }

    private void InitRuntime()
    {
        var dirPtr = (byte*)Marshal.StringToCoTaskMemUTF8(_tempDir);
        try
        {
            var rc = FnInit(dirPtr);
            Assert.Equal(0, rc);
        }
        finally
        {
            Marshal.FreeCoTaskMem((nint)dirPtr);
        }
    }

    [Fact]
    public void VerticalSlice_Auth_Vault_Autofill_Biometric_And_Passkey_RoundTrip()
    {
        var cbs = new NativeBiometricCallbacks
        {
            IsAvailable = &StubIsAvailable,
            IsConfigured = &StubIsConfigured,
            SetupKey = &StubSetupKey,
            EncryptPassword = &StubEncrypt,
            DecryptPassword = &StubDecrypt,
            SaveEncryptedPassword = &StubSaveEncrypted,
            GetEncryptedPassword = &StubGetEncrypted,
            ClearEncryptedPassword = &StubClearEncrypted,
            Authenticate = &StubAuthenticate,
            FreeHostString = &StubFreeHostString,
        };
        FnRegisterBio(&cbs);
        InitRuntime();

        // 1. 版本信息
        using (var doc = JsonDocument.Parse(CallNative("core/version")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("nativeaot", doc.RootElement.GetProperty("data").GetProperty("runtime").GetString());
            Assert.Equal("sqlite3mc", doc.RootElement.GetProperty("data").GetProperty("sqlite").GetString());
        }

        // 2. Setup 主密码（自动通过宿主生物识别回调注册设备凭据）
        using (var doc = JsonDocument.Parse(CallNative("auth/setup", """{"password":"Master-Password-123!"}""")))
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(1, FnIsUnlocked());
        Assert.NotNull(s_savedBioCiphertext);

        // 3. 锁定 & 生物识别免密解锁（alreadyVerified=true，模拟 CredentialProviderActivity 刚按完指纹）
        FnLock();
        Assert.Equal(0, FnIsUnlocked());

        using (var doc = JsonDocument.Parse(CallNative("auth/unlock_biometric", """{"alreadyVerified":true}""")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("value").GetBoolean());
        }
        Assert.Equal(1, FnIsUnlocked());

        // 4. Vault Create + Search + Get + Autofill Search/Save
        string createdId;
        using (var doc = JsonDocument.Parse(CallNative("vault/create", """
            {
              "type": 1,
              "name": "GitHub",
              "notes": "primary account",
              "login": { "username": "octocat", "password": "secret-password", "uris": ["https://github.com"] }
            }
            """)))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            createdId = doc.RootElement.GetProperty("data").GetProperty("id").GetString()!;
            Assert.False(string.IsNullOrEmpty(createdId));
        }

        using (var doc = JsonDocument.Parse(CallNative("autofill/search", """{"query":"github.com","limit":3}""")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var arr = doc.RootElement.GetProperty("data");
            Assert.Equal(1, arr.GetArrayLength());
            Assert.Equal("octocat", arr[0].GetProperty("username").GetString());
            Assert.Equal("secret-password", arr[0].GetProperty("password").GetString());
        }

        using (var doc = JsonDocument.Parse(CallNative("autofill/save", """{"username":"alice","password":"pw-new","searchKey":"example.org"}""")))
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());

        using (var doc = JsonDocument.Parse(CallNative("autofill/search", """{"query":"example.org","limit":3}""")))
        {
            var arr = doc.RootElement.GetProperty("data");
            Assert.Equal(1, arr.GetArrayLength());
            Assert.Equal("alice", arr[0].GetProperty("username").GetString());
        }

        // 5. Android 14+ 原生通行密钥 Create + BeginGet + GetAssertion 全链路
        var createReqJson = """
            {
              "rp": { "id": "example.com", "name": "Example" },
              "user": { "id": "dXNlci0x", "name": "alice@example.com", "displayName": "Alice" },
              "challenge": "Y2hhbGxlbmdlLXRlc3QtMTIz",
              "pubKeyCredParams": [{ "type": "public-key", "alg": -7 }]
            }
            """;

        string credId;
        using (var doc = JsonDocument.Parse(CallNative("passkey/create_json", JsonSerializer.Serialize(new
        {
            requestJson = createReqJson,
            origin = "https://example.com"
        }))))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var responseJson = doc.RootElement.GetProperty("data").GetProperty("responseJson").GetString()!;
            using var respDoc = JsonDocument.Parse(responseJson);
            credId = respDoc.RootElement.GetProperty("id").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(credId));
        }

        // Phase 1 BeginGet（无 challenge）
        using (var doc = JsonDocument.Parse(CallNative("passkey/begin_get", """{"requestJson":"{\"rpId\":\"example.com\"}"}""")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var candidates = doc.RootElement.GetProperty("data").GetProperty("candidates");
            Assert.Equal(1, candidates.GetArrayLength());
            Assert.Equal(credId, candidates[0].GetProperty("credentialId").GetString());
        }

        // Phase 2 GetAssertion 签名
        var getReqJson = """{"rpId":"example.com","challenge":"bG9naW4tY2hhbGxlbmdlLTQ1Ng"}""";
        using (var doc = JsonDocument.Parse(CallNative("passkey/get_json", JsonSerializer.Serialize(new
        {
            requestJson = getReqJson,
            origin = "https://example.com",
            selectedCredentialId = credId
        }))))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var responseJson = doc.RootElement.GetProperty("data").GetProperty("responseJson").GetString()!;
            using var respDoc = JsonDocument.Parse(responseJson);
            Assert.Equal(credId, respDoc.RootElement.GetProperty("id").GetString());
            Assert.False(string.IsNullOrWhiteSpace(respDoc.RootElement.GetProperty("response").GetProperty("signature").GetString()));
        }
    }

    [Fact]
    public void ExtendedCommands_Password_Totp_Watchtower_ExportImport_And_PassphraseRecovery()
    {
        InitRuntime();
        using (var doc = JsonDocument.Parse(CallNative("auth/setup", """{"password":"Master-Password-123!"}""")))
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());

        // 1. Password generate + strength + RFC 6238 TOTP
        using (var doc = JsonDocument.Parse(CallNative("password/generate", """{"length":24,"options":{"uppercase":true,"lowercase":true,"numbers":true,"symbols":true}}""")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var pwd = doc.RootElement.GetProperty("data").GetProperty("password").GetString()!;
            Assert.Equal(24, pwd.Length);
        }

        using (var doc = JsonDocument.Parse(CallNative("password/strength", """{"password":"Strong!Password#2026"}""")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("Strong", doc.RootElement.GetProperty("data").GetProperty("label").GetString());
        }

        using (var doc = JsonDocument.Parse(CallNative("password/totp", """{"secret":"JBSWY3DPEHPK3PXP","timestamp":1700000000}""")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var code = doc.RootElement.GetProperty("data").GetProperty("code").GetString()!;
            Assert.Equal(6, code.Length);
            Assert.Equal(30, doc.RootElement.GetProperty("data").GetProperty("period").GetInt32());
        }

        // 2. Create a cipher, export Tama & Bitwarden JSON, preview + import round-trip
        using (var doc = JsonDocument.Parse(CallNative("vault/create", """
            {
              "type": 1,
              "name": "Demo Service",
              "login": { "username": "user@demo.io", "password": "123", "uris": ["http://demo.io"] }
            }
            """)))
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());

        string exportedJson;
        using (var doc = JsonDocument.Parse(CallNative("vault/export_tama")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("count").GetInt32());
            exportedJson = doc.RootElement.GetProperty("data").GetProperty("json").GetString()!;
        }

        using (var doc = JsonDocument.Parse(CallNative("vault/export_bitwarden")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("count").GetInt32());
        }

        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(exportedJson));
        using (var doc = JsonDocument.Parse(CallNative("vault/import_preview", JsonSerializer.Serialize(new { fileBase64 = b64 }))))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("data").GetProperty("isTamaVault").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("total").GetInt32());
        }

        using (var doc = JsonDocument.Parse(CallNative("vault/import_tama", JsonSerializer.Serialize(new { fileBase64 = b64, restoreFolders = true, skipDuplicates = true }))))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(0, doc.RootElement.GetProperty("data").GetProperty("imported").GetInt32());
            Assert.Equal(1, doc.RootElement.GetProperty("data").GetProperty("skipped").GetInt32());
        }

        // 2b. Unified JSON preview + selective import (Bitwarden JSON + Tama JSON)
        var bwSample = """
            {
              "encrypted": false,
              "folders": [{ "id": "f1", "name": "Work" }],
              "items": [{
                "type": 1,
                "name": "Bitwarden Sample",
                "folderId": "f1",
                "login": { "username": "bw@example.com", "password": "secret" }
              }]
            }
            """;
        var bwB64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(bwSample));
        using (var doc = JsonDocument.Parse(CallNative("import/unified_preview", JsonSerializer.Serialize(new { fileBase64 = bwB64 }))))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var d = doc.RootElement.GetProperty("data");
            Assert.Equal("bitwarden-json", d.GetProperty("format").GetString());
            Assert.Equal(1, d.GetProperty("totalCiphers").GetInt32());
            Assert.Equal(1, d.GetProperty("folders").GetArrayLength());
        }
        using (var doc = JsonDocument.Parse(CallNative("import/unified_execute", JsonSerializer.Serialize(new { fileBase64 = bwB64, importCiphers = false, importPasskeys = true, restoreFolders = true, skipDuplicates = true }))))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var d = doc.RootElement.GetProperty("data");
            Assert.Equal(0, d.GetProperty("imported").GetInt32());
            Assert.Equal(0, d.GetProperty("foldersCreated").GetInt32());
        }
        using (var doc = JsonDocument.Parse(CallNative("import/unified_execute", JsonSerializer.Serialize(new { fileBase64 = bwB64, importCiphers = true, importPasskeys = false, restoreFolders = true, skipDuplicates = true }))))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var d = doc.RootElement.GetProperty("data");
            Assert.Equal(1, d.GetProperty("imported").GetInt32());
            Assert.Equal(1, d.GetProperty("foldersCreated").GetInt32());
        }

        // 3. Recovery passphrase set + lock + recover with new password
        using (var doc = JsonDocument.Parse(CallNative("vault_access/set_passphrase", """{"passphrase":"my-long-secret-recovery-phrase-2026"}""")))
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());

        FnLock();
        Assert.Equal(0, FnIsUnlocked());

        using (var doc = JsonDocument.Parse(CallNative("vault_access/recover_passphrase", """{"passphrase":"my-long-secret-recovery-phrase-2026","newPassword":"New-Master-Password-456!"}""")))
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(1, FnIsUnlocked());

        // 4. Accounts list (empty in fresh vault) + pending sync flush (locked & unlocked)
        using (var doc = JsonDocument.Parse(CallNative("account/list")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(0, doc.RootElement.GetProperty("data").GetArrayLength());
        }

        using (var doc = JsonDocument.Parse(CallNative("sync/flush_pending")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var data = doc.RootElement.GetProperty("data");
            Assert.True(data.GetProperty("unlocked").GetBoolean());
            Assert.False(data.GetProperty("busy").GetBoolean());
            Assert.Equal(0, data.GetProperty("total").GetInt32());
        }

        FnLock();
        using (var doc = JsonDocument.Parse(CallNative("sync/flush_pending")))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            var data = doc.RootElement.GetProperty("data");
            Assert.False(data.GetProperty("unlocked").GetBoolean());
            Assert.Equal(0, data.GetProperty("total").GetInt32());
        }
    }

    // ───────────────────────── Unmanaged C ABI 生物识别桩回调 ─────────────────────────

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StubIsAvailable() => s_bioAvailable ? 1 : 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StubIsConfigured() => !string.IsNullOrEmpty(s_savedBioCiphertext) ? 1 : 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StubSetupKey() => 1;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte* StubEncrypt(byte* plainPtr)
    {
        var plain = Marshal.PtrToStringUTF8((nint)plainPtr) ?? "";
        var wrapped = "stub:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));
        return (byte*)Marshal.StringToCoTaskMemUTF8(wrapped);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte* StubDecrypt(byte* encPtr)
    {
        var enc = Marshal.PtrToStringUTF8((nint)encPtr) ?? "";
        if (!enc.StartsWith("stub:", StringComparison.Ordinal)) return null;
        var plain = Encoding.UTF8.GetString(Convert.FromBase64String(enc[5..]));
        return (byte*)Marshal.StringToCoTaskMemUTF8(plain);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void StubSaveEncrypted(byte* encPtr)
        => s_savedBioCiphertext = Marshal.PtrToStringUTF8((nint)encPtr);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte* StubGetEncrypted()
        => string.IsNullOrEmpty(s_savedBioCiphertext) ? null : (byte*)Marshal.StringToCoTaskMemUTF8(s_savedBioCiphertext);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void StubClearEncrypted() => s_savedBioCiphertext = null;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int StubAuthenticate(byte* titlePtr, byte* subtitlePtr) => s_bioAuthResult ? 1 : 0;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void StubFreeHostString(byte* ptr)
    {
        if (ptr is not null) Marshal.FreeCoTaskMem((nint)ptr);
    }
}
