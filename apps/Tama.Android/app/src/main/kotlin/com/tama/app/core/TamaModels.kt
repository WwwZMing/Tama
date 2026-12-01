package com.tama.app.core

import org.json.JSONArray
import org.json.JSONObject

typealias PasskeyItem = PasskeyEntry

data class VaultAccessStatus(
    val hasRecovery: Boolean = false,
    val recoveryCreatedAt: String? = null,
    val hasRecoveryPassphrase: Boolean = false,
    val recoveryPassphraseCreatedAt: String? = null,
    val passkeyAvailable: Boolean = false,
    val passkeyConfigured: Boolean = false,
    val hasDeviceShare: Boolean = false,
    val trustedDeviceCount: Int = 0,
    val offlineTrustedDeviceCount: Int = 0
)

data class PlatformInfo(
    val dataDir: String = "",
    val biometricAvailable: Boolean = false,
    val biometricConfigured: Boolean = false,
    val nativePasskeyStatus: String = "",
    val sdkInt: Int = 0,
    val deviceModel: String = "Android"
)

data class TamaUiPrefs(
    val themeMode: String = "system", // "system" | "dark" | "light"
    val autoLockMinutes: Int = 5, // 0 = never
    val lockOnScreenOff: Boolean = true,
    val autoBioPrompt: Boolean = true,
    val preventScreenshots: Boolean = true,
    val genLength: Int = 20,
    val genUppercase: Boolean = true,
    val genLowercase: Boolean = true,
    val genNumbers: Boolean = true,
    val genSymbols: Boolean = true
)

data class PickedFile(
    val fileName: String,
    val base64: String
)

data class CipherCardData(
    val cardholderName: String? = null,
    val number: String? = null,
    val brand: String? = null,
    val expMonth: String? = null,
    val expYear: String? = null,
    val code: String? = null
) {
    fun toJson(): JSONObject = JSONObject().apply {
        if (!cardholderName.isNullOrEmpty()) put("cardholderName", cardholderName)
        if (!number.isNullOrEmpty()) put("number", number)
        if (!brand.isNullOrEmpty()) put("brand", brand)
        if (!expMonth.isNullOrEmpty()) put("expMonth", expMonth)
        if (!expYear.isNullOrEmpty()) put("expYear", expYear)
        if (!code.isNullOrEmpty()) put("code", code)
    }
}

data class CipherIdentityData(
    val firstName: String? = null,
    val lastName: String? = null,
    val email: String? = null,
    val phone: String? = null,
    val address: String? = null,
    val ssn: String? = null,
    val username: String? = null
) {
    fun toJson(): JSONObject = JSONObject().apply {
        if (!firstName.isNullOrEmpty()) put("firstName", firstName)
        if (!lastName.isNullOrEmpty()) put("lastName", lastName)
        if (!email.isNullOrEmpty()) put("email", email)
        if (!phone.isNullOrEmpty()) put("phone", phone)
        if (!address.isNullOrEmpty()) put("address", address)
        if (!ssn.isNullOrEmpty()) put("ssn", ssn)
        if (!username.isNullOrEmpty()) put("username", username)
    }
}

data class CipherFieldData(
    val name: String,
    val value: String? = null,
    val type: Int = 0,
    val hidden: Boolean = false
)

