using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Tama.Core.Interfaces;
using Tama.Services.Auth;
using Tama.Services.WebAuthn;

namespace Tama.Avalonia.Desktop.Platforms.NativePasskey;

/// <summary>
/// Windows 11 原生通行密钥插件的进程外 COM 服务器实现（<see cref="WebAuthnPluginNative.IPluginAuthenticator"/>）。
///
/// 完整调用链：
///   浏览器 / 桌面应用 → Windows WebAuthn Broker → COM 激活本类（已运行则直达，未运行则 -PluginActivated 拉起）
///   → 校验 Windows 请求签名 → 解码 CTAP2 请求 → Windows Hello 原生验证（WebAuthNPluginPerformUserVerification）
///   → 若保险库未解锁，利用刚通过的 Windows Hello 解开设备凭据（单次指纹，不弹两次窗）
///   → 调用 <see cref="NativePasskeyEngine"/> 生成/签名凭据 → 编码回传 CTAP2 CBOR。
/// </summary>
[ComVisible(true)]
internal sealed unsafe class TamaPluginAuthenticator : WebAuthnPluginNative.IPluginAuthenticator
{
    private static readonly ILogger Log = Serilog.Log.ForContext<TamaPluginAuthenticator>();

    private readonly IServiceProvider _rootServices;
    private readonly bool _isHeadlessPluginHost;
    private readonly Action _onActivity;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private Guid _activeTransactionId;
    private volatile bool _cancelRequested;

    public TamaPluginAuthenticator(IServiceProvider rootServices, bool isHeadlessPluginHost, Action onActivity)
    {
        _rootServices = rootServices;
        _isHeadlessPluginHost = isHeadlessPluginHost;
        _onActivity = onActivity;
    }

