package com.tama.app

import android.app.Application
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.Build
import android.util.Log
import com.tama.app.core.TamaCoreClient

/**
 * 纯 Kotlin Android 应用入口（支持无头低功耗冷启动）：
 *   · 系统拉起 CredentialProviderService / AutofillService 时仅初始化轻量 NativeAOT 核心与息屏锁定广播，
 *     无任何 UI 或后台轮询开销；
 *   · 息屏立即清零 NativeAOT 内存根密钥。
 */
class TamaApplication : Application() {
    companion object {
        private const val TAG = "TamaApp"
    }

    private val screenOffReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            if (intent?.action == Intent.ACTION_SCREEN_OFF) {
                val lockOnScreenOff = getSharedPreferences("tama_ui_prefs", MODE_PRIVATE)
                    .getBoolean("lockOnScreenOff", true)
                if (lockOnScreenOff) {
                    TamaCoreClient.lock()
                }
            }
        }
    }

    override fun onCreate() {
        super.onCreate()
        registerScreenOffReceiver()
    }

    private fun registerScreenOffReceiver() {
        runCatching {
            val filter = IntentFilter(Intent.ACTION_SCREEN_OFF)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                registerReceiver(screenOffReceiver, filter, RECEIVER_NOT_EXPORTED)
            } else {
                @Suppress("DEPRECATION")
                registerReceiver(screenOffReceiver, filter)
            }
        }.onFailure {
            Log.w(TAG, "Failed to register screen-off receiver", it)
        }
    }
}