data class CipherDetail(
    val id: String,
    val type: Int,
    val name: String,
    val notes: String? = null,
    val favorite: Boolean = false,
    val folderId: String? = null,
    val username: String? = null,
    val password: String? = null,
    val uris: List<String> = emptyList(),
    val totp: String? = null,
    val card: CipherCardData? = null,
    val identity: CipherIdentityData? = null,
    val fields: List<CipherFieldData> = emptyList(),
    val syncStatus: String = "synced"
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

data class CipherSearchFacets(
    val total: Int = 0,
    val types: Map<Int, Int> = emptyMap(),
    val folders: Map<String, Int> = emptyMap(),
    val hasTotp: Int = 0,
    val hasPasskey: Int = 0,
    val favorite: Int = 0
)

data class CipherSearchResult(
    val ciphers: List<CipherSummary> = emptyList(),
    val facets: CipherSearchFacets = CipherSearchFacets()
)

data class FolderItem(
    val id: String,
    val name: String,
    val syncStatus: String = "synced"
)

data class PasskeyImportResult(
    val imported: Int = 0,
    val skipped: Int = 0,
    val failed: Int = 0,
    val warnings: List<String> = emptyList()
)

data class PasswordStrength(
    val score: Int = 0,
    val label: String = "Weak",
    val suggestions: List<String> = emptyList()
)

data class TotpNow(
    val code: String = "",
    val secondsRemaining: Int = 0,
    val period: Int = 30
) {
    val formatted: String
        get() = if (code.length == 6) "${code.substring(0, 3)} ${code.substring(3)}" else code
    val progress: Float
        get() = if (period > 0) (secondsRemaining.toFloat() / period.toFloat()).coerceIn(0f, 1f) else 0f
    val isExpiring: Boolean
        get() = secondsRemaining <= 5
}

data class SecurityIssue(
    val cipherId: String,
    val cipherName: String,
    val type: String, // weak / reused / breached / no2fa / unsecure
    val severity: String, // critical / high / medium / low
    val description: String
) {
    val typeLabel: String
        get() = when (type) {
            "breached" -> "撞库泄露"
            "weak" -> "弱密码"
            "reused" -> "重复使用"
            "no2fa" -> "未开 2FA"
            "unsecure" -> "不安全链接"
            else -> type
        }
}

data class WatchtowerStats(
    val totalItems: Int = 0,
    val weakPasswords: Int = 0,
    val reusedPasswords: Int = 0,
    val breachedPasswords: Int = 0,
    val no2Fa: Int = 0,
    val unsecure: Int = 0
)

data class WatchtowerReport(
    val score: Double = 100.0,
    val issues: List<SecurityIssue> = emptyList(),
    val stats: WatchtowerStats = WatchtowerStats()
)

data class AccountSummary(
    val id: String,
    val email: String,
    val type: String = "bitwarden",
    val serverUrl: String? = null,
    val hasToken: Boolean = false,
    val createdAt: String = ""
)

data class BitwardenLoginResult(
    val requiresTwoFactor: Boolean = false,
    val requiresNewDeviceVerification: Boolean = false,
    val twoFactorProviders: Map<Int, String> = emptyMap()
)

data class VaultSyncResult(
    val imported: Int = 0,
    val updated: Int = 0,
    val removed: Int = 0,
    val unchanged: Int = 0,
    val skipped: Int = 0,
    val busy: Boolean = false
) {
    val totalChanges: Int get() = imported + updated + removed
}

data class VaultExportPayload(
    val fileName: String,
    val json: String,
    val count: Int
)

data class VaultImportPreview(
    val isTamaVault: Boolean,
    val format: String? = null,
    val version: Int = 0,
    val error: String? = null,
    val total: Int = 0,
    val types: Map<String, Int> = emptyMap(),
    val folders: List<String> = emptyList(),
    val passkeys: Int = 0
)

data class UnifiedImportPreview(
    val format: String = "", // "tama-json" | "bitwarden-json"
    val formatLabel: String = "",
    val version: Int = 0,
    val error: String? = null,
    val totalCiphers: Int = 0,
    val types: Map<String, Int> = emptyMap(),
    val folders: List<String> = emptyList(),
    val passkeys: Int = 0
)

data class VaultImportResult(
    val imported: Int = 0,
    val skipped: Int = 0,
    val foldersCreated: Int = 0,
    val passkeysImported: Int = 0,
    val warnings: List<String> = emptyList()
)

data class KdbxGroup(
    val name: String,
    val entryCount: Int
)

data class ClockSnapshot(
    val networkUtc: String = "",
    val localUtc: String = "",
    val skewSeconds: Double = 0.0,
    val checkedAt: String = "",
    val sources: Int = 0,
    val isDrifted: Boolean = false
)

data class RecoveryKit(
    val shares: List<String> = emptyList(),
    val envelopeJson: String = ""
)

data class PairedTrustedDevice(
    val id: String,
    val side: Int, // 0=AuthorizedDevice, 1=SavedRecoveryLink
    val name: String,
    val pairedAt: String
)

data class TrustedDevicePairingOffer(
    val offerId: String,
    val qrPayload: String,
    val pairingCode: String,
    val mutualCode: String,
    val expiresAt: String
)

data class TrustedDeviceImportResult(
    val linkId: String,
    val sourceDeviceName: String,
    val mutualCode: String
)

data class TrustedDeviceLoginPrompt(
    val linkId: String,
    val sourceDeviceId: String,
    val sourceDeviceName: String
)

data class TrustedDeviceRecoveryCode(
    val linkId: String,
    val sourceDeviceName: String,
    val code: String
)

// ───────────────────────── JSON Parsing Helpers ─────────────────────────

internal fun JSONObject.optStringOrNull(key: String): String? {
    if (!has(key) || isNull(key)) return null
    val v = optString(key, "")
    return v.ifEmpty { null }
}

internal fun JSONArray?.toStringList(): List<String> {
    if (this == null) return emptyList()
    val result = ArrayList<String>(length())
    for (i in 0 until length()) {
        if (!isNull(i)) result.add(optString(i))
    }
    return result
}

internal fun parseCipherSummary(obj: JSONObject): CipherSummary {
    val login = obj.optJSONObject("login")
    return CipherSummary(
        id = obj.optString("id"),
        type = obj.optInt("type", 1),
        name = obj.optString("name"),
        username = login?.optStringOrNull("username"),
        favorite = obj.optBoolean("favorite", false),
        syncStatus = obj.optString("syncStatus", "synced"),
        uris = login?.optJSONArray("uris").toStringList(),
        totp = login?.optStringOrNull("totp"),
        folderId = obj.optStringOrNull("folderId"),
        hasPasskey = obj.optBoolean("hasPasskey", false)
    )
}

internal fun parseCipherCard(obj: JSONObject): CipherCardData = CipherCardData(
    cardholderName = obj.optStringOrNull("cardholderName"),
    number = obj.optStringOrNull("number"),
    brand = obj.optStringOrNull("brand"),
    expMonth = obj.optStringOrNull("expMonth"),
    expYear = obj.optStringOrNull("expYear"),
    code = obj.optStringOrNull("code")
)

internal fun parseCipherIdentity(obj: JSONObject): CipherIdentityData = CipherIdentityData(
    firstName = obj.optStringOrNull("firstName"),
    lastName = obj.optStringOrNull("lastName"),
    email = obj.optStringOrNull("email"),
    phone = obj.optStringOrNull("phone"),
    address = obj.optStringOrNull("address"),
    ssn = obj.optStringOrNull("ssn"),
    username = obj.optStringOrNull("username")
)

internal fun parseCipherDetail(obj: JSONObject): CipherDetail {
    val login = obj.optJSONObject("login")
    val cardObj = obj.optJSONObject("card")
    val idObj = obj.optJSONObject("identity")
    val rawFields = obj.optJSONArray("fields")
    val fields = buildList {
        if (rawFields != null) {
            for (i in 0 until rawFields.length()) {
                val f = rawFields.optJSONObject(i) ?: continue
                add(
                    CipherFieldData(
                        name = f.optString("name"),
                        value = f.optStringOrNull("value"),
                        type = f.optInt("type", 0),
                        hidden = f.optBoolean("hidden", false)
                    )
                )
            }
        }
    }
    return CipherDetail(
        id = obj.optString("id"),
        type = obj.optInt("type", 1),
        name = obj.optString("name"),
        notes = obj.optStringOrNull("notes"),
        favorite = obj.optBoolean("favorite", false),
        folderId = obj.optStringOrNull("folderId"),
        username = login?.optStringOrNull("username"),
        password = login?.optStringOrNull("password"),
        uris = login?.optJSONArray("uris").toStringList(),
        totp = login?.optStringOrNull("totp"),
        card = cardObj?.let(::parseCipherCard),
        identity = idObj?.let(::parseCipherIdentity),
        fields = fields,
        syncStatus = obj.optString("syncStatus", "synced")
    )
}

internal fun parseCipherFacets(obj: JSONObject?): CipherSearchFacets {
    if (obj == null) return CipherSearchFacets()
    val types = LinkedHashMap<Int, Int>()
    val rawTypes = obj.opt("types")
    if (rawTypes is JSONArray) {
        for (i in 0 until rawTypes.length()) {
            val e = rawTypes.optJSONObject(i) ?: continue
            types[e.optInt("type")] = e.optInt("count", 0)
        }
    } else if (rawTypes is JSONObject) {
        val keys = rawTypes.keys()
        while (keys.hasNext()) {
            val k = keys.next()
            k.toIntOrNull()?.let { types[it] = rawTypes.optInt(k, 0) }
        }
    }

    val folders = LinkedHashMap<String, Int>()
    val rawFolders = obj.opt("folders")
    if (rawFolders is JSONArray) {
        for (i in 0 until rawFolders.length()) {
            val e = rawFolders.optJSONObject(i) ?: continue
            folders[e.optString("id")] = e.optInt("count", 0)
        }
    } else if (rawFolders is JSONObject) {
        val keys = rawFolders.keys()
        while (keys.hasNext()) {
            val k = keys.next()
            folders[k] = rawFolders.optInt(k, 0)
        }
    }

    return CipherSearchFacets(
        total = obj.optInt("total", 0),
        types = types,
        folders = folders,
        hasTotp = if (obj.has("totpCount")) obj.optInt("totpCount", 0) else obj.optInt("hasTotp", 0),
        hasPasskey = if (obj.has("passkeyCount")) obj.optInt("passkeyCount", 0) else obj.optInt("hasPasskey", 0),
        favorite = obj.optInt("favorite", 0)
    )
}
