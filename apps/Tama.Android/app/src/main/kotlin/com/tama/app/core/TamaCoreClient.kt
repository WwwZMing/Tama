package com.tama.app.core

import android.content.Context
import android.util.Base64
import com.tama.app.platform.AndroidBiometricBridge
import org.json.JSONArray
import org.json.JSONObject
import java.io.File

class TamaCoreException(
    message: String,
    val code: String = "TamaError"
) : RuntimeException(message)

data class CoreVersionInfo(val version: String, val runtime: String, val sqlite: String)
data class AuthStatus(val isSetup: Boolean, val isUnlocked: Boolean, val bioUnlockAllowed: Boolean)
data class CipherSummary(
    val id: String,
    val type: Int,
    val name: String,
    val username: String?,
    val favorite: Boolean,
    val syncStatus: String,
    val uris: List<String> = emptyList(),
    val totp: String? = null,
    val folderId: String? = null,
    val hasPasskey: Boolean = false
) {
    val hasTotp: Boolean get() = !totp.isNullOrBlank()
    val typeLabel: String
        get() = when (type) {
            1 -> "登录"
            2 -> "安全笔记"
            3 -> "银行卡"
            4 -> "身份信息"
            else -> "条目"
        }
}
data class AutofillCredential(
    val id: String,
    val name: String,
    val username: String,
    val password: String,
    val uris: List<String>
)
data class PasskeyEntry(
    val credentialId: String,
    val rpId: String,
    val rpName: String?,
    val userName: String?,
    val counter: Int,
    val source: String
) {
    val isLocal: Boolean get() = source == "local"
}
data class ParsedCreatePasskey(
    val rpId: String,
    val rpName: String,
    val userName: String,
    val userDisplayName: String
)
data class PasskeyCandidate(
    val credentialId: String,
    val rpId: String,
    val rpName: String,
    val userName: String
)
data class BeginGetPasskeysResult(
    val rpId: String,
    val candidates: List<PasskeyCandidate>
)
data class PendingSyncResult(
    val ciphers: Int = 0,
    val folders: Int = 0,
    val total: Int = 0,
    val busy: Boolean = false,
    val unlocked: Boolean = false
)

/**
 * 纯 Kotlin 核心逻辑库客户端（封装对 C# NativeAOT libtama_core.so 的全部垂直切片调用）。
 * 线程安全且幂等，可供 MainActivity、TamaAutofillService、TamaCredentialProviderService 共用。
 */
object TamaCoreClient {
    @Volatile
    private var initialized = false
    private val initLock = Any()

    fun ensureInitialized(context: Context) {
        if (initialized) return
        synchronized(initLock) {
            if (initialized) return
            val appCtx = context.applicationContext
            // 与旧版 .NET Android 数据目录（filesDir/Tama）保持 100% 一致，无缝承接既有加密库
            val dataDir = File(appCtx.filesDir, "Tama").apply { mkdirs() }
            TamaCoreNative.nativeRegisterBiometricBridge(AndroidBiometricBridge(appCtx))
            val rc = TamaCoreNative.nativeInit(dataDir.absolutePath)
            if (rc != 0) {
                throw TamaCoreException("Tama core init failed (rc=$rc)", "InitFailed")
            }
            initialized = true
        }
    }

    fun isUnlocked(): Boolean = if (initialized) TamaCoreNative.nativeIsUnlocked() else false

    fun lock() {
        if (initialized) TamaCoreNative.nativeLock()
    }

    fun flushPendingSync(): PendingSyncResult {
        if (!initialized || !isUnlocked()) return PendingSyncResult(unlocked = false)
        val data = invokeObject("sync/flush_pending")
        return PendingSyncResult(
            ciphers = data.optInt("ciphers", 0),
            folders = data.optInt("folders", 0),
            total = data.optInt("total", 0),
            busy = data.optBoolean("busy", false),
            unlocked = data.optBoolean("unlocked", true)
        )
    }

    fun version(): CoreVersionInfo {
        val data = invokeObject("core/version")
        return CoreVersionInfo(
            version = data.optString("version"),
            runtime = data.optString("runtime"),
            sqlite = data.optString("sqlite")
        )
    }

    // ───────────────────────── Auth & Unlock ─────────────────────────

    fun authStatus(): AuthStatus {
        val data = invokeObject("auth/status")
        return AuthStatus(
            isSetup = data.optBoolean("isSetup"),
            isUnlocked = data.optBoolean("isUnlocked"),
            bioUnlockAllowed = data.optBoolean("bioUnlockAllowed")
        )
    }

