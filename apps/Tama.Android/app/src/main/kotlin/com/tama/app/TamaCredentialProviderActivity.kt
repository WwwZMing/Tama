package com.tama.app

import android.content.Intent
import android.graphics.Color
import android.os.Build
import android.os.Bundle
import android.text.InputType
import android.util.Log
import android.view.View
import android.view.WindowManager
import android.widget.EditText
import android.widget.LinearLayout
import android.widget.TextView
import androidx.annotation.RequiresApi
import androidx.appcompat.app.AlertDialog
import androidx.appcompat.app.AppCompatActivity
import androidx.credentials.CreatePublicKeyCredentialRequest
import androidx.credentials.CreatePublicKeyCredentialResponse
import androidx.credentials.GetCredentialResponse
import androidx.credentials.GetPublicKeyCredentialOption
import androidx.credentials.PublicKeyCredential
import androidx.credentials.exceptions.CreateCredentialCancellationException
import androidx.credentials.exceptions.CreateCredentialException
import androidx.credentials.exceptions.CreateCredentialUnknownException
import androidx.credentials.exceptions.GetCredentialCancellationException
import androidx.credentials.exceptions.GetCredentialException
import androidx.credentials.exceptions.GetCredentialUnknownException
import androidx.credentials.exceptions.NoCredentialException
import androidx.credentials.exceptions.domerrors.DataError
import androidx.credentials.exceptions.domerrors.InvalidStateError
import androidx.credentials.exceptions.domerrors.NotSupportedError
import androidx.credentials.exceptions.publickeycredential.CreatePublicKeyCredentialDomException
import androidx.credentials.exceptions.publickeycredential.GetPublicKeyCredentialDomException
import androidx.credentials.provider.PendingIntentHandler
import com.tama.app.core.TamaCoreClient
import com.tama.app.core.TamaCoreException
import com.tama.app.platform.AndroidBiometricBridge
import com.tama.app.platform.AndroidPrivilegedApps
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlin.coroutines.resume

/**
 * Android 14+ Credential Manager 透明授权 Activity（纯 Kotlin，直调 C# NativeAOT libtama_core.so）。
 * 完整支持：创建通行密钥、解锁后立即展示列表（含 20 秒一次性 UV 令牌复用）、生物识别/主密码验密与签名断言。
 */
@RequiresApi(Build.VERSION_CODES.UPSIDE_DOWN_CAKE)
class TamaCredentialProviderActivity : AppCompatActivity() {
    companion object {
        private const val TAG = "TamaCredActivity"
        const val ACTION_CREATE_PASSKEY = "com.tama.app.credentials.ACTION_CREATE_PASSKEY"
        const val ACTION_GET_PASSKEY = "com.tama.app.credentials.ACTION_GET_PASSKEY"
        const val ACTION_UNLOCK_AND_GET = "com.tama.app.credentials.ACTION_UNLOCK_AND_GET"
        const val EXTRA_CREDENTIAL_ID = "com.tama.app.credentials.EXTRA_CREDENTIAL_ID"

        private val uvLock = Any()
        private var recentUvPackage: String? = null
        private var recentUvExpiresAtMs: Long = 0L

        private fun recordFreshUv(callingPkg: String?) {
            synchronized(uvLock) {
                recentUvPackage = callingPkg.orEmpty()
                recentUvExpiresAtMs = System.currentTimeMillis() + 20_000L
            }
        }

        private fun tryConsumeFreshUv(callingPkg: String?): Boolean {
            synchronized(uvLock) {
                val valid = System.currentTimeMillis() <= recentUvExpiresAtMs &&
                    recentUvPackage == callingPkg.orEmpty()
                recentUvPackage = null
                recentUvExpiresAtMs = 0L
                return valid
            }
        }
    }

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var started = false

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        if (getSharedPreferences("tama_ui_prefs", MODE_PRIVATE).getBoolean("preventScreenshots", true)) {
            window.addFlags(WindowManager.LayoutParams.FLAG_SECURE)
        }
        if (started) return
        started = true

