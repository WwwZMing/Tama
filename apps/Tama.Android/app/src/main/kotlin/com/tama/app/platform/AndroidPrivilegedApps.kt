package com.tama.app.platform

import android.os.Build
import android.util.Log
import androidx.annotation.RequiresApi
import androidx.credentials.provider.CallingAppInfo
import com.tama.app.core.TamaCoreClient
import com.tama.app.core.TamaCoreException
import java.net.URI

/**
 * 解析 Android 14+ Credential Manager 调用方的 WebAuthn Origin：
 *   · 浏览器（特权调用方，isOriginPopulated == true）：优先按主流浏览器签名白名单校验获取真实网页 Origin；
 *     若为未收录的国产/OEM 浏览器且系统已由浏览器预算出 clientDataHash（系统已强校验权限），
 *     回退为 https://{rpId} 并直接签名浏览器提供的 clientDataHash；
 *   · 原生 Android App：按 FIDO2 规范用 APK 签名证书 SHA-256 构造 android:apk-key-hash:<base64url>。
 */
@RequiresApi(Build.VERSION_CODES.UPSIDE_DOWN_CAKE)
object AndroidPrivilegedApps {
    private const val TAG = "TamaPrivApps"

    private const val PRIVILEGED_BROWSER_ALLOWLIST_JSON = """
    {
      "apps": [
        {
          "type": "android",
          "info": {
            "package_name": "com.android.chrome",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "F0:FD:6C:5B:41:0F:25:CB:25:C3:B5:33:46:C8:97:2F:AE:30:F8:EE:74:11:DF:91:04:80:AD:6B:2D:60:DB:83" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "com.chrome.beta",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "DA:63:3D:34:2F:C2:B5:3F:57:04:1B:6F:15:26:B3:7B:E9:90:88:8E:A4:90:96:23:16:E8:08:7C:6E:E6:25:99" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "com.chrome.dev",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "87:9B:64:7F:48:90:67:F7:E8:45:62:A1:1F:DA:E5:9B:B2:E3:39:F4:B5:5B:D8:12:4C:34:7B:8D:B1:71:9C:19" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "com.chrome.canary",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "20:06:1F:04:5E:73:7C:67:37:5C:17:79:4C:F0:52:4A:05:E6:79:1E:9E:D6:99:C4:06:1F:5E:8E:57:B0:B0:A1" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "com.microsoft.emmx",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "B4:80:46:55:B5:67:55:E3:DF:4F:47:D4:E2:4A:B4:68:14:98:DA:2B:9E:2C:A5:56:88:D8:E3:30:F4:71:AB:39" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "org.mozilla.firefox",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "A7:8B:62:A5:16:5B:44:94:B2:FE:AD:9E:76:A2:80:D2:2D:93:7F:EE:62:51:AE:CE:59:94:46:B2:EA:31:9B:04" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "org.mozilla.firefox_beta",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "A7:8B:62:A5:16:5B:44:94:B2:FE:AD:9E:76:A2:80:D2:2D:93:7F:EE:62:51:AE:CE:59:94:46:B2:EA:31:9B:04" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "org.mozilla.fenix",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "50:04:77:90:88:E7:F9:88:D5:BC:5C:C0:68:71:E2:54:8A:38:69:74:EB:9A:50:C7:54:83:E3:63:78:15:3C:1C" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "com.brave.browser",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "9C:2D:B7:05:13:51:5F:DB:BB:B6:70:C8:58:E2:1F:F1:5E:87:DF:95:CD:3E:37:52:4B:F4:9E:B3:9A:CE:D3:53" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "com.sec.android.app.sbrowser",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "C8:A2:E9:BC:CF:59:7C:2F:B6:DC:66:BE:E2:93:FC:13:F2:FC:47:EC:77:BC:6B:2B:0D:52:C1:1F:51:19:2A:B8" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "com.vivaldi.browser",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "A5:F3:8B:63:7B:75:B8:0E:FA:25:7E:43:39:F5:40:28:11:36:14:04:4E:3E:59:57:C5:D2:55:C9:64:14:98:C9" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "com.opera.browser",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "B8:60:4B:18:36:80:43:4B:79:0E:08:7C:16:0C:E7:E4:23:69:5A:F7:B1:AA:87:D6:37:19:94:57:7E:97:7C:72" }
            ]
          }
        },
        {
          "type": "android",
          "info": {
            "package_name": "com.duckduckgo.mobile.android",
            "signatures": [
              { "build": "release", "cert_fingerprint_sha256": "BB:7B:B3:1C:57:3C:46:A1:DA:7F:C5:C5:28:A6:EC:F4:32:10:84:56:FE:CB:99:C3:8B:59:E8:01:44:7C:8B:5A" }
            ]
          }
        }
      ]
    }
    """

    fun tryGetWebOrigin(callingAppInfo: CallingAppInfo?): String? {
        if (callingAppInfo == null || !callingAppInfo.isOriginPopulated()) return null
        return runCatching {
            callingAppInfo.getOrigin(PRIVILEGED_BROWSER_ALLOWLIST_JSON)?.takeIf { it.isNotBlank() }
        }.getOrNull()
    }

    fun tryExtractHost(origin: String?): String? {
        if (origin.isNullOrBlank()) return null
        return runCatching { URI(origin).host?.takeIf { it.isNotBlank() } }.getOrNull()
    }

    fun resolveOriginAndPackage(
        callingAppInfo: CallingAppInfo,
        rpId: String,
        hasClientDataHash: Boolean
    ): Pair<String, String?> {
        if (callingAppInfo.isOriginPopulated()) {
            try {
                val origin = callingAppInfo.getOrigin(PRIVILEGED_BROWSER_ALLOWLIST_JSON)
                if (!origin.isNullOrBlank()) return origin to null
            } catch (ex: Exception) {
                Log.d(TAG, "CallingAppInfo.getOrigin not in allowlist for ${callingAppInfo.packageName}", ex)
            }

            if (hasClientDataHash) {
                return "https://$rpId" to null
            }

            throw TamaCoreException(
                "Unprivileged caller '${callingAppInfo.packageName}' supplied origin without clientDataHash",
                "InvalidParameter"
            )
        }

        val certBytes = extractPrimarySigningCertificate(callingAppInfo)
        if (certBytes == null || certBytes.isEmpty()) {
            throw TamaCoreException(
                "Unable to extract APK signing certificate for '${callingAppInfo.packageName}'",
                "InvalidParameter"
            )
        }

        val apkOrigin = TamaCoreClient.formatAndroidApkOrigin(certBytes)
        return apkOrigin to callingAppInfo.packageName
    }

    private fun extractPrimarySigningCertificate(callingAppInfo: CallingAppInfo): ByteArray? {
        val signingInfo = callingAppInfo.signingInfo
        val signers = if (signingInfo.hasMultipleSigners()) {
            signingInfo.apkContentsSigners
        } else {
            signingInfo.signingCertificateHistory
        }?.takeIf { it.isNotEmpty() } ?: signingInfo.apkContentsSigners

        return signers?.firstOrNull()?.toByteArray()
    }
}