    fun setup(password: String) {
        invokeVoid("auth/setup", JSONObject().put("password", password))
    }

    fun unlock(password: String) {
        invokeVoid("auth/unlock", JSONObject().put("password", password))
    }

    fun unlockWithBiometric(alreadyVerified: Boolean): Boolean {
        val data = invokeObject(
            "auth/unlock_biometric",
            JSONObject().put("alreadyVerified", alreadyVerified)
        )
        return data.optBoolean("value", false)
    }

    fun configureBiometric(currentPassword: String, deviceName: String) {
        invokeVoid(
            "vault_access/configure_biometric",
            JSONObject()
                .put("currentPassword", currentPassword)
                .put("deviceName", deviceName)
        )
    }

    // ───────────────────────── Vault & Autofill ─────────────────────────

    fun searchCiphers(query: String? = null, types: List<Int>? = null): List<CipherSummary> {
        val params = JSONObject()
        if (!query.isNullOrEmpty()) params.put("query", query)
        if (!types.isNullOrEmpty()) params.put("types", JSONArray(types))
        val data = invokeObject("vault/search", params)
        val arr = data.optJSONArray("ciphers") ?: return emptyList()
        val result = ArrayList<CipherSummary>(arr.length())
        for (i in 0 until arr.length()) {
            val item = arr.getJSONObject(i)
            val login = item.optJSONObject("login")
            result.add(
                CipherSummary(
                    id = item.optString("id"),
                    type = item.optInt("type", 1),
                    name = item.optString("name"),
                    username = login?.optString("username")?.takeIf { it.isNotEmpty() },
                    favorite = item.optBoolean("favorite"),
                    syncStatus = item.optString("syncStatus", "synced")
                )
            )
        }
        return result
    }

    fun createLoginCipher(
        name: String,
        username: String,
        password: String,
        uri: String? = null,
        notes: String? = null
    ): String {
        val login = JSONObject()
            .put("username", username)
            .put("password", password)
        if (!uri.isNullOrBlank()) {
            login.put("uris", JSONArray().put(uri))
        }
        val params = JSONObject()
            .put("type", 1)
            .put("name", name)
            .put("login", login)
        if (!notes.isNullOrBlank()) params.put("notes", notes)

        val data = invokeObject("vault/create", params)
        return data.optString("id")
    }

    fun autofillSearch(query: String, limit: Int = 3): List<AutofillCredential> {
        if (query.isBlank()) return emptyList()
        val arr = invokeArray(
            "autofill/search",
            JSONObject().put("query", query).put("limit", limit)
        )
        val list = ArrayList<AutofillCredential>(arr.length())
        for (i in 0 until arr.length()) {
            val obj = arr.getJSONObject(i)
            val urisArr = obj.optJSONArray("uris")
            val uris = ArrayList<String>()
            if (urisArr != null) {
                for (j in 0 until urisArr.length()) uris.add(urisArr.optString(j))
            }
            list.add(
                AutofillCredential(
                    id = obj.optString("id"),
                    name = obj.optString("name"),
                    username = obj.optString("username"),
                    password = obj.optString("password"),
                    uris = uris
                )
            )
        }
        return list
    }

    fun autofillSave(username: String, password: String, searchKey: String) {
        invokeVoid(
            "autofill/save",
            JSONObject()
                .put("username", username)
                .put("password", password)
                .put("searchKey", searchKey)
        )
    }

    // ───────────────────────── Native Passkeys ─────────────────────────

    fun listPasskeys(): List<PasskeyEntry> {
        val arr = invokeArray("passkey/list")
        val list = ArrayList<PasskeyEntry>(arr.length())
        for (i in 0 until arr.length()) {
            val obj = arr.getJSONObject(i)
            list.add(
                PasskeyEntry(
                    credentialId = obj.optString("credentialId"),
                    rpId = obj.optString("rpId"),
                    rpName = obj.optString("rpName").takeIf { it.isNotEmpty() },
                    userName = obj.optString("userName").takeIf { it.isNotEmpty() },
                    counter = obj.optInt("counter"),
                    source = obj.optString("source", "local")
                )
            )
        }
        return list
    }

    fun countUnlockedPasskeys(): Int? {
        if (!isUnlocked()) return null
        return runCatching {
            val count = invokeObject("passkey/count").optInt("count", -1)
            if (count >= 0) count else null
        }.getOrNull()
    }