    public int MakeCredential(IntPtr requestPtr, IntPtr responsePtr)
    {
        _onActivity();
        if (requestPtr == IntPtr.Zero || responsePtr == IntPtr.Zero)
            return WebAuthnPluginNative.E_INVALIDARG;

        var response = (WebAuthnPluginNative.WEBAUTHN_PLUGIN_OPERATION_RESPONSE*)responsePtr;
        *response = default;

        if (!_operationGate.Wait(0))
            return WebAuthnPluginNative.ERROR_BUSY_HR;

        var unlockedTemporarily = false;
        IntPtr decodedPtr = IntPtr.Zero;
        try
        {
            var req = *(WebAuthnPluginNative.WEBAUTHN_PLUGIN_OPERATION_REQUEST*)requestPtr;
            _activeTransactionId = req.transactionId;
            _cancelRequested = false;

            if (req.requestType != WebAuthnPluginNative.WEBAUTHN_PLUGIN_REQUEST_TYPE_CTAP2_CBOR
                || req.cbEncodedRequest == 0
                || req.pbEncodedRequest == IntPtr.Zero)
            {
                return WebAuthnPluginNative.E_INVALIDARG;
            }

            // 1. 验签：确认请求确实来自 Windows WebAuthn Broker，拒绝第三方进程伪造 COM 调用
            var encodedReq = CopyBytes(req.pbEncodedRequest, req.cbEncodedRequest);
            var reqSig = CopyBytes(req.pbRequestSignature, req.cbRequestSignature);
            if (!VerifyOperationRequestSignature(encodedReq, reqSig))
            {
                Log.Warning("MakeCredential rejected: invalid Windows operation request signature");
                return WebAuthnPluginNative.E_ACCESSDENIED;
            }

            // 2. 解码 CTAP2 MakeCredential CBOR
            var decodeHr = WebAuthnPluginNative.WebAuthNDecodeMakeCredentialRequest(
                req.cbEncodedRequest, req.pbEncodedRequest, out decodedPtr);
            if (decodeHr != WebAuthnPluginNative.S_OK || decodedPtr == IntPtr.Zero)
            {
                Log.Warning("WebAuthNDecodeMakeCredentialRequest failed: 0x{Hr:X8}", decodeHr);
                return decodeHr == WebAuthnPluginNative.S_OK ? WebAuthnPluginNative.E_FAIL : decodeHr;
            }

            var decoded = *(WebAuthnPluginNative.WEBAUTHN_CTAPCBOR_MAKE_CREDENTIAL_REQUEST*)decodedPtr;
            var rpIdBytes = CopyBytes(decoded.pbRpId, decoded.cbRpId);
            var rpId = Encoding.UTF8.GetString(rpIdBytes);
            var rpName = rpId;
            if (decoded.pRpInformation != IntPtr.Zero)
            {
                var rpInfo = *(WebAuthnPluginNative.WEBAUTHN_RP_ENTITY_INFORMATION*)decoded.pRpInformation;
                var idStr = Marshal.PtrToStringUni(rpInfo.pwszId);
                var nameStr = Marshal.PtrToStringUni(rpInfo.pwszName);
                if (!string.IsNullOrWhiteSpace(idStr)) rpId = idStr;
                if (!string.IsNullOrWhiteSpace(nameStr)) rpName = nameStr;
            }

            byte[] userId = [];
            var userName = "user";
            var userDisplayName = "user";
            if (decoded.pUserInformation != IntPtr.Zero)
            {
                var userInfo = *(WebAuthnPluginNative.WEBAUTHN_USER_ENTITY_INFORMATION*)decoded.pUserInformation;
                userId = CopyBytes(userInfo.pbId, userInfo.cbId);
                userName = Marshal.PtrToStringUni(userInfo.pwszName) ?? userName;
                userDisplayName = Marshal.PtrToStringUni(userInfo.pwszDisplayName) ?? userName;
            }

            var clientDataHash = CopyBytes(decoded.pbClientDataHash, decoded.cbClientDataHash);
            var algorithms = ReadAlgorithms(decoded.WebAuthNCredentialParameters);
            var excludeIds = ReadCredentialList(decoded.CredentialList);

            // 3. Windows Hello 原生用户验证（绑定到发起方的浏览器窗口与 transactionId）
            var uvHr = PerformWindowsHelloUv(req.hWnd, req.transactionId, encodedReq, userName, $"在 Tama 中为 {rpId} 保存通行密钥");
            if (uvHr != WebAuthnPluginNative.S_OK)
                return uvHr;
            if (_cancelRequested)
                return WebAuthnPluginNative.NTE_USER_CANCELLED;

            // 4. 确保保险库已解锁（若锁着则利用刚刚通过的 Windows Hello 直接解开设备凭据）
            if (!EnsureVaultUnlocked(out unlockedTemporarily))
            {
                Log.Warning("MakeCredential failed: vault is locked and cannot be auto-unlocked with biometric credential");
                return WebAuthnPluginNative.NTE_PERM;
            }

            // 5. 生成并持久化通行密钥
            using var scope = _rootServices.CreateScope();
            var engine = scope.ServiceProvider.GetRequiredService<NativePasskeyEngine>();
            var makeReq = new NativeMakeCredentialRequest(
                rpIdBytes, rpId, rpName, userId, userName, userDisplayName, clientDataHash, algorithms, excludeIds);
            var result = engine.MakeCredentialAsync(makeReq).GetAwaiter().GetResult();

            // 6. 用 Windows API 编码 CTAP2 MakeCredential 响应（返回缓冲区本身为 CoTaskMemAlloc）
            var encodeHr = EncodeMakeCredentialResponse(result.AuthenticatorData, out var cbResp, out var pbResp);
            if (encodeHr != WebAuthnPluginNative.S_OK)
                return encodeHr;

            // 7. 把新创建的通行密钥元数据写入 Windows 系统缓存（支持后续浏览器自动填充）
            var cacheHr = WindowsNativePasskeyService.AddCredentialsToWindows([result.SyncItem]);
            if (cacheHr != WebAuthnPluginNative.S_OK)
                Log.Warning("AddCredentialsToWindows after MakeCredential returned 0x{Hr:X8}", cacheHr);

            response->cbEncodedResponse = cbResp;
            response->pbEncodedResponse = pbResp;
            return WebAuthnPluginNative.S_OK;
        }
        catch (NativePasskeyEngineException ex)
        {
            Log.Warning("MakeCredential engine error ({Code}): {Message}", ex.Code, ex.Message);
            return MapEngineError(ex.Code);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "MakeCredential unexpected error");
            return WebAuthnPluginNative.E_FAIL;
        }
        finally
        {
            if (decodedPtr != IntPtr.Zero)
                WebAuthnPluginNative.WebAuthNFreeDecodedMakeCredentialRequest(decodedPtr);
            if (unlockedTemporarily && _isHeadlessPluginHost)
                LockHeadlessVault();
            _activeTransactionId = Guid.Empty;
            _operationGate.Release();
            _onActivity();
        }
    }

    public int GetAssertion(IntPtr requestPtr, IntPtr responsePtr)
    {
        _onActivity();
        if (requestPtr == IntPtr.Zero || responsePtr == IntPtr.Zero)
            return WebAuthnPluginNative.E_INVALIDARG;

        var response = (WebAuthnPluginNative.WEBAUTHN_PLUGIN_OPERATION_RESPONSE*)responsePtr;
        *response = default;

        if (!_operationGate.Wait(0))
            return WebAuthnPluginNative.ERROR_BUSY_HR;

        var unlockedTemporarily = false;
        IntPtr decodedPtr = IntPtr.Zero;
        try
        {
            var req = *(WebAuthnPluginNative.WEBAUTHN_PLUGIN_OPERATION_REQUEST*)requestPtr;
            _activeTransactionId = req.transactionId;
            _cancelRequested = false;

            if (req.requestType != WebAuthnPluginNative.WEBAUTHN_PLUGIN_REQUEST_TYPE_CTAP2_CBOR
                || req.cbEncodedRequest == 0
                || req.pbEncodedRequest == IntPtr.Zero)
            {
                return WebAuthnPluginNative.E_INVALIDARG;
            }

            // 1. 验签
            var encodedReq = CopyBytes(req.pbEncodedRequest, req.cbEncodedRequest);
            var reqSig = CopyBytes(req.pbRequestSignature, req.cbRequestSignature);
            if (!VerifyOperationRequestSignature(encodedReq, reqSig))
            {
                Log.Warning("GetAssertion rejected: invalid Windows operation request signature");
                return WebAuthnPluginNative.E_ACCESSDENIED;
            }

            // 2. 解码 CTAP2 GetAssertion CBOR
            var decodeHr = WebAuthnPluginNative.WebAuthNDecodeGetAssertionRequest(
                req.cbEncodedRequest, req.pbEncodedRequest, out decodedPtr);
            if (decodeHr != WebAuthnPluginNative.S_OK || decodedPtr == IntPtr.Zero)
            {
                Log.Warning("WebAuthNDecodeGetAssertionRequest failed: 0x{Hr:X8}", decodeHr);
                return decodeHr == WebAuthnPluginNative.S_OK ? WebAuthnPluginNative.E_FAIL : decodeHr;
            }

            var decoded = *(WebAuthnPluginNative.WEBAUTHN_CTAPCBOR_GET_ASSERTION_REQUEST*)decodedPtr;
            var rpIdBytes = CopyBytes(decoded.pbRpId, decoded.cbRpId);
            var rpId = Marshal.PtrToStringUni(decoded.pwszRpId);
            if (string.IsNullOrWhiteSpace(rpId)) rpId = Encoding.UTF8.GetString(rpIdBytes);
            var clientDataHash = CopyBytes(decoded.pbClientDataHash, decoded.cbClientDataHash);
            var allowIds = ReadCredentialList(decoded.CredentialList);

            var assertReq = new NativeGetAssertionRequest(rpIdBytes, rpId, clientDataHash, allowIds);

            // 若保险库当前已解锁，先查出用户名给 Windows Hello 提示；没凭据则直接返回 NTE_NOT_FOUND
            var promptUserName = rpId;
            var authSession = _rootServices.GetRequiredService<IAuthSession>();
            if (authSession.IsUnlocked)
            {
                using var probeScope = _rootServices.CreateScope();
                var probeEngine = probeScope.ServiceProvider.GetRequiredService<NativePasskeyEngine>();
                var candidate = probeEngine.FindAssertionCandidateAsync(assertReq).GetAwaiter().GetResult();
                if (candidate is null)
                {
                    Log.Information("GetAssertion: no matching passkey in unlocked vault for {RpId}", rpId);
                    return WebAuthnPluginNative.NTE_NOT_FOUND;
                }
                if (!string.IsNullOrWhiteSpace(candidate.UserName))
                    promptUserName = candidate.UserName;
            }

            // 3. Windows Hello 原生用户验证
            var uvHr = PerformWindowsHelloUv(req.hWnd, req.transactionId, encodedReq, promptUserName, $"使用 Tama 通行密钥登录 {rpId}");
            if (uvHr != WebAuthnPluginNative.S_OK)
                return uvHr;
            if (_cancelRequested)
                return WebAuthnPluginNative.NTE_USER_CANCELLED;

            // 4. 确保保险库已解锁
            if (!EnsureVaultUnlocked(out unlockedTemporarily))
            {
                Log.Warning("GetAssertion failed: vault is locked and cannot be auto-unlocked with biometric credential");
                return WebAuthnPluginNative.NTE_PERM;
            }

            // 5. 生成断言签名
            using var scope = _rootServices.CreateScope();
            var engine = scope.ServiceProvider.GetRequiredService<NativePasskeyEngine>();
            var result = engine.GetAssertionAsync(assertReq).GetAwaiter().GetResult();

            // 6. 编码 CTAP2 GetAssertion 响应
            var encodeHr = EncodeGetAssertionResponse(result, out var cbResp, out var pbResp);
            if (encodeHr != WebAuthnPluginNative.S_OK)
                return encodeHr;

            response->cbEncodedResponse = cbResp;
            response->pbEncodedResponse = pbResp;
            return WebAuthnPluginNative.S_OK;
        }
        catch (NativePasskeyEngineException ex)
        {
            Log.Warning("GetAssertion engine error ({Code}): {Message}", ex.Code, ex.Message);
            return MapEngineError(ex.Code);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "GetAssertion unexpected error");
            return WebAuthnPluginNative.E_FAIL;
        }
        finally
        {
            if (decodedPtr != IntPtr.Zero)
                WebAuthnPluginNative.WebAuthNFreeDecodedGetAssertionRequest(decodedPtr);
            if (unlockedTemporarily && _isHeadlessPluginHost)
                LockHeadlessVault();
            _activeTransactionId = Guid.Empty;
            _operationGate.Release();
            _onActivity();
        }
    }

    public int CancelOperation(IntPtr requestPtr)
    {
        _onActivity();
        if (requestPtr == IntPtr.Zero)
            return WebAuthnPluginNative.E_INVALIDARG;

        var cancelReq = *(WebAuthnPluginNative.WEBAUTHN_PLUGIN_CANCEL_OPERATION_REQUEST*)requestPtr;
        if (_activeTransactionId == Guid.Empty || _activeTransactionId != cancelReq.transactionId)
            return WebAuthnPluginNative.NTE_NOT_FOUND;

        _cancelRequested = true;
        Log.Information("Native passkey operation cancelled by platform: {TxId}", cancelReq.transactionId);
        return WebAuthnPluginNative.S_OK;
    }

    public int GetLockStatus(out WebAuthnPluginNative.PLUGIN_LOCK_STATUS lockStatus)
    {
        _onActivity();
        var authSession = _rootServices.GetRequiredService<IAuthSession>();
        lockStatus = authSession.IsUnlocked
            ? WebAuthnPluginNative.PLUGIN_LOCK_STATUS.PluginUnlocked
            : WebAuthnPluginNative.PLUGIN_LOCK_STATUS.PluginLocked;
        return WebAuthnPluginNative.S_OK;
    }

    // ───────────────────────────── 内部辅助 ─────────────────────────────

    private static bool VerifyOperationRequestSignature(byte[] encodedRequest, byte[] requestSignature)
    {
        if (requestSignature.Length == 0) return false;

        var hr = WebAuthnPluginNative.WebAuthNPluginGetOperationSigningPublicKey(
            in WebAuthnPluginNative.TamaPluginClsid,
            out var cbKey,
            out var pbKey);
        if (hr != WebAuthnPluginNative.S_OK || pbKey == IntPtr.Zero || cbKey == 0)
        {
            Log.Warning("WebAuthNPluginGetOperationSigningPublicKey failed: 0x{Hr:X8}", hr);
            return false;
        }

        try
        {
            var pubKey = CopyBytes(pbKey, cbKey);
            return WebAuthnPluginNative.VerifyBcryptPublicKeySignature(encodedRequest, pubKey, requestSignature);
        }
        finally
        {
            WebAuthnPluginNative.WebAuthNPluginFreePublicKeyResponse(pbKey);
        }
    }

    private static int PerformWindowsHelloUv(
        IntPtr callerHwnd,
        Guid transactionId,
        byte[] encodedRequest,
        string userName,
        string displayHint)
    {
        IntPtr userPtr = IntPtr.Zero;
        IntPtr hintPtr = IntPtr.Zero;
        IntPtr uvRespPtr = IntPtr.Zero;
        IntPtr uvPubKeyPtr = IntPtr.Zero;
        try
        {
            userPtr = Marshal.StringToHGlobalUni(userName);
            hintPtr = Marshal.StringToHGlobalUni(displayHint);

            var txId = transactionId;
            var uvReq = new WebAuthnPluginNative.WEBAUTHN_PLUGIN_USER_VERIFICATION_REQUEST
            {
                hwnd = callerHwnd,
                rguidTransactionId = new IntPtr(&txId),
                pwszUsername = userPtr,
                pwszDisplayHint = hintPtr,
            };

            var hr = WebAuthnPluginNative.WebAuthNPluginPerformUserVerification(in uvReq, out var cbResp, out uvRespPtr);
            if (hr != WebAuthnPluginNative.S_OK)
            {
                Log.Information("WebAuthNPluginPerformUserVerification ended with 0x{Hr:X8}", hr);
                return hr;
            }

            // 校验 UV 响应签名（若系统返回了签名与公钥，确认确实是本机 Windows Hello 签出的）
            if (uvRespPtr != IntPtr.Zero && cbResp > 0)
            {
                var pkHr = WebAuthnPluginNative.WebAuthNPluginGetUserVerificationPublicKey(
                    in WebAuthnPluginNative.TamaPluginClsid,
                    out var cbPubKey,
                    out uvPubKeyPtr);
                if (pkHr == WebAuthnPluginNative.S_OK && uvPubKeyPtr != IntPtr.Zero && cbPubKey > 0)
                {
                    var uvSig = CopyBytes(uvRespPtr, cbResp);
                    var uvPubKey = CopyBytes(uvPubKeyPtr, cbPubKey);
                    if (!WebAuthnPluginNative.VerifyBcryptPublicKeySignature(encodedRequest, uvPubKey, uvSig))
                    {
                        Log.Warning("Windows Hello UV signature verification failed");
                        return WebAuthnPluginNative.E_ACCESSDENIED;
                    }
                }
            }

            return WebAuthnPluginNative.S_OK;
        }
        finally
        {
            if (uvRespPtr != IntPtr.Zero) WebAuthnPluginNative.WebAuthNPluginFreeUserVerificationResponse(uvRespPtr);
            if (uvPubKeyPtr != IntPtr.Zero) WebAuthnPluginNative.WebAuthNPluginFreePublicKeyResponse(uvPubKeyPtr);
            if (userPtr != IntPtr.Zero) Marshal.FreeHGlobal(userPtr);
            if (hintPtr != IntPtr.Zero) Marshal.FreeHGlobal(hintPtr);
        }
    }

    private bool EnsureVaultUnlocked(out bool unlockedTemporarily)
    {
        unlockedTemporarily = false;
        var authSession = _rootServices.GetRequiredService<IAuthSession>();
        if (authSession.IsUnlocked) return true;

        using var scope = _rootServices.CreateScope();
        var vaultAccess = scope.ServiceProvider.GetRequiredService<VaultAccessService>();
        var ok = vaultAccess.UnlockWithVerifiedBiometricAsync().GetAwaiter().GetResult();
        if (ok) unlockedTemporarily = true;
        return ok;
    }

    private void LockHeadlessVault()
    {
        try
        {
            _rootServices.GetRequiredService<IAuthSession>().Lock();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Failed to lock headless vault after passkey operation");
        }
    }

    private static int EncodeMakeCredentialResponse(byte[] authData, out uint cbResp, out IntPtr pbResp)
    {
        cbResp = 0;
        pbResp = IntPtr.Zero;

        var formatPtr = Marshal.StringToHGlobalUni("none");
        try
        {
            fixed (byte* pAuthData = authData)
            {
                var attestation = new WebAuthnPluginNative.WEBAUTHN_CREDENTIAL_ATTESTATION
                {
                    dwVersion = WebAuthnPluginNative.WEBAUTHN_CREDENTIAL_ATTESTATION_CURRENT_VERSION,
                    pwszFormatType = formatPtr,
                    cbAuthenticatorData = (uint)authData.Length,
                    pbAuthenticatorData = new IntPtr(pAuthData),
                    cbAttestation = 0,
                    pbAttestation = IntPtr.Zero,
                    dwUsedTransport = WebAuthnPluginNative.WEBAUTHN_CTAP_TRANSPORT_INTERNAL,
                    bResidentKey = 1,
                    dwTransports = WebAuthnPluginNative.WEBAUTHN_CTAP_TRANSPORT_INTERNAL,
                };

                var hr = WebAuthnPluginNative.WebAuthNEncodeMakeCredentialResponse(in attestation, out cbResp, out pbResp);
                if (hr != WebAuthnPluginNative.S_OK)
                    Log.Warning("WebAuthNEncodeMakeCredentialResponse failed: 0x{Hr:X8}", hr);
                return hr;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(formatPtr);
        }
    }

    private static int EncodeGetAssertionResponse(NativeGetAssertionResult result, out uint cbResp, out IntPtr pbResp)
    {
        cbResp = 0;
        pbResp = IntPtr.Zero;

        var credTypePtr = Marshal.StringToHGlobalUni("public-key");
        try
        {
            fixed (byte* pAuthData = result.AuthenticatorData)
            fixed (byte* pSig = result.Signature)
            fixed (byte* pCredId = result.CredentialId)
            fixed (byte* pUserId = result.UserId)
            {
                var userInfo = new WebAuthnPluginNative.WEBAUTHN_USER_ENTITY_INFORMATION
                {
                    dwVersion = WebAuthnPluginNative.WEBAUTHN_USER_ENTITY_INFORMATION_CURRENT_VERSION,
                    cbId = (uint)result.UserId.Length,
                    pbId = new IntPtr(pUserId),
                };

                var assertion = new WebAuthnPluginNative.WEBAUTHN_ASSERTION
                {
                    dwVersion = WebAuthnPluginNative.WEBAUTHN_ASSERTION_CURRENT_VERSION,
                    cbAuthenticatorData = (uint)result.AuthenticatorData.Length,
                    pbAuthenticatorData = new IntPtr(pAuthData),
                    cbSignature = (uint)result.Signature.Length,
                    pbSignature = new IntPtr(pSig),
                    Credential = new WebAuthnPluginNative.WEBAUTHN_CREDENTIAL
                    {
                        dwVersion = WebAuthnPluginNative.WEBAUTHN_CREDENTIAL_CURRENT_VERSION,
                        cbId = (uint)result.CredentialId.Length,
                        pbId = new IntPtr(pCredId),
                        pwszCredentialType = credTypePtr,
                    },
                    cbUserId = (uint)result.UserId.Length,
                    pbUserId = new IntPtr(pUserId),
                    dwUsedTransport = WebAuthnPluginNative.WEBAUTHN_CTAP_TRANSPORT_INTERNAL,
                };

                var ctapResp = new WebAuthnPluginNative.WEBAUTHN_CTAPCBOR_GET_ASSERTION_RESPONSE
                {
                    WebAuthNAssertion = assertion,
                    pUserInformation = new IntPtr(&userInfo),
                    dwNumberOfCredentials = 1,
                };

                var hr = WebAuthnPluginNative.WebAuthNEncodeGetAssertionResponse(in ctapResp, out cbResp, out pbResp);
                if (hr != WebAuthnPluginNative.S_OK)
                    Log.Warning("WebAuthNEncodeGetAssertionResponse failed: 0x{Hr:X8}", hr);
                return hr;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(credTypePtr);
        }
    }

    private static List<int> ReadAlgorithms(WebAuthnPluginNative.WEBAUTHN_COSE_CREDENTIAL_PARAMETERS list)
    {
        var result = new List<int>((int)list.cCredentialParameters);
        if (list.cCredentialParameters == 0 || list.pCredentialParameters == IntPtr.Zero)
            return result;

        var items = (WebAuthnPluginNative.WEBAUTHN_COSE_CREDENTIAL_PARAMETER*)list.pCredentialParameters;
        for (uint i = 0; i < list.cCredentialParameters; i++)
            result.Add(items[i].lAlg);
        return result;
    }

    private static List<byte[]> ReadCredentialList(WebAuthnPluginNative.WEBAUTHN_CREDENTIAL_LIST list)
    {
        var result = new List<byte[]>((int)list.cCredentials);
        if (list.cCredentials == 0 || list.ppCredentials == IntPtr.Zero)
            return result;

        var ptrs = (WebAuthnPluginNative.WEBAUTHN_CREDENTIAL_EX**)list.ppCredentials;
        for (uint i = 0; i < list.cCredentials; i++)
        {
            if (ptrs[i] == null || ptrs[i]->cbId == 0 || ptrs[i]->pbId == IntPtr.Zero) continue;
            result.Add(CopyBytes(ptrs[i]->pbId, ptrs[i]->cbId));
        }
        return result;
    }

    private static byte[] CopyBytes(IntPtr ptr, uint count)
    {
        if (ptr == IntPtr.Zero || count == 0) return [];
        var bytes = new byte[count];
        Marshal.Copy(ptr, bytes, 0, (int)count);
        return bytes;
    }

    private static int MapEngineError(NativePasskeyErrorCode code) => code switch
    {
        NativePasskeyErrorCode.InvalidParameter => WebAuthnPluginNative.NTE_INVALID_PARAMETER,
        NativePasskeyErrorCode.UnsupportedAlgorithm => WebAuthnPluginNative.NTE_NOT_SUPPORTED,
        NativePasskeyErrorCode.CredentialExists => WebAuthnPluginNative.NTE_EXISTS,
        NativePasskeyErrorCode.CredentialNotFound => WebAuthnPluginNative.NTE_NOT_FOUND,
        _ => WebAuthnPluginNative.E_FAIL,
    };
}

[ComVisible(true)]
internal sealed class TamaPluginClassFactory : WebAuthnPluginNative.IClassFactory
{
    private readonly TamaPluginAuthenticator _instance;

    public TamaPluginClassFactory(TamaPluginAuthenticator instance) => _instance = instance;

    public int CreateInstance(IntPtr pUnkOuter, in Guid riid, out IntPtr ppvObject)
    {
        ppvObject = IntPtr.Zero;
        if (pUnkOuter != IntPtr.Zero)
            return WebAuthnPluginNative.CLASS_E_NOAGGREGATION;

        if (riid == WebAuthnPluginNative.IidIPluginAuthenticator)
        {
            ppvObject = Marshal.GetComInterfaceForObject<TamaPluginAuthenticator, WebAuthnPluginNative.IPluginAuthenticator>(_instance);
            return WebAuthnPluginNative.S_OK;
        }

        if (riid == WebAuthnPluginNative.IidIUnknown)
        {
            ppvObject = Marshal.GetIUnknownForObject(_instance);
            return WebAuthnPluginNative.S_OK;
        }

        return WebAuthnPluginNative.E_NOINTERFACE;
    }

    public int LockServer(bool fLock) => WebAuthnPluginNative.S_OK;
}

/// <summary>
/// 托管 COM ClassFactory 的专用 MTA 宿主线程：
///   · 正常交互启动时：在后台注册，使 Windows 优先把 Passkey 请求路由到已打开且已解锁的 Tama；
///   · -PluginActivated 无头启动时：阻塞主线程等待 COM 请求，空闲超时后自动干净退出。
/// </summary>
public sealed class WindowsPasskeyComHost : IDisposable
{
    private static readonly ILogger Log = Serilog.Log.ForContext<WindowsPasskeyComHost>();

    private readonly IServiceProvider _rootServices;
    private readonly bool _isHeadless;
    private readonly ManualResetEventSlim _shutdown = new(false);
    private readonly ManualResetEventSlim _started = new(false);
    private Thread? _comThread;
    private long _lastActivityUtcTicks = DateTime.UtcNow.Ticks;
    private int _activityCount;
    private bool _disposed;

    public WindowsPasskeyComHost(IServiceProvider rootServices, bool isHeadless)
    {
        _rootServices = rootServices;
        _isHeadless = isHeadless;
    }

    public bool IsRegistered { get; private set; }

    public void Start()
    {
        if (!WebAuthnPluginNative.IsPluginApiAvailable()) return;
        if (!WebAuthnPluginNative.HasPackageIdentity(out var pfn))
        {
            Log.Debug("WindowsPasskeyComHost skipped: no Package Identity");
            return;
        }

        _comThread = new Thread(ComThreadMain)
        {
            Name = "Tama.WebAuthnPlugin.COM",
            IsBackground = !_isHeadless,
        };
        _comThread.SetApartmentState(ApartmentState.MTA);
        _comThread.Start();
        _started.Wait(TimeSpan.FromSeconds(5));
        Log.Information("WindowsPasskeyComHost started (registered={Registered}, headless={Headless}, pkg={Package})",
            IsRegistered, _isHeadless, pfn);
    }

    /// <summary>无头模式（-PluginActivated）主循环：等至少处理完一次操作后空闲 20 秒，或启动后 60 秒无调用时退出。</summary>
    public void WaitUntilIdle()
    {
        if (!IsRegistered) return;

        while (!_shutdown.IsSet)
        {
            Thread.Sleep(500);
            var idle = DateTime.UtcNow - new DateTime(Interlocked.Read(ref _lastActivityUtcTicks), DateTimeKind.Utc);
            var timeout = Volatile.Read(ref _activityCount) > 0
                ? TimeSpan.FromSeconds(20)
                : TimeSpan.FromSeconds(60);
            if (idle >= timeout)
            {
                Log.Information("Headless WindowsPasskeyComHost idle for {Seconds:F0}s; shutting down cleanly", idle.TotalSeconds);
                break;
            }
        }
    }

    private void ComThreadMain()
    {
        uint cookie = 0;
        var comInitialized = false;
        try
        {
            var initHr = WebAuthnPluginNative.CoInitializeEx(IntPtr.Zero, WebAuthnPluginNative.COINIT_MULTITHREADED);
            if (initHr < 0)
            {
                Log.Warning("CoInitializeEx(MTA) failed: 0x{Hr:X8}", initHr);
                return;
            }
            comInitialized = true;

            var authenticator = new TamaPluginAuthenticator(_rootServices, _isHeadless, RecordActivity);
            var factory = new TamaPluginClassFactory(authenticator);
            var hr = WebAuthnPluginNative.CoRegisterClassObject(
                in WebAuthnPluginNative.TamaPluginClsid,
                factory,
                WebAuthnPluginNative.CLSCTX_LOCAL_SERVER,
                WebAuthnPluginNative.REGCLS_MULTIPLEUSE,
                out cookie);

            if (hr != WebAuthnPluginNative.S_OK)
            {
                Log.Warning("CoRegisterClassObject failed: 0x{Hr:X8}", hr);
                return;
            }

            IsRegistered = true;
            _started.Set();
            _shutdown.Wait();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "WindowsPasskeyComHost thread crashed");
        }
        finally
        {
            _started.Set();
            if (cookie != 0)
                _ = WebAuthnPluginNative.CoRevokeClassObject(cookie);
            if (comInitialized)
                WebAuthnPluginNative.CoUninitialize();
        }
    }

    private void RecordActivity()
    {
        Interlocked.Exchange(ref _lastActivityUtcTicks, DateTime.UtcNow.Ticks);
        Interlocked.Increment(ref _activityCount);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _shutdown.Set();
        try { _comThread?.Join(TimeSpan.FromSeconds(2)); } catch { /* 退出路径不抛 */ }
        _shutdown.Dispose();
        _started.Dispose();
    }
}
