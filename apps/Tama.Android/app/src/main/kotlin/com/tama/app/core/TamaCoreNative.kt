package com.tama.app.core

import android.system.Os
import java.io.File

/**
 * 底层 JNI 绑定：加载 OpenSSL -> SQLite3MC (bionic) -> C# NativeAOT (libtama_core.so) -> 薄 JNI shim (libtama_jni.so)。
 *
 * 主界面（Jetpack Compose）与系统服务（AutofillService / CredentialProviderService /
 * BiometricPrompt / 息屏锁定）共享进程内同一份 libtama_core.so，实现零延迟状态同步。
 */
object TamaCoreNative {
    init {
        configureAndroidCaCertsForOpenSsl()
        // 先加载 Android 版 OpenSSL 与 SQLite3MC，确保 libtama_core.so 内部加密与 SQLite dlopen 直接命中进程内符号
        System.loadLibrary("crypto")
        System.loadLibrary("ssl")
        System.loadLibrary("sqlite3mc")
        System.loadLibrary("tama_core")
        System.loadLibrary("tama_jni")
    }

    /**
     * linux-bionic-arm64 版 .NET NativeAOT 使用 OpenSSL 校验 HTTPS 证书；
     * OpenSSL 默认查找 /etc/ssl/certs，而 Android 系统根证书位于 Conscrypt APEX (API 34+) 或 /system/etc/security/cacerts。
     * 在加载 libssl 前注入 SSL_CERT_DIR，确保 Bitwarden 同步、HIBP 撞库检测、网络校时全部正常信任系统根证书。
     */
    private fun configureAndroidCaCertsForOpenSsl() {
        runCatching {
            val candidates = listOf(
                "/apex/com.android.conscrypt/cacerts",
                "/system/etc/security/cacerts"
            )
            val existing = candidates.firstOrNull { path ->
                val dir = File(path)
                dir.isDirectory && (dir.list()?.isNotEmpty() == true)
            }
            if (existing != null) {
                Os.setenv("SSL_CERT_DIR", existing, true)
            }
        }
    }

    external fun nativeInit(dataDir: String): Int
    external fun nativeShutdown()
    external fun nativeIsUnlocked(): Boolean
    external fun nativeLock()
    external fun nativeInvoke(method: String, paramsJson: String?): String
    external fun nativeRegisterBiometricBridge(bridge: Any?)
}
