package com.tama.app

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import android.widget.Toast
import com.tama.app.core.TamaCoreClient

/**
 * Android 下拉快捷设置磁贴：
 *   · 实时展示 Tama 当前解锁/锁定状态；
 *   · 点击立即清零 NativeAOT 内存根密钥并清空系统剪贴板。
 */
class TamaLockTileService : TileService() {
    override fun onStartListening() {
        super.onStartListening()
        refreshTile()
    }

    override fun onClick() {
        super.onClick()
        if (TamaCoreClient.isUnlocked()) {
            TamaCoreClient.lock()
            clearClipboard()
            Toast.makeText(applicationContext, "Tama 保险库已锁定", Toast.LENGTH_SHORT).show()
        } else {
            Toast.makeText(applicationContext, "Tama 已处于锁定状态", Toast.LENGTH_SHORT).show()
        }
        refreshTile()
    }

    private fun refreshTile() {
        val tile = qsTile ?: return
        val unlocked = TamaCoreClient.isUnlocked()
        tile.state = if (unlocked) Tile.STATE_ACTIVE else Tile.STATE_INACTIVE
        tile.label = if (unlocked) "锁定 Tama" else "Tama 已锁定"
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            tile.subtitle = if (unlocked) "点击立即锁定" else "安全保护中"
        }
        tile.updateTile()
    }

    private fun clearClipboard() {
        runCatching {
            val cm = getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                cm.clearPrimaryClip()
            } else {
                cm.setPrimaryClip(ClipData.newPlainText("", ""))
            }
        }
    }
}
