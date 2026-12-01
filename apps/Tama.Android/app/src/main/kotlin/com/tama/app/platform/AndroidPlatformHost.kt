package com.tama.app.platform

import android.content.ClipData
import android.content.ClipDescription
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.PersistableBundle
import android.provider.OpenableColumns
import android.provider.Settings
import android.util.Base64
import android.view.WindowManager
import androidx.activity.result.ActivityResultLauncher
import androidx.activity.result.contract.ActivityResultContracts
import androidx.fragment.app.FragmentActivity
import com.tama.app.core.PickedFile
import com.tama.app.core.PlatformInfo
import com.tama.app.core.TamaCoreClient
import com.tama.app.core.TamaUiPrefs
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import java.io.File

/**
 * 原生 Android 平台宿主能力（直连 FragmentActivity，零 MethodChannel 桥接）：
 *   · 敏感剪贴板保护（Android 13+ EXTRA_IS_SENSITIVE + 30 秒自动清剪贴板）
 *   · SAF 文件选择与导出保存（ActivityResultContracts + Downloads/Tama 降级）
 *   · 生物识别测试、系统通行密钥/自动填充设置页跳转
 *   · UI 偏好持久化（SharedPreferences）
 */
class AndroidPlatformHost(private val activity: FragmentActivity) {
    companion object {
        private const val PREFS_NAME = "tama_ui_prefs"
    }

    val appContext: Context = activity.applicationContext
    private val mainHandler = Handler(Looper.getMainLooper())
    private var clipboardClearRunnable: Runnable? = null

    private var pendingPickDeferred: CompletableDeferred<PickedFile?>? = null
    private var pendingSaveDeferred: CompletableDeferred<String?>? = null
    private var pendingSaveBytes: ByteArray? = null
    private var pendingSaveFileName: String = ""
    private var pendingSaveMimeType: String = "application/json"

