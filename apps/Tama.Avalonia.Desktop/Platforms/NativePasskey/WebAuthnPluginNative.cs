using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Tama.Avalonia.Desktop.Platforms.NativePasskey;

/// <summary>
/// Windows 11 原生通行密钥插件 API（webauthnplugin.h / pluginauthenticator.idl / webauthn.h）的 Win32 互操作定义。
/// 全部结构体按 Windows SDK 10.0.28000.0 的 x64 ABI 逐字段对齐。
/// </summary>
internal static unsafe class WebAuthnPluginNative
{
    /// <summary>Tama 通行密钥 COM Server 的固定 CLSID（必须与 AppxManifest.xml 中 com:Class Id 一致）。</summary>
    public static readonly Guid TamaPluginClsid = new("c8a7f5d2-4e1b-4c89-9a3f-2b6e8d1c4f0a");

    public static readonly Guid IidIUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid IidIPluginAuthenticator = new("d26bcf6f-b54c-43ff-9f06-d5bf148625f7");

    // 常用 HRESULT / NTE 状态码（与 webauthn.h WebAuthNGetErrorName 映射表一致）
    public const int S_OK = 0;
    public const int E_FAIL = unchecked((int)0x80004005);
    public const int E_INVALIDARG = unchecked((int)0x80070057);
    public const int E_ACCESSDENIED = unchecked((int)0x80070005);
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
    public const int CLASS_E_NOAGGREGATION = unchecked((int)0x80040110);
    public const int ERROR_BUSY_HR = unchecked((int)0x800700AA);
    public const int ERROR_FILE_NOT_FOUND_HR = unchecked((int)0x80070002);
    public const int NTE_EXISTS = unchecked((int)0x8009000F);
    public const int NTE_NOT_FOUND = unchecked((int)0x80090011);
    public const int NTE_NOT_SUPPORTED = unchecked((int)0x80090029);
    public const int NTE_INVALID_PARAMETER = unchecked((int)0x80090027);
    public const int NTE_USER_CANCELLED = unchecked((int)0x80090036);
    public const int NTE_PERM = unchecked((int)0x80090010);

    public const uint WEBAUTHN_RP_ENTITY_INFORMATION_CURRENT_VERSION = 1;
    public const uint WEBAUTHN_USER_ENTITY_INFORMATION_CURRENT_VERSION = 1;
    public const uint WEBAUTHN_CREDENTIAL_CURRENT_VERSION = 1;
    public const uint WEBAUTHN_CREDENTIAL_ATTESTATION_CURRENT_VERSION = 8;
    public const uint WEBAUTHN_ASSERTION_CURRENT_VERSION = 6;
    public const uint WEBAUTHN_CTAP_TRANSPORT_INTERNAL = 0x00000010;
    public const uint WEBAUTHN_PLUGIN_REQUEST_TYPE_CTAP2_CBOR = 0x01;

    public const uint CLSCTX_LOCAL_SERVER = 0x4;
    public const uint REGCLS_MULTIPLEUSE = 1;
    public const uint COINIT_MULTITHREADED = 0x0;

    private const uint BCRYPT_RSAPUBLIC_MAGIC = 0x31415352; // "RSA1"
    private const uint BCRYPT_PAD_PSS = 0x00000008;
    private const int APPMODEL_ERROR_NO_PACKAGE = 15700;

    public enum AUTHENTICATOR_STATE : uint
    {
        Disabled = 0,
        Enabled = 1,
    }

    public enum PLUGIN_LOCK_STATUS : uint
    {
        PluginLocked = 0,
        PluginUnlocked = 1,
    }

    // ───────────────────────────── COM 接口 ─────────────────────────────