    fun parseCreatePasskey(
        requestJson: String,
        requireChallenge: Boolean,
        fallbackRpId: String?
    ): ParsedCreatePasskey {
        val params = JSONObject()
            .put("requestJson", requestJson)
            .put("requireChallenge", requireChallenge)
        if (!fallbackRpId.isNullOrBlank()) params.put("fallbackRpId", fallbackRpId)
        val data = invokeObject("passkey/parse_create", params)
        return ParsedCreatePasskey(
            rpId = data.optString("rpId"),
            rpName = data.optString("rpName"),
            userName = data.optString("userName"),
            userDisplayName = data.optString("userDisplayName")
        )
    }

    fun parseGetPasskeyRpId(
        requestJson: String,
        requireChallenge: Boolean,
        fallbackRpId: String?
    ): String {
        val params = JSONObject()
            .put("requestJson", requestJson)
            .put("requireChallenge", requireChallenge)
        if (!fallbackRpId.isNullOrBlank()) params.put("fallbackRpId", fallbackRpId)
        return invokeObject("passkey/parse_get", params).optString("rpId")
    }

    fun beginGetPasskeys(requestJson: String, fallbackRpId: String?): BeginGetPasskeysResult {
        val params = JSONObject().put("requestJson", requestJson)
        if (!fallbackRpId.isNullOrBlank()) params.put("fallbackRpId", fallbackRpId)
        val data = invokeObject("passkey/begin_get", params)
        val arr = data.optJSONArray("candidates") ?: JSONArray()
        val list = ArrayList<PasskeyCandidate>(arr.length())
        for (i in 0 until arr.length()) {
            val item = arr.getJSONObject(i)
            list.add(
                PasskeyCandidate(
                    credentialId = item.optString("credentialId"),
                    rpId = item.optString("rpId"),
                    rpName = item.optString("rpName"),
                    userName = item.optString("userName")
                )
            )
        }
        return BeginGetPasskeysResult(rpId = data.optString("rpId"), candidates = list)
    }

    fun createPasskeyJson(
        requestJson: String,
        origin: String,
        androidPackageName: String?,
        clientDataHash: ByteArray?
    ): String {
        val params = JSONObject()
            .put("requestJson", requestJson)
            .put("origin", origin)
        if (!androidPackageName.isNullOrBlank()) params.put("androidPackageName", androidPackageName)
        if (clientDataHash != null && clientDataHash.isNotEmpty()) {
            params.put("clientDataHashBase64", Base64.encodeToString(clientDataHash, Base64.NO_WRAP))
        }
        return invokeObject("passkey/create_json", params).optString("responseJson")
    }

    fun getPasskeyJson(
        requestJson: String,
        origin: String,
        androidPackageName: String?,
        clientDataHash: ByteArray?,
        selectedCredentialId: String?
    ): String {
        val params = JSONObject()
            .put("requestJson", requestJson)
            .put("origin", origin)
        if (!androidPackageName.isNullOrBlank()) params.put("androidPackageName", androidPackageName)
        if (clientDataHash != null && clientDataHash.isNotEmpty()) {
            params.put("clientDataHashBase64", Base64.encodeToString(clientDataHash, Base64.NO_WRAP))
        }
        if (!selectedCredentialId.isNullOrBlank()) params.put("selectedCredentialId", selectedCredentialId)
        return invokeObject("passkey/get_json", params).optString("responseJson")
    }

    fun formatAndroidApkOrigin(certBytes: ByteArray): String {
        val params = JSONObject()
            .put("signingCertBase64", Base64.encodeToString(certBytes, Base64.NO_WRAP))
        return invokeObject("passkey/format_android_origin", params).optString("value")
    }

    // ───────────────────────── Internal Envelope Helpers ─────────────────────────

    internal fun invokeEnvelope(method: String, params: JSONObject? = null): JSONObject {
        val raw = TamaCoreNative.nativeInvoke(method, params?.toString())
        val env = JSONObject(raw)
        if (!env.optBoolean("ok", false)) {
            val msg = env.optString("error", "Native call '$method' failed")
            val code = env.optString("code", "TamaError")
            throw TamaCoreException(msg, code)
        }
        return env
    }

    internal fun invokeAny(method: String, params: JSONObject? = null): Any? {
        val env = invokeEnvelope(method, params)
        return if (env.isNull("data")) null else env.opt("data")
    }

    internal fun invokeVoid(method: String, params: JSONObject? = null) {
        invokeEnvelope(method, params)
    }

    internal fun invokeObject(method: String, params: JSONObject? = null): JSONObject {
        val env = invokeEnvelope(method, params)
        return env.optJSONObject("data") ?: JSONObject()
    }

    internal fun invokeArray(method: String, params: JSONObject? = null): JSONArray {
        val env = invokeEnvelope(method, params)
        return env.optJSONArray("data") ?: JSONArray()
    }
}