    private val openDocLauncher: ActivityResultLauncher<Array<String>> =
        activity.registerForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
            val deferred = pendingPickDeferred
            pendingPickDeferred = null
            if (deferred == null) return@registerForActivityResult
            if (uri == null) {
                deferred.complete(null)
                return@registerForActivityResult
            }
            Thread {
                runCatching {
                    val name = resolveDisplayName(uri) ?: "selected-file"
                    val bytes = activity.contentResolver.openInputStream(uri)?.use { it.readBytes() }
                        ?: throw IllegalStateException("无法读取所选文件")
                    PickedFile(
                        fileName = name,
                        base64 = Base64.encodeToString(bytes, Base64.NO_WRAP)
                    )
                }.onSuccess { deferred.complete(it) }
                    .onFailure { deferred.completeExceptionally(it) }
            }.start()
        }

    private val createDocLauncher: ActivityResultLauncher<Intent> =
        activity.registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
            val deferred = pendingSaveDeferred
            val bytes = pendingSaveBytes
            pendingSaveDeferred = null
            pendingSaveBytes = null
            if (deferred == null) return@registerForActivityResult
            val uri = if (result.resultCode == FragmentActivity.RESULT_OK) result.data?.data else null
            if (uri == null || bytes == null) {
                deferred.complete(null)
                return@registerForActivityResult
            }
            Thread {
                runCatching {
                    activity.contentResolver.openOutputStream(uri)?.use { out ->
                        out.write(bytes)
                        out.flush()
                    } ?: throw IllegalStateException("无法写入目标文件")
                    resolveDisplayName(uri) ?: uri.toString()
                }.onSuccess { deferred.complete(it) }
                    .onFailure { deferred.completeExceptionally(it) }
            }.start()
        }

    fun getPlatformInfo(): PlatformInfo {
        TamaCoreClient.ensureInitialized(appContext)
        val dataDir = File(appContext.filesDir, "Tama").absolutePath
        return PlatformInfo(
            dataDir = dataDir,
            biometricAvailable = AndroidBiometricBridge.isAvailableStatic(appContext),
            biometricConfigured = AndroidBiometricBridge.isConfiguredStatic(appContext),
            nativePasskeyStatus = AndroidNativePasskeyHelper.describeStatus(appContext),
            sdkInt = Build.VERSION.SDK_INT,
            deviceModel = Build.MODEL ?: "Android"
        )
    }

    fun getPrefs(): TamaUiPrefs {
        val prefs = activity.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
        return TamaUiPrefs(
            themeMode = prefs.getString("themeMode", "system") ?: "system",
            autoLockMinutes = prefs.getInt("autoLockMinutes", 5),
            lockOnScreenOff = prefs.getBoolean("lockOnScreenOff", true),
            autoBioPrompt = prefs.getBoolean("autoBioPrompt", true),
            preventScreenshots = prefs.getBoolean("preventScreenshots", true),
            genLength = prefs.getInt("genLength", 20).coerceIn(8, 64),
            genUppercase = prefs.getBoolean("genUppercase", true),
            genLowercase = prefs.getBoolean("genLowercase", true),
            genNumbers = prefs.getBoolean("genNumbers", true),
            genSymbols = prefs.getBoolean("genSymbols", true)
        )
    }

    fun savePrefs(prefs: TamaUiPrefs) {
        activity.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE).edit()
            .putString("themeMode", prefs.themeMode)
            .putInt("autoLockMinutes", prefs.autoLockMinutes)
            .putBoolean("lockOnScreenOff", prefs.lockOnScreenOff)
            .putBoolean("autoBioPrompt", prefs.autoBioPrompt)
            .putBoolean("preventScreenshots", prefs.preventScreenshots)
            .putInt("genLength", prefs.genLength.coerceIn(8, 64))
            .putBoolean("genUppercase", prefs.genUppercase)
            .putBoolean("genLowercase", prefs.genLowercase)
            .putBoolean("genNumbers", prefs.genNumbers)
            .putBoolean("genSymbols", prefs.genSymbols)
            .apply()
        applyScreenSecurity(prefs.preventScreenshots)
    }

    fun applyScreenSecurity(preventScreenshots: Boolean) {
        activity.runOnUiThread {
            if (preventScreenshots) {
                activity.window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
            } else {
                activity.window.clearFlags(WindowManager.LayoutParams.FLAG_SECURE)
            }
        }
    }

    fun copySensitive(text: String, sensitive: Boolean = true, clearAfterSeconds: Int = 30) {
        val cm = activity.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
        val clip = ClipData.newPlainText("Tama", text)
        if (sensitive && Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            clip.description.extras = PersistableBundle().apply {
                putBoolean(ClipDescription.EXTRA_IS_SENSITIVE, true)
            }
        }
        cm.setPrimaryClip(clip)
        clipboardClearRunnable?.let { mainHandler.removeCallbacks(it) }
        if (sensitive && clearAfterSeconds > 0) {
            val runnable = Runnable {
                runCatching {
                    val current = cm.primaryClip?.getItemAt(0)?.text?.toString()
                    if (current == text) {
                        clearClipboardNow(cm)
                    }
                }
            }
            clipboardClearRunnable = runnable
            mainHandler.postDelayed(runnable, clearAfterSeconds * 1000L)
        }
    }

    fun clearClipboard() {
        clipboardClearRunnable?.let { mainHandler.removeCallbacks(it) }
        clipboardClearRunnable = null
        runCatching {
            val cm = activity.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
            clearClipboardNow(cm)
        }
    }

    private fun clearClipboardNow(cm: ClipboardManager) {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            cm.clearPrimaryClip()
        } else {
            cm.setPrimaryClip(ClipData.newPlainText("", ""))
        }
    }

    suspend fun pickFile(mimeType: String = "*/*"): PickedFile? {
        if (pendingPickDeferred != null) {
            throw IllegalStateException("已有文件选择弹窗正在进行")
        }
        val deferred = CompletableDeferred<PickedFile?>()
        pendingPickDeferred = deferred
        withContext(Dispatchers.Main) {
            runCatching {
                openDocLauncher.launch(arrayOf(mimeType))
            }.onFailure { ex ->
                pendingPickDeferred = null
                deferred.completeExceptionally(ex)
            }
        }
        return deferred.await()
    }

    suspend fun saveFile(
        fileName: String,
        bytes: ByteArray,
        mimeType: String = "application/json",
        usePicker: Boolean = true
    ): String? {
        if (!usePicker) {
            return withContext(Dispatchers.IO) {
                AndroidExportFileService.trySave(appContext, fileName, mimeType, bytes)
            }
        }
        if (pendingSaveDeferred != null) {
            throw IllegalStateException("已有保存弹窗正在进行")
        }
        val deferred = CompletableDeferred<String?>()
        pendingSaveDeferred = deferred
        pendingSaveBytes = bytes
        pendingSaveFileName = fileName
        pendingSaveMimeType = mimeType
        withContext(Dispatchers.Main) {
            runCatching {
                val intent = Intent(Intent.ACTION_CREATE_DOCUMENT).apply {
                    addCategory(Intent.CATEGORY_OPENABLE)
                    type = mimeType
                    putExtra(Intent.EXTRA_TITLE, fileName)
                }
                createDocLauncher.launch(intent)
            }.onFailure {
                pendingSaveDeferred = null
                pendingSaveBytes = null
                Thread {
                    runCatching {
                        AndroidExportFileService.trySave(appContext, fileName, mimeType, bytes)
                    }.onSuccess { deferred.complete(it) }
                        .onFailure { ex -> deferred.completeExceptionally(ex) }
                }.start()
            }
        }
        return deferred.await()
    }

    suspend fun testBiometric(
        title: String = "测试系统验证",
        subtitle: String = "验证本机指纹、人脸或系统 PIN"
    ): Boolean = withContext(Dispatchers.IO) {
        runCatching {
            AndroidBiometricBridge(appContext).authenticate(title, subtitle)
        }.getOrDefault(false)
    }

    fun openSystemPasskeySettings() {
        AndroidNativePasskeyHelper.openSystemSettings(activity)
    }

    fun openAutofillSettings() {
        runCatching {
            val intent = Intent(Settings.ACTION_REQUEST_SET_AUTOFILL_SERVICE).apply {
                data = Uri.parse("package:${activity.packageName}")
                addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
            }
            activity.startActivity(intent)
        }.onFailure {
            runCatching {
                activity.startActivity(
                    Intent(Settings.ACTION_SETTINGS).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
                )
            }
        }
    }

    fun dispose() {
        clipboardClearRunnable?.let { mainHandler.removeCallbacks(it) }
        clipboardClearRunnable = null
    }

    private fun resolveDisplayName(uri: Uri): String? {
        return runCatching {
            activity.contentResolver.query(
                uri,
                arrayOf(OpenableColumns.DISPLAY_NAME),
                null,
                null,
                null
            )?.use { cursor ->
                if (cursor.moveToFirst()) cursor.getString(0) else null
            }
        }.getOrNull()
    }
}