        val action = intent?.action
        val decor = window?.decorView
        if (decor != null) {
            decor.post { scope.launch { runFlow(action) } }
        } else {
            scope.launch { runFlow(action) }
        }
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }

    private suspend fun runFlow(action: String?) {
        try {
            when (action) {
                ACTION_CREATE_PASSKEY -> handleCreatePasskey()
                ACTION_UNLOCK_AND_GET -> handleUnlockAndGet()
                ACTION_GET_PASSKEY -> handleGetPasskey()
                else -> finishWith(RESULT_CANCELED, null)
            }
        } catch (ex: Exception) {
            Log.e(TAG, "Unhandled error in credential flow ($action)", ex)
            if (action == ACTION_CREATE_PASSKEY) {
                finishCreateError(CreateCredentialUnknownException("处理通行密钥创建请求时发生意外错误"))
            } else {
                finishGetError(GetCredentialUnknownException("处理通行密钥请求时发生意外错误"))
            }
        }
    }

    private suspend fun handleCreatePasskey() {
        val providerReq = PendingIntentHandler.retrieveProviderCreateCredentialRequest(intent)
        val createReq = providerReq?.callingRequest as? CreatePublicKeyCredentialRequest
        if (providerReq == null || createReq == null) {
            finishCreateError(CreateCredentialUnknownException("无效的通行密钥创建请求"))
            return
        }

        withContext(Dispatchers.IO) { TamaCoreClient.ensureInitialized(this@TamaCredentialProviderActivity) }

        val clientDataHash = createReq.clientDataHash
        val fallbackHost = AndroidPrivilegedApps.tryExtractHost(
            AndroidPrivilegedApps.tryGetWebOrigin(providerReq.callingAppInfo)
        )

        val parsed = try {
            withContext(Dispatchers.IO) {
                TamaCoreClient.parseCreatePasskey(
                    createReq.requestJson,
                    requireChallenge = clientDataHash == null || clientDataHash.isEmpty(),
                    fallbackRpId = fallbackHost
                )
            }
        } catch (ex: TamaCoreException) {
            finishCreateError(mapCreateError(ex))
            return
        }

        val subtitle = "在 Tama 中为 ${parsed.rpId} 保存通行密钥（${parsed.userName}）"
        val auth = authenticateAndEnsureUnlocked(
            title = "创建通行密钥",
            subtitle = subtitle,
            callingPackage = null,
            allowFreshUvReuse = false
        )
        if (!auth.ok) {
            finishCreateError(
                if (auth.cancelled) CreateCredentialCancellationException("已取消创建通行密钥")
                else CreateCredentialUnknownException(auth.error ?: "无法解锁 Tama 保险库")
            )
            return
        }

        try {
            val responseJson = withContext(Dispatchers.IO) {
                val (origin, androidPkg) = AndroidPrivilegedApps.resolveOriginAndPackage(
                    providerReq.callingAppInfo,
                    parsed.rpId,
                    hasClientDataHash = clientDataHash != null && clientDataHash.isNotEmpty()
                )
                TamaCoreClient.createPasskeyJson(
                    createReq.requestJson,
                    origin,
                    androidPkg,
                    clientDataHash
                )
            }
            val resultIntent = Intent()
            PendingIntentHandler.setCreateCredentialResponse(
                resultIntent,
                CreatePublicKeyCredentialResponse(responseJson)
            )
            finishWith(RESULT_OK, resultIntent)
        } catch (ex: TamaCoreException) {
            finishCreateError(mapCreateError(ex))
        }
    }

    private suspend fun handleUnlockAndGet() {
        val beginReq = PendingIntentHandler.retrieveBeginGetCredentialRequest(intent)
        if (beginReq == null) {
            finishGetError(GetCredentialUnknownException("无效的通行密钥查询请求"))
            return
        }

        withContext(Dispatchers.IO) { TamaCoreClient.ensureInitialized(this@TamaCredentialProviderActivity) }

        val callingPkg = beginReq.callingAppInfo?.packageName
        val auth = authenticateAndEnsureUnlocked(
            title = "解锁 Tama",
            subtitle = "验证身份以查看可用通行密钥",
            callingPackage = callingPkg,
            allowFreshUvReuse = false
        )
        if (!auth.ok) {
            finishGetError(
                if (auth.cancelled) GetCredentialCancellationException("已取消解锁 Tama")
                else GetCredentialUnknownException(auth.error ?: "无法解锁 Tama 保险库")
            )
            return
        }

        recordFreshUv(callingPkg)

        val response = withContext(Dispatchers.IO) {
            TamaCredentialProviderService.buildUnlockedGetResponse(this@TamaCredentialProviderActivity, beginReq)
        }
        if (response.credentialEntries.isEmpty()) {
            finishGetError(NoCredentialException("Tama 中没有该站点的通行密钥"))
            return
        }

        val resultIntent = Intent()
        PendingIntentHandler.setBeginGetCredentialResponse(resultIntent, response)
        finishWith(RESULT_OK, resultIntent)
    }

    private suspend fun handleGetPasskey() {
        val providerReq = PendingIntentHandler.retrieveProviderGetCredentialRequest(intent)
        val getOpt = providerReq?.credentialOptions?.filterIsInstance<GetPublicKeyCredentialOption>()?.firstOrNull()
        if (providerReq == null || getOpt == null) {
            finishGetError(GetCredentialUnknownException("无效的通行密钥登录请求"))
            return
        }

        withContext(Dispatchers.IO) { TamaCoreClient.ensureInitialized(this@TamaCredentialProviderActivity) }

        val clientDataHash = getOpt.clientDataHash
        val fallbackHost = AndroidPrivilegedApps.tryExtractHost(
            AndroidPrivilegedApps.tryGetWebOrigin(providerReq.callingAppInfo)
        )

        val rpId = try {
            withContext(Dispatchers.IO) {
                TamaCoreClient.parseGetPasskeyRpId(
                    getOpt.requestJson,
                    requireChallenge = clientDataHash == null || clientDataHash.isEmpty(),
                    fallbackRpId = fallbackHost
                )
            }
        } catch (ex: TamaCoreException) {
            finishGetError(mapGetError(ex))
            return
        }

        val selectedCredId = intent?.getStringExtra(EXTRA_CREDENTIAL_ID)
        val callingPkg = providerReq.callingAppInfo.packageName
        val auth = authenticateAndEnsureUnlocked(
            title = "使用通行密钥登录",
            subtitle = "验证身份以登录 $rpId",
            callingPackage = callingPkg,
            allowFreshUvReuse = true
        )
        if (!auth.ok) {
            finishGetError(
                if (auth.cancelled) GetCredentialCancellationException("已取消通行密钥验证")
                else GetCredentialUnknownException(auth.error ?: "无法解锁 Tama 保险库")
            )
            return
        }

        try {
            val responseJson = withContext(Dispatchers.IO) {
                val (origin, androidPkg) = AndroidPrivilegedApps.resolveOriginAndPackage(
                    providerReq.callingAppInfo,
                    rpId,
                    hasClientDataHash = clientDataHash != null && clientDataHash.isNotEmpty()
                )
                TamaCoreClient.getPasskeyJson(
                    getOpt.requestJson,
                    origin,
                    androidPkg,
                    clientDataHash,
                    selectedCredId
                )
            }
            val resultIntent = Intent()
            PendingIntentHandler.setGetCredentialResponse(
                resultIntent,
                GetCredentialResponse(PublicKeyCredential(responseJson))
            )
            finishWith(RESULT_OK, resultIntent)
        } catch (ex: TamaCoreException) {
            finishGetError(mapGetError(ex))
        }
    }

    private data class AuthOutcome(val ok: Boolean, val cancelled: Boolean, val error: String? = null)

    private suspend fun authenticateAndEnsureUnlocked(
        title: String,
        subtitle: String,
        callingPackage: String?,
        allowFreshUvReuse: Boolean
    ): AuthOutcome {
        if (TamaCoreClient.isUnlocked() && allowFreshUvReuse && tryConsumeFreshUv(callingPackage)) {
            return AuthOutcome(ok = true, cancelled = false)
        }

        val bioAvailable = AndroidBiometricBridge.isAvailableStatic(this)
        val bioConfigured = AndroidBiometricBridge.isConfiguredStatic(this)

        if (TamaCoreClient.isUnlocked()) {
            val verified = if (bioAvailable) {
                promptBiometric(title, subtitle)
            } else {
                promptSimpleConfirm(title, subtitle)
            }
            return if (verified) AuthOutcome(true, false) else AuthOutcome(false, true)
        }

        if (bioAvailable && bioConfigured) {
            val verified = promptBiometric(title, subtitle)
            if (!verified) return AuthOutcome(false, true)

            val unlocked = withContext(Dispatchers.IO) {
                runCatching { TamaCoreClient.unlockWithBiometric(alreadyVerified = true) }.getOrDefault(false)
            }
            if (unlocked) return AuthOutcome(true, false)
        }

        return promptMasterPasswordAndUnlock(title, subtitle)
    }

    private suspend fun promptBiometric(title: String, subtitle: String): Boolean =
        suspendCancellableCoroutine { cont ->
            AndroidBiometricBridge.showPromptOnActivity(this, title, subtitle) { ok ->
                if (cont.isActive) cont.resume(ok)
            }
        }

    private suspend fun promptSimpleConfirm(title: String, subtitle: String): Boolean =
        suspendCancellableCoroutine { cont ->
            if (isFinishing || isDestroyed) {
                cont.resume(false)
                return@suspendCancellableCoroutine
            }
            AlertDialog.Builder(this)
                .setTitle(title)
                .setMessage(subtitle)
                .setPositiveButton("继续") { _, _ -> if (cont.isActive) cont.resume(true) }
                .setNegativeButton("取消") { _, _ -> if (cont.isActive) cont.resume(false) }
                .setOnCancelListener { if (cont.isActive) cont.resume(false) }
                .show()
        }

    private suspend fun promptMasterPasswordAndUnlock(title: String, subtitle: String): AuthOutcome =
        suspendCancellableCoroutine { cont ->
            if (isFinishing || isDestroyed) {
                cont.resume(AuthOutcome(false, true))
                return@suspendCancellableCoroutine
            }
            val density = resources.displayMetrics.density
            val pad = (20 * density).toInt()
            val container = LinearLayout(this).apply {
                orientation = LinearLayout.VERTICAL
                setPadding(pad, pad / 2, pad, 0)
            }
            val errorText = TextView(this).apply {
                visibility = View.GONE
                setTextColor(Color.parseColor("#E53935"))
                setPadding(0, 0, 0, pad / 3)
            }
            val input = EditText(this).apply {
                hint = "请输入 Tama 主密码"
                inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_VARIATION_PASSWORD
                isSingleLine = true
            }
            container.addView(errorText)
            container.addView(input)

            val dialog = AlertDialog.Builder(this)
                .setTitle(title)
                .setMessage(subtitle)
                .setView(container)
                .setPositiveButton("解锁", null)
                .setNegativeButton("取消") { _, _ -> if (cont.isActive) cont.resume(AuthOutcome(false, true)) }
                .setOnCancelListener { if (cont.isActive) cont.resume(AuthOutcome(false, true)) }
                .create()
            dialog.show()

            val positiveBtn = dialog.getButton(AlertDialog.BUTTON_POSITIVE)
            positiveBtn.setOnClickListener {
                val pwd = input.text?.toString().orEmpty()
                if (pwd.isEmpty()) {
                    errorText.text = "请输入主密码"
                    errorText.visibility = View.VISIBLE
                    return@setOnClickListener
                }
                positiveBtn.isEnabled = false
                errorText.visibility = View.GONE
                scope.launch {
                    val result = withContext(Dispatchers.IO) {
                        runCatching { TamaCoreClient.unlock(pwd) }
                    }
                    if (result.isSuccess) {
                        dialog.dismiss()
                        if (cont.isActive) cont.resume(AuthOutcome(true, false))
                    } else {
                        positiveBtn.isEnabled = true
                        errorText.text = result.exceptionOrNull()?.message?.ifBlank { "主密码不正确" } ?: "主密码不正确"
                        errorText.visibility = View.VISIBLE
                    }
                }
            }
        }

    private fun mapCreateError(ex: TamaCoreException): CreateCredentialException = when (ex.code) {
        "CredentialExists" -> CreatePublicKeyCredentialDomException(InvalidStateError(), ex.message)
        "UnsupportedAlgorithm" -> CreatePublicKeyCredentialDomException(NotSupportedError(), ex.message)
        "InvalidParameter" -> CreatePublicKeyCredentialDomException(DataError(), ex.message)
        else -> CreateCredentialUnknownException(ex.message)
    }

    private fun mapGetError(ex: TamaCoreException): GetCredentialException = when (ex.code) {
        "CredentialNotFound" -> NoCredentialException(ex.message)
        "InvalidParameter" -> GetPublicKeyCredentialDomException(DataError(), ex.message)
        else -> GetCredentialUnknownException(ex.message)
    }

    private fun finishCreateError(ex: CreateCredentialException) {
        val data = Intent()
        PendingIntentHandler.setCreateCredentialException(data, ex)
        finishWith(RESULT_OK, data)
    }

    private fun finishGetError(ex: GetCredentialException) {
        val data = Intent()
        PendingIntentHandler.setGetCredentialException(data, ex)
        finishWith(RESULT_OK, data)
    }

    private fun finishWith(resultCode: Int, data: Intent?) {
        runOnUiThread {
            if (isFinishing || isDestroyed) return@runOnUiThread
            if (data != null) setResult(resultCode, data) else setResult(resultCode)
            finish()
        }
    }
}
