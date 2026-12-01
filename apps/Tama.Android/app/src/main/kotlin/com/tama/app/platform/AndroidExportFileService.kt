package com.tama.app.platform

import android.content.ContentValues
import android.content.Context
import android.os.Build
import android.os.Environment
import android.provider.MediaStore
import java.io.IOException

/** Android 10+ 无权限直接导出到公共「下载/Tama」目录（替代原 Xamarin AndroidExportFileService）。 */
object AndroidExportFileService {
    val canSaveDirectly: Boolean
        get() = Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q

    fun trySave(context: Context, fileName: String, mimeType: String, bytes: ByteArray): String? {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) return null
        val resolver = context.contentResolver
        val values = ContentValues().apply {
            put(MediaStore.MediaColumns.DISPLAY_NAME, fileName)
            put(MediaStore.MediaColumns.MIME_TYPE, mimeType)
            put(MediaStore.MediaColumns.RELATIVE_PATH, "${Environment.DIRECTORY_DOWNLOADS}/Tama")
        }
        val collection = MediaStore.Downloads.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY)
        val uri = resolver.insert(collection, values)
            ?: throw IOException("系统下载目录拒绝创建文件")

        return try {
            resolver.openOutputStream(uri, "w")?.use { out ->
                out.write(bytes)
                out.flush()
            } ?: throw IOException("无法打开导出文件写入流")
            "下载/Tama/$fileName"
        } catch (ex: Exception) {
            resolver.delete(uri, null, null)
            throw ex
        }
    }
}
