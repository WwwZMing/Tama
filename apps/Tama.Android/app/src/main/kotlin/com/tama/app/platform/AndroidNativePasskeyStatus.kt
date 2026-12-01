package com.tama.app.platform

import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.credentials.CredentialManager
import android.net.Uri
import android.os.Build
import android.provider.Settings
import android.util.Log

/** Android 14+ 原生通行密钥提供程序状态检测与系统设置跳转（替代原 Xamarin AndroidNativePasskeyService）。 */
object AndroidNativePasskeyHelper {
    private const val TAG = "TamaNativePasskey"
    const val SERVICE_NAME = "com.tama.app.TamaCredentialProviderService"
    private const val ACTION_CREDENTIAL_PROVIDER = "android.settings.CREDENTIAL_PROVIDER"

    fun describeStatus(context: Context): String {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            return "需要 Android 14 (API 34+) 支持系统原生通行密钥"
        }
        return try {
            val cm = context.getSystemService(CredentialManager::class.java)
                ?: return "当前系统未提供 CredentialManager 服务"
            val component = ComponentName(context.packageName, SERVICE_NAME)
            if (cm.isEnabledCredentialProviderService(component)) {
                "已在系统「密码、通行密钥和账号」中启用"
            } else {
                "已声明为系统通行密钥服务，尚未在系统设置中开启"
            }
        } catch (ex: Exception) {
            Log.w(TAG, "Failed to query CredentialManager status", ex)
            "无法自动检测状态（请到系统设置确认）"
        }
    }

    fun openSystemSettings(context: Context) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.UPSIDE_DOWN_CAKE) {
            val withPkg = Intent(ACTION_CREDENTIAL_PROVIDER, Uri.parse("package:${context.packageName}"))
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            if (runCatching { context.startActivity(withPkg); true }.getOrDefault(false)) return

            val generic = Intent(ACTION_CREDENTIAL_PROVIDER).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            if (runCatching { context.startActivity(generic); true }.getOrDefault(false)) return
        }
        runCatching {
            context.startActivity(Intent(Settings.ACTION_SYNC_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        }.onFailure {
            runCatching {
                context.startActivity(Intent(Settings.ACTION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
            }
        }
    }
}