    [ComImport]
    [Guid("d26bcf6f-b54c-43ff-9f06-d5bf148625f7")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPluginAuthenticator
    {
        [PreserveSig]
        int MakeCredential(IntPtr request, IntPtr response);

        [PreserveSig]
        int GetAssertion(IntPtr request, IntPtr response);

        [PreserveSig]
        int CancelOperation(IntPtr request);

        [PreserveSig]
        int GetLockStatus(out PLUGIN_LOCK_STATUS lockStatus);
    }

    [ComImport]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IClassFactory
    {
        [PreserveSig]
        int CreateInstance(IntPtr pUnkOuter, in Guid riid, out IntPtr ppvObject);

        [PreserveSig]
        int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
    }

    // ───────────────────────────── pluginauthenticator.h 结构体 ─────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_PLUGIN_OPERATION_REQUEST
    {
        public IntPtr hWnd;
        public Guid transactionId;
        public uint cbRequestSignature;
        public IntPtr pbRequestSignature;
        public uint requestType;
        public uint cbEncodedRequest;
        public IntPtr pbEncodedRequest;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_PLUGIN_OPERATION_RESPONSE
    {
        public uint cbEncodedResponse;
        public IntPtr pbEncodedResponse;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_PLUGIN_CANCEL_OPERATION_REQUEST
    {
        public Guid transactionId;
        public uint cbRequestSignature;
        public IntPtr pbRequestSignature;
    }

    // ───────────────────────────── webauthnplugin.h 结构体 ─────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_PLUGIN_ADD_AUTHENTICATOR_OPTIONS
    {
        public IntPtr pwszAuthenticatorName;
        public IntPtr rclsid; // const CLSID*
        public IntPtr pwszPluginRpId;
        public IntPtr pwszLightThemeLogoSvg;
        public IntPtr pwszDarkThemeLogoSvg;
        public uint cbAuthenticatorInfo;
        public IntPtr pbAuthenticatorInfo;
        public uint cSupportedRpIds;
        public IntPtr ppwszSupportedRpIds;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_PLUGIN_ADD_AUTHENTICATOR_RESPONSE
    {
        public uint cbOpSignPubKey;
        public IntPtr pbOpSignPubKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_PLUGIN_UPDATE_AUTHENTICATOR_DETAILS
    {
        public IntPtr pwszAuthenticatorName;
        public IntPtr rclsid;    // const CLSID*
        public IntPtr rclsidNew; // const CLSID*
        public IntPtr pwszLightThemeLogoSvg;
        public IntPtr pwszDarkThemeLogoSvg;
        public uint cbAuthenticatorInfo;
        public IntPtr pbAuthenticatorInfo;
        public uint cSupportedRpIds;
        public IntPtr ppwszSupportedRpIds;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_PLUGIN_CREDENTIAL_DETAILS
    {
        public uint cbCredentialId;
        public IntPtr pbCredentialId;
        public IntPtr pwszRpId;
        public IntPtr pwszRpName;
        public uint cbUserId;
        public IntPtr pbUserId;
        public IntPtr pwszUserName;
        public IntPtr pwszUserDisplayName;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_PLUGIN_USER_VERIFICATION_REQUEST
    {
        public IntPtr hwnd;
        public IntPtr rguidTransactionId; // const GUID*
        public IntPtr pwszUsername;
        public IntPtr pwszDisplayHint;
    }

    // ───────────────────────────── webauthn.h 基础结构体 ─────────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_RP_ENTITY_INFORMATION
    {
        public uint dwVersion;
        public IntPtr pwszId;
        public IntPtr pwszName;
        public IntPtr pwszIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_USER_ENTITY_INFORMATION
    {
        public uint dwVersion;
        public uint cbId;
        public IntPtr pbId;
        public IntPtr pwszName;
        public IntPtr pwszIcon;
        public IntPtr pwszDisplayName;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_COSE_CREDENTIAL_PARAMETER
    {
        public uint dwVersion;
        public IntPtr pwszCredentialType;
        public int lAlg;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_COSE_CREDENTIAL_PARAMETERS
    {
        public uint cCredentialParameters;
        public IntPtr pCredentialParameters;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_CREDENTIAL
    {
        public uint dwVersion;
        public uint cbId;
        public IntPtr pbId;
        public IntPtr pwszCredentialType;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_CREDENTIAL_EX
    {
        public uint dwVersion;
        public uint cbId;
        public IntPtr pbId;
        public IntPtr pwszCredentialType;
        public uint dwTransports;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_CREDENTIAL_LIST
    {
        public uint cCredentials;
        public IntPtr ppCredentials; // WEBAUTHN_CREDENTIAL_EX**
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_EXTENSIONS
    {
        public uint cExtensions;
        public IntPtr pExtensions;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_CTAPCBOR_MAKE_CREDENTIAL_REQUEST
    {
        public uint dwVersion;
        public uint cbRpId;
        public IntPtr pbRpId;
        public uint cbClientDataHash;
        public IntPtr pbClientDataHash;
        public IntPtr pRpInformation;
        public IntPtr pUserInformation;
        public WEBAUTHN_COSE_CREDENTIAL_PARAMETERS WebAuthNCredentialParameters;
        public WEBAUTHN_CREDENTIAL_LIST CredentialList;
        public uint cbCborExtensionsMap;
        public IntPtr pbCborExtensionsMap;
        public IntPtr pAuthenticatorOptions;
        public int fEmptyPinAuth;
        public uint cbPinAuth;
        public IntPtr pbPinAuth;
        public int lHmacSecretExt;
        public IntPtr pHmacSecretMcExtension;
        public int lPrfExt;
        public uint cbHmacSecretSaltValues;
        public IntPtr pbHmacSecretSaltValues;
        public uint dwCredProtect;
        public uint dwPinProtocol;
        public uint dwEnterpriseAttestation;
        public uint cbCredBlobExt;
        public IntPtr pbCredBlobExt;
        public int lLargeBlobKeyExt;
        public uint dwLargeBlobSupport;
        public int lMinPinLengthExt;
        public uint cbJsonExt;
        public IntPtr pbJsonExt;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_CTAPCBOR_GET_ASSERTION_REQUEST
    {
        public uint dwVersion;
        public IntPtr pwszRpId;
        public uint cbRpId;
        public IntPtr pbRpId;
        public uint cbClientDataHash;
        public IntPtr pbClientDataHash;
        public WEBAUTHN_CREDENTIAL_LIST CredentialList;
        public uint cbCborExtensionsMap;
        public IntPtr pbCborExtensionsMap;
        public IntPtr pAuthenticatorOptions;
        public int fEmptyPinAuth;
        public uint cbPinAuth;
        public IntPtr pbPinAuth;
        public IntPtr pHmacSaltExtension;
        public uint cbHmacSecretSaltValues;
        public IntPtr pbHmacSecretSaltValues;
        public uint dwPinProtocol;
        public int lCredBlobExt;
        public int lLargeBlobKeyExt;
        public uint dwCredLargeBlobOperation;
        public uint cbCredLargeBlobCompressed;
        public IntPtr pbCredLargeBlobCompressed;
        public uint dwCredLargeBlobOriginalSize;
        public uint cbJsonExt;
        public IntPtr pbJsonExt;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_CREDENTIAL_ATTESTATION
    {
        public uint dwVersion;
        public IntPtr pwszFormatType;
        public uint cbAuthenticatorData;
        public IntPtr pbAuthenticatorData;
        public uint cbAttestation;
        public IntPtr pbAttestation;
        public uint dwAttestationDecodeType;
        public IntPtr pvAttestationDecode;
        public uint cbAttestationObject;
        public IntPtr pbAttestationObject;
        public uint cbCredentialId;
        public IntPtr pbCredentialId;
        // v2
        public WEBAUTHN_EXTENSIONS Extensions;
        // v3
        public uint dwUsedTransport;
        // v4
        public int bEpAtt;
        public int bLargeBlobSupported;
        public int bResidentKey;
        // v5
        public int bPrfEnabled;
        // v6
        public uint cbUnsignedExtensionOutputs;
        public IntPtr pbUnsignedExtensionOutputs;
        // v7
        public IntPtr pHmacSecret;
        public int bThirdPartyPayment;
        // v8
        public uint dwTransports;
        public uint cbClientDataJSON;
        public IntPtr pbClientDataJSON;
        public uint cbRegistrationResponseJSON;
        public IntPtr pbRegistrationResponseJSON;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_ASSERTION
    {
        public uint dwVersion;
        public uint cbAuthenticatorData;
        public IntPtr pbAuthenticatorData;
        public uint cbSignature;
        public IntPtr pbSignature;
        public WEBAUTHN_CREDENTIAL Credential;
        public uint cbUserId;
        public IntPtr pbUserId;
        // v2
        public WEBAUTHN_EXTENSIONS Extensions;
        public uint cbCredLargeBlob;
        public IntPtr pbCredLargeBlob;
        public uint dwCredLargeBlobStatus;
        // v3
        public IntPtr pHmacSecret;
        // v4
        public uint dwUsedTransport;
        // v5
        public uint cbUnsignedExtensionOutputs;
        public IntPtr pbUnsignedExtensionOutputs;
        // v6
        public uint cbClientDataJSON;
        public IntPtr pbClientDataJSON;
        public uint cbAuthenticationResponseJSON;
        public IntPtr pbAuthenticationResponseJSON;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WEBAUTHN_CTAPCBOR_GET_ASSERTION_RESPONSE
    {
        public WEBAUTHN_ASSERTION WebAuthNAssertion;
        public IntPtr pUserInformation;
        public uint dwNumberOfCredentials;
        public int lUserSelected;
        public uint cbLargeBlobKey;
        public IntPtr pbLargeBlobKey;
        public uint cbUnsignedExtensionOutputs;
        public IntPtr pbUnsignedExtensionOutputs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BCRYPT_PSS_PADDING_INFO
    {
        public IntPtr pszAlgId;
        public uint cbSalt;
    }

    // ───────────────────────────── webauthn.dll 导出 ─────────────────────────────

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNPluginGetAuthenticatorState(
        in Guid rclsid,
        out AUTHENTICATOR_STATE pluginAuthenticatorState);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNPluginAddAuthenticator(
        in WEBAUTHN_PLUGIN_ADD_AUTHENTICATOR_OPTIONS pPluginAddAuthenticatorOptions,
        out IntPtr ppPluginAddAuthenticatorResponse);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern void WebAuthNPluginFreeAddAuthenticatorResponse(
        IntPtr pPluginAddAuthenticatorResponse);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNPluginUpdateAuthenticatorDetails(
        in WEBAUTHN_PLUGIN_UPDATE_AUTHENTICATOR_DETAILS pPluginUpdateAuthenticatorDetails);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNPluginRemoveAuthenticator(
        in Guid rclsid);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNPluginAuthenticatorAddCredentials(
        in Guid rclsid,
        uint cCredentialDetails,
        IntPtr pCredentialDetails);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNPluginAuthenticatorRemoveAllCredentials(
        in Guid rclsid);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNPluginAuthenticatorGetAllCredentials(
        in Guid rclsid,
        out uint pcCredentialDetails,
        out IntPtr ppCredentialDetailsArray);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern void WebAuthNPluginAuthenticatorFreeCredentialDetailsArray(
        uint cCredentialDetails,
        IntPtr pCredentialDetailsArray);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNPluginPerformUserVerification(
        in WEBAUTHN_PLUGIN_USER_VERIFICATION_REQUEST pPluginUserVerification,
        out uint pcbResponse,
        out IntPtr ppbResponse);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern void WebAuthNPluginFreeUserVerificationResponse(
        IntPtr ppbResponse);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNPluginGetOperationSigningPublicKey(
        in Guid rclsid,
        out uint pcbOpSignPubKey,
        out IntPtr ppbOpSignPubKey);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNPluginGetUserVerificationPublicKey(
        in Guid rclsid,
        out uint pcbPublicKey,
        out IntPtr ppbPublicKey);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern void WebAuthNPluginFreePublicKeyResponse(
        IntPtr pbOpSignPubKey);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNDecodeMakeCredentialRequest(
        uint cbEncoded,
        IntPtr pbEncoded,
        out IntPtr ppMakeCredentialRequest);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern void WebAuthNFreeDecodedMakeCredentialRequest(
        IntPtr pMakeCredentialRequest);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNEncodeMakeCredentialResponse(
        in WEBAUTHN_CREDENTIAL_ATTESTATION pCredentialAttestation,
        out uint pcbResp,
        out IntPtr ppbResp);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNDecodeGetAssertionRequest(
        uint cbEncoded,
        IntPtr pbEncoded,
        out IntPtr ppGetAssertionRequest);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern void WebAuthNFreeDecodedGetAssertionRequest(
        IntPtr pGetAssertionRequest);

    [DllImport("webauthn.dll", ExactSpelling = true)]
    public static extern int WebAuthNEncodeGetAssertionResponse(
        in WEBAUTHN_CTAPCBOR_GET_ASSERTION_RESPONSE pGetAssertionResponse,
        out uint pcbResp,
        out IntPtr ppbResp);

    // ───────────────────────────── COM / Package / NCrypt 导出 ─────────────────────────────

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CoRegisterClassObject(
        in Guid rclsid,
        [MarshalAs(UnmanagedType.IUnknown)] object pUnk,
        uint dwClsContext,
        uint flags,
        out uint lpdwRegister);

    [DllImport("ole32.dll", ExactSpelling = true)]
    public static extern int CoRevokeClassObject(uint dwRegister);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref uint packageFullNameLength, char* packageFullName);

    [DllImport("ncrypt.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int NCryptOpenStorageProvider(
        out IntPtr phProvider,
        string? pszProviderName,
        uint dwFlags);

    [DllImport("ncrypt.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int NCryptImportKey(
        IntPtr hProvider,
        IntPtr hImportKey,
        string pszBlobType,
        IntPtr pParameterList,
        out IntPtr phKey,
        byte* pbData,
        uint cbData,
        uint dwFlags);

    [DllImport("ncrypt.dll", ExactSpelling = true)]
    private static extern int NCryptVerifySignature(
        IntPtr hKey,
        IntPtr pPaddingInfo,
        byte* pbHashValue,
        uint cbHashValue,
        byte* pbSignature,
        uint cbSignature,
        uint dwFlags);

    [DllImport("ncrypt.dll", ExactSpelling = true)]
    private static extern int NCryptFreeObject(IntPtr hObject);

    // ───────────────────────────── 运行时探测与验签辅助 ─────────────────────────────

    /// <summary>检测当前 Windows 的 webauthn.dll 是否导出正式版插件 API（Win11 24H2 26100.6725+）。</summary>
    public static bool IsPluginApiAvailable()
    {
        if (!OperatingSystem.IsWindows()) return false;
        if (!NativeLibrary.TryLoad("webauthn.dll", out var lib)) return false;
        try
        {
            return NativeLibrary.TryGetExport(lib, "WebAuthNPluginAddAuthenticator", out _)
                   && NativeLibrary.TryGetExport(lib, "WebAuthNDecodeMakeCredentialRequest", out _)
                   && NativeLibrary.TryGetExport(lib, "WebAuthNEncodeGetAssertionResponse", out _);
        }
        finally
        {
            NativeLibrary.Free(lib);
        }
    }

    /// <summary>检测当前进程是否具有 MSIX / Sparse Package 身份。</summary>
    public static bool HasPackageIdentity(out string? packageFullName)
    {
        packageFullName = null;
        if (!OperatingSystem.IsWindows()) return false;

        uint length = 0;
        var rc = GetCurrentPackageFullName(ref length, null);
        if (rc == APPMODEL_ERROR_NO_PACKAGE || length == 0)
            return false;

        var buf = stackalloc char[(int)length];
        rc = GetCurrentPackageFullName(ref length, buf);
        if (rc != 0) return false;

        packageFullName = new string(buf, 0, Math.Max(0, (int)length - 1));
        return true;
    }

    /// <summary>
    /// 使用 Windows 提供的 BCRYPT_PUBLIC_KEY_BLOB 验证请求或 UV 签名（SHA-256；RSA 走 PSS salt=32，ECC 直接验证）。
    /// 与微软官方 Contoso Passkey Manager 的 VerifySignatureHelper 保持完全一致。
    /// </summary>
    public static bool VerifyBcryptPublicKeySignature(
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> publicKeyBlob,
        ReadOnlySpan<byte> signature)
    {
        if (payload.IsEmpty || publicKeyBlob.Length < 4 || signature.IsEmpty)
            return false;

        var hash = SHA256.HashData(payload);
        IntPtr hProvider = IntPtr.Zero;
        IntPtr hKey = IntPtr.Zero;
        IntPtr algNamePtr = IntPtr.Zero;
        try
        {
            if (NCryptOpenStorageProvider(out hProvider, null, 0) != S_OK)
                return false;

            fixed (byte* pKey = publicKeyBlob)
            {
                if (NCryptImportKey(hProvider, IntPtr.Zero, "PUBLICBLOB", IntPtr.Zero, out hKey, pKey, (uint)publicKeyBlob.Length, 0) != S_OK)
                    return false;

                var magic = *(uint*)pKey;
                IntPtr paddingInfoPtr = IntPtr.Zero;
                uint flags = 0;
                BCRYPT_PSS_PADDING_INFO pss = default;
                if (magic == BCRYPT_RSAPUBLIC_MAGIC)
                {
                    algNamePtr = Marshal.StringToHGlobalUni("SHA256");
                    pss = new BCRYPT_PSS_PADDING_INFO { pszAlgId = algNamePtr, cbSalt = 32 };
                    paddingInfoPtr = new IntPtr(&pss);
                    flags = BCRYPT_PAD_PSS;
                }

                fixed (byte* pHash = hash)
                fixed (byte* pSig = signature)
                {
                    return NCryptVerifySignature(hKey, paddingInfoPtr, pHash, (uint)hash.Length, pSig, (uint)signature.Length, flags) == S_OK;
                }
            }
        }
        finally
        {
            if (algNamePtr != IntPtr.Zero) Marshal.FreeHGlobal(algNamePtr);
            if (hKey != IntPtr.Zero) NCryptFreeObject(hKey);
            if (hProvider != IntPtr.Zero) NCryptFreeObject(hProvider);
        }
    }
}
