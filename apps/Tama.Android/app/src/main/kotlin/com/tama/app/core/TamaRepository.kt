package com.tama.app.core

import com.tama.app.platform.AndroidPlatformHost
import com.tama.app.sync.PendingSyncScheduler
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.withContext
import org.json.JSONArray
import org.json.JSONObject

/**
 * 纯 Kotlin 业务门面：通过 JNI 直连进程内 C# NativeAOT libtama_core.so，
 * 并统一封装平台能力（剪贴板/SAF/生物识别/系统设置/偏好）。所有原生调用均在 Dispatchers.IO 执行。
 */
class TamaRepository(val host: AndroidPlatformHost) {
    private val _platformInfo = MutableStateFlow(PlatformInfo())
    val platformInfo: StateFlow<PlatformInfo> = _platformInfo.asStateFlow()

    private val _coreVersion = MutableStateFlow<CoreVersionInfo?>(null)
    val coreVersion: StateFlow<CoreVersionInfo?> = _coreVersion.asStateFlow()

    private val _prefs = MutableStateFlow(TamaUiPrefs())
    val prefs: StateFlow<TamaUiPrefs> = _prefs.asStateFlow()

    suspend fun initialize() = withContext(Dispatchers.IO) {
        _platformInfo.value = host.getPlatformInfo()
        _prefs.value = host.getPrefs()
        _coreVersion.value = TamaCoreClient.version()
    }

    suspend fun refreshPlatformInfo() = withContext(Dispatchers.IO) {
        _platformInfo.value = host.getPlatformInfo()
    }

    fun updatePrefs(next: TamaUiPrefs) {
        _prefs.value = next
        host.savePrefs(next)
    }

    // ───────────────────── Auth & Unlock ─────────────────────

    suspend fun getAuthStatus(): AuthStatus = withContext(Dispatchers.IO) {
        TamaCoreClient.authStatus()
    }

    suspend fun getVaultAccessStatus(): VaultAccessStatus = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject("vault_access/status")
        VaultAccessStatus(
            hasRecovery = data.optBoolean("hasRecovery", false),
            recoveryCreatedAt = data.optStringOrNull("recoveryCreatedAt"),
            hasRecoveryPassphrase = data.optBoolean("hasRecoveryPassphrase", false),
            recoveryPassphraseCreatedAt = data.optStringOrNull("recoveryPassphraseCreatedAt"),
            passkeyAvailable = data.optBoolean("passkeyAvailable", false),
            passkeyConfigured = data.optBoolean("passkeyConfigured", false),
            hasDeviceShare = data.optBoolean("hasDeviceShare", false),
            trustedDeviceCount = data.optInt("trustedDeviceCount", 0),
            offlineTrustedDeviceCount = data.optInt("offlineTrustedDeviceCount", 0)
        )
    }

    suspend fun setup(password: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.setup(password)
        _platformInfo.value = host.getPlatformInfo()
    }

    suspend fun unlock(password: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.unlock(password)
        _platformInfo.value = host.getPlatformInfo()
    }

    suspend fun unlockBiometric(alreadyVerified: Boolean = false): Boolean = withContext(Dispatchers.IO) {
        TamaCoreClient.unlockWithBiometric(alreadyVerified)
    }

    suspend fun lock() = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid("auth/lock")
        host.clearClipboard()
    }

    suspend fun configureBiometric(currentPassword: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.configureBiometric(currentPassword, _platformInfo.value.deviceModel)
        _platformInfo.value = host.getPlatformInfo()
    }

    suspend fun clearBiometric() = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid("vault_access/clear_biometric")
        _platformInfo.value = host.getPlatformInfo()
    }

    // ───────────────────── Recovery & Trusted Devices ─────────────────────

    suspend fun setRecoveryPassphrase(passphrase: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid("vault_access/set_passphrase", JSONObject().put("passphrase", passphrase))
    }

    suspend fun clearRecoveryPassphrase() = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid("vault_access/clear_passphrase")
    }

    suspend fun recoverWithPassphrase(passphrase: String, newPassword: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid(
            "vault_access/recover_passphrase",
            JSONObject().put("passphrase", passphrase).put("newPassword", newPassword)
        )
        _platformInfo.value = host.getPlatformInfo()
    }

    suspend fun createRecoveryKit(): RecoveryKit = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject("vault_access/create_recovery_kit")
        RecoveryKit(
            shares = data.optJSONArray("shares").toStringList(),
            envelopeJson = data.optString("envelopeJson")
        )
    }

    suspend fun commitRecoveryKit(envelopeJson: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid(
            "vault_access/commit_recovery_kit",
            JSONObject().put("envelopeJson", envelopeJson)
        )
    }

    suspend fun recoverWithShares(firstShare: String, secondShare: String, newPassword: String) =
        withContext(Dispatchers.IO) {
            TamaCoreClient.invokeVoid(
                "vault_access/recover",
                JSONObject()
                    .put("firstShare", firstShare)
                    .put("secondShare", secondShare)
                    .put("newPassword", newPassword)
            )
            _platformInfo.value = host.getPlatformInfo()
        }

    suspend fun listPairedDevices(): List<PairedTrustedDevice> = withContext(Dispatchers.IO) {
        val arr = TamaCoreClient.invokeArray("vault_access/paired_devices")
        buildList(arr.length()) {
            for (i in 0 until arr.length()) {
                val o = arr.optJSONObject(i) ?: continue
                add(
                    PairedTrustedDevice(
                        id = o.optString("id"),
                        side = o.optInt("side", 0),
                        name = o.optString("name"),
                        pairedAt = o.optString("pairedAt")
                    )
                )
            }
        }
    }

    suspend fun removePairedDevice(id: String, side: Int) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid(
            "vault_access/remove_paired_device",
            JSONObject().put("id", id).put("side", side)
        )
    }

    suspend fun createPairingOffer(): TrustedDevicePairingOffer = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject(
            "vault_access/create_pairing_offer",
            JSONObject().put("deviceName", _platformInfo.value.deviceModel)
        )
        TrustedDevicePairingOffer(
            offerId = data.optString("offerId"),
            qrPayload = data.optString("qrPayload"),
            pairingCode = data.optString("pairingCode"),
            mutualCode = data.optString("mutualCode"),
            expiresAt = data.optString("expiresAt")
        )
    }

    suspend fun commitPairing(offerId: String, mutualCode: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid(
            "vault_access/commit_pairing",
            JSONObject().put("offerId", offerId).put("mutualCode", mutualCode)
        )
    }

    suspend fun cancelPairing(offerId: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid("vault_access/cancel_pairing", JSONObject().put("id", offerId))
    }

    suspend fun importPairing(qrPayload: String, pairingCode: String): TrustedDeviceImportResult =
        withContext(Dispatchers.IO) {
            val data = TamaCoreClient.invokeObject(
                "vault_access/import_pairing",
                JSONObject().put("qrPayload", qrPayload).put("pairingCode", pairingCode)
            )
            TrustedDeviceImportResult(
                linkId = data.optString("linkId"),
                sourceDeviceName = data.optString("sourceDeviceName"),
                mutualCode = data.optString("mutualCode")
            )
        }

    suspend fun readLoginRequest(qrPayload: String): TrustedDeviceLoginPrompt = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject(
            "vault_access/read_login_request",
            JSONObject().put("qrPayload", qrPayload)
        )
        TrustedDeviceLoginPrompt(
            linkId = data.optString("linkId"),
            sourceDeviceId = data.optString("sourceDeviceId"),
            sourceDeviceName = data.optString("sourceDeviceName")
        )
    }

    suspend fun revealRecoveryCode(linkId: String): TrustedDeviceRecoveryCode = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject(
            "vault_access/reveal_recovery_code",
            JSONObject().put("id", linkId)
        )
        TrustedDeviceRecoveryCode(
            linkId = data.optString("linkId"),
            sourceDeviceName = data.optString("sourceDeviceName"),
            code = data.optString("code")
        )
    }

    suspend fun unlockWithTrustedCode(loginCode: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid(
            "vault_access/unlock_trusted_code",
            JSONObject().put("loginCode", loginCode)
        )
        _platformInfo.value = host.getPlatformInfo()
    }

    // ───────────────────── Vault CRUD & Faceted Search ─────────────────────

    suspend fun searchVault(
        query: String? = null,
        types: List<Int>? = null,
        folderIds: List<String>? = null,
        favoriteOnly: Boolean? = null,
        hasTotp: Boolean? = null,
        hasPasskey: Boolean? = null
    ): CipherSearchResult = withContext(Dispatchers.IO) {
        val params = JSONObject()
        if (!query.isNullOrBlank()) params.put("query", query.trim())
        if (!types.isNullOrEmpty()) params.put("types", JSONArray(types))
        if (!folderIds.isNullOrEmpty()) params.put("folderIds", JSONArray(folderIds))
        if (favoriteOnly == true) params.put("favorite", true)
        if (hasTotp == true) params.put("hasTotp", true)
        if (hasPasskey == true) params.put("hasPasskey", true)

        val data = TamaCoreClient.invokeObject("vault/search", params)
        val arr = data.optJSONArray("ciphers")
        val ciphers = buildList {
            if (arr != null) {
                for (i in 0 until arr.length()) {
                    arr.optJSONObject(i)?.let { add(parseCipherSummary(it)) }
                }
            }
        }
        CipherSearchResult(
            ciphers = ciphers,
            facets = parseCipherFacets(data.optJSONObject("facets"))
        )
    }

    suspend fun getCipher(id: String): CipherDetail? = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeAny("vault/get", JSONObject().put("id", id))
        if (data is JSONObject) parseCipherDetail(data) else null
    }

    suspend fun createCipher(
        type: Int,
        name: String,
        username: String? = null,
        password: String? = null,
        uri: String? = null,
        totp: String? = null,
        notes: String? = null,
        folderId: String? = null,
        favorite: Boolean = false,
        card: CipherCardData? = null,
        identity: CipherIdentityData? = null
    ): String = withContext(Dispatchers.IO) {
        val payload = buildCipherPayload(
            id = null, type = type, name = name, username = username, password = password,
            uri = uri, totp = totp, notes = notes, folderId = folderId, favorite = favorite,
            card = card, identity = identity
        )
        val id = TamaCoreClient.invokeObject("vault/create", payload).optString("id")
        schedulePendingSync()
        id
    }

    suspend fun updateCipher(
        id: String,
        type: Int,
        name: String,
        username: String? = null,
        password: String? = null,
        uri: String? = null,
        totp: String? = null,
        notes: String? = null,
        folderId: String? = null,
        favorite: Boolean = false,
        card: CipherCardData? = null,
        identity: CipherIdentityData? = null
    ) = withContext(Dispatchers.IO) {
        val payload = buildCipherPayload(
            id = id, type = type, name = name, username = username, password = password,
            uri = uri, totp = totp, notes = notes, folderId = folderId, favorite = favorite,
            card = card, identity = identity
        )
        TamaCoreClient.invokeVoid("vault/update", payload)
        schedulePendingSync()
    }

    private fun buildCipherPayload(
        id: String?,
        type: Int,
        name: String,
        username: String?,
        password: String?,
        uri: String?,
        totp: String?,
        notes: String?,
        folderId: String?,
        favorite: Boolean,
        card: CipherCardData?,
        identity: CipherIdentityData?
    ): JSONObject = JSONObject().apply {
        if (!id.isNullOrEmpty()) put("id", id)
        put("type", type)
        put("name", name)
        put("favorite", favorite)
        if (!notes.isNullOrEmpty()) put("notes", notes)
        if (!folderId.isNullOrEmpty()) put("folderId", folderId)
        when (type) {
            1 -> put("login", JSONObject().apply {
                if (!username.isNullOrEmpty()) put("username", username)
                if (!password.isNullOrEmpty()) put("password", password)
                if (!totp.isNullOrEmpty()) put("totp", totp)
                if (!uri.isNullOrEmpty()) put("uris", JSONArray().put(uri))
            })
            3 -> if (card != null) put("card", card.toJson())
            4 -> if (identity != null) put("identity", identity.toJson())
        }
    }

    suspend fun setFavorite(id: String, favorite: Boolean) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid("vault/set_favorite", JSONObject().put("id", id).put("favorite", favorite))
        schedulePendingSync()
    }

    suspend fun deleteCipher(id: String, softDelete: Boolean = false) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid("vault/delete", JSONObject().put("id", id).put("softDelete", softDelete))
        schedulePendingSync()
    }

    // ───────────────────── Folders ─────────────────────

    suspend fun listFolders(): List<FolderItem> = withContext(Dispatchers.IO) {
        val arr = TamaCoreClient.invokeArray("folder/list")
        buildList(arr.length()) {
            for (i in 0 until arr.length()) {
                val o = arr.optJSONObject(i) ?: continue
                add(
                    FolderItem(
                        id = o.optString("id"),
                        name = o.optString("name"),
                        syncStatus = o.optString("syncStatus", "synced")
                    )
                )
            }
        }
    }

    suspend fun createFolder(name: String): FolderItem = withContext(Dispatchers.IO) {
        val o = TamaCoreClient.invokeObject("folder/create", JSONObject().put("name", name))
        schedulePendingSync()
        FolderItem(id = o.optString("id"), name = o.optString("name"), syncStatus = o.optString("syncStatus", "synced"))
    }

    suspend fun renameFolder(id: String, name: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid("folder/rename", JSONObject().put("id", id).put("name", name))
        schedulePendingSync()
    }

    suspend fun deleteFolder(id: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid("folder/delete", JSONObject().put("id", id))
        schedulePendingSync()
    }

    // ───────────────────── Passwords & TOTP ─────────────────────

    suspend fun generatePassword(
        length: Int = 16,
        uppercase: Boolean = true,
        lowercase: Boolean = true,
        numbers: Boolean = true,
        symbols: Boolean = true
    ): String = withContext(Dispatchers.IO) {
        val params = JSONObject()
            .put("length", length)
            .put(
                "options",
                JSONObject()
                    .put("uppercase", uppercase)
                    .put("lowercase", lowercase)
                    .put("numbers", numbers)
                    .put("symbols", symbols)
            )
        TamaCoreClient.invokeObject("password/generate", params).optString("password")
    }

    suspend fun checkStrength(password: String): PasswordStrength = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject("password/strength", JSONObject().put("password", password))
        PasswordStrength(
            score = data.optInt("score", 0),
            label = data.optString("label", "Weak"),
            suggestions = data.optJSONArray("suggestions").toStringList()
        )
    }

    suspend fun getTotp(secret: String): TotpNow = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject("password/totp", JSONObject().put("secret", secret))
        TotpNow(
            code = data.optString("code"),
            secondsRemaining = data.optInt("secondsRemaining", 0),
            period = data.optInt("period", 30)
        )
    }

    // ───────────────────── Watchtower ─────────────────────

    suspend fun getWatchtowerReport(forceRefresh: Boolean = false): WatchtowerReport = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject("watchtower/report", JSONObject().put("forceRefresh", forceRefresh))
        val issuesArr = data.optJSONArray("issues")
        val issues = buildList {
            if (issuesArr != null) {
                for (i in 0 until issuesArr.length()) {
                    val o = issuesArr.optJSONObject(i) ?: continue
                    add(
                        SecurityIssue(
                            cipherId = o.optString("cipherId"),
                            cipherName = o.optString("cipherName"),
                            type = o.optString("type"),
                            severity = o.optString("severity", "medium"),
                            description = o.optString("description")
                        )
                    )
                }
            }
        }
        val statsObj = data.optJSONObject("stats") ?: JSONObject()
        WatchtowerReport(
            score = data.optDouble("score", 100.0),
            issues = issues,
            stats = WatchtowerStats(
                totalItems = statsObj.optInt("totalItems", 0),
                weakPasswords = statsObj.optInt("weakPasswords", 0),
                reusedPasswords = statsObj.optInt("reusedPasswords", 0),
                breachedPasswords = statsObj.optInt("breachedPasswords", 0),
                no2Fa = statsObj.optInt("no2Fa", 0),
                unsecure = statsObj.optInt("unsecure", 0)
            )
        )
    }

    // ───────────────────── Accounts & Sync ─────────────────────

    suspend fun listAccounts(): List<AccountSummary> = withContext(Dispatchers.IO) {
        val arr = TamaCoreClient.invokeArray("account/list")
        buildList(arr.length()) {
            for (i in 0 until arr.length()) {
                val o = arr.optJSONObject(i) ?: continue
                add(
                    AccountSummary(
                        id = o.optString("id"),
                        email = o.optString("email"),
                        type = o.optString("type", "bitwarden"),
                        serverUrl = o.optStringOrNull("serverUrl"),
                        hasToken = o.optBoolean("hasToken", false),
                        createdAt = o.optString("createdAt")
                    )
                )
            }
        }
    }

    suspend fun loginBitwarden(
        email: String,
        masterPassword: String,
        twoFactorCode: String? = null,
        twoFactorProvider: Int? = null,
        newDeviceVerification: Boolean = false
    ): BitwardenLoginResult = withContext(Dispatchers.IO) {
        val params = JSONObject()
            .put("email", email)
            .put("masterPassword", masterPassword)
            .put("newDeviceVerification", newDeviceVerification)
        if (!twoFactorCode.isNullOrEmpty()) params.put("twoFactorCode", twoFactorCode)
        if (twoFactorProvider != null) params.put("twoFactorProvider", twoFactorProvider)

        val data = TamaCoreClient.invokeObject("account/login", params)
        val rawProviders = data.optJSONObject("twoFactorProviders")
        val providers = LinkedHashMap<Int, String>()
        if (rawProviders != null) {
            val keys = rawProviders.keys()
            while (keys.hasNext()) {
                val k = keys.next()
                k.toIntOrNull()?.let { providers[it] = rawProviders.optString(k) }
            }
        }
        val requiresNewDevice = data.optBoolean("requiresNewDeviceVerification", false)
        BitwardenLoginResult(
            requiresTwoFactor = providers.isNotEmpty() || requiresNewDevice,
            requiresNewDeviceVerification = requiresNewDevice,
            twoFactorProviders = providers
        )
    }

    suspend fun syncAccount(accountId: String): VaultSyncResult = withContext(Dispatchers.IO) {
        // 先推离线写入队列，再拉云端快照，确保本地修改不被远端旧态覆盖
        runCatching { TamaCoreClient.flushPendingSync() }
        val data = TamaCoreClient.invokeObject("account/sync", JSONObject().put("accountId", accountId))
        VaultSyncResult(
            imported = data.optInt("imported", 0),
            updated = data.optInt("updated", 0),
            removed = data.optInt("removed", 0),
            unchanged = data.optInt("unchanged", 0),
            skipped = data.optInt("skipped", 0),
            busy = data.optBoolean("busy", false)
        )
    }

    suspend fun flushPendingSync(): PendingSyncResult = withContext(Dispatchers.IO) {
        TamaCoreClient.flushPendingSync()
    }

    fun schedulePendingSync() {
        PendingSyncScheduler.enqueue(host.appContext)
    }

    suspend fun deleteAccount(accountId: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid("account/delete", JSONObject().put("accountId", accountId))
    }

    // ───────────────────── Passkeys ─────────────────────

    suspend fun listPasskeys(): List<PasskeyItem> = withContext(Dispatchers.IO) {
        TamaCoreClient.listPasskeys()
    }

    suspend fun deletePasskey(credentialId: String) = withContext(Dispatchers.IO) {
        TamaCoreClient.invokeVoid("passkey/delete", JSONObject().put("credentialId", credentialId))
    }

    suspend fun adoptSyncedPasskeys(credentialId: String? = null): PasskeyImportResult = withContext(Dispatchers.IO) {
        val params = JSONObject().apply {
            if (!credentialId.isNullOrEmpty()) put("credentialId", credentialId)
        }
        val data = TamaCoreClient.invokeObject("passkey/adopt_synced", params)
        PasskeyImportResult(
            imported = data.optInt("imported", 0),
            skipped = data.optInt("skipped", 0),
            failed = data.optInt("failed", 0),
            warnings = data.optJSONArray("warnings").toStringList()
        )
    }

    suspend fun importPasskeysFromBitwardenJson(fileBase64: String): PasskeyImportResult =
        withContext(Dispatchers.IO) {
            val data = TamaCoreClient.invokeObject(
                "passkey/import_bitwarden_json",
                JSONObject().put("fileBase64", fileBase64)
            )
            PasskeyImportResult(
                imported = data.optInt("imported", 0),
                skipped = data.optInt("skipped", 0),
                failed = data.optInt("failed", 0),
                warnings = data.optJSONArray("warnings").toStringList()
            )
        }

    // ───────────────────── Export / Import / KeePass ─────────────────────

    suspend fun buildTamaExport(): VaultExportPayload = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject("vault/export_tama")
        VaultExportPayload(
            fileName = data.optString("fileName", "tama-export.json"),
            json = data.optString("json", "{}"),
            count = data.optInt("count", 0)
        )
    }

    suspend fun buildBitwardenExport(): VaultExportPayload = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject("vault/export_bitwarden")
        VaultExportPayload(
            fileName = data.optString("fileName", "bitwarden-export.json"),
            json = data.optString("json", "{}"),
            count = data.optInt("count", 0)
        )
    }

    suspend fun previewUnifiedImport(fileBase64: String): UnifiedImportPreview = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject(
            "import/unified_preview",
            JSONObject().put("fileBase64", fileBase64)
        )
        val types = LinkedHashMap<String, Int>()
        val typesArr = data.optJSONArray("types")
        if (typesArr != null) {
            for (i in 0 until typesArr.length()) {
                val t = typesArr.optJSONObject(i) ?: continue
                val k = t.optString("type")
                if (k.isNotEmpty()) types[k] = t.optInt("count", 0)
            }
        }
        UnifiedImportPreview(
            format = data.optString("format"),
            formatLabel = data.optString("formatLabel"),
            version = data.optInt("version", 0),
            error = data.optStringOrNull("error"),
            totalCiphers = data.optInt("totalCiphers", 0),
            types = types,
            folders = data.optJSONArray("folders").toStringList(),
            passkeys = data.optInt("passkeys", 0)
        )
    }

    suspend fun executeUnifiedImport(
        fileBase64: String,
        importCiphers: Boolean = true,
        importPasskeys: Boolean = true,
        restoreFolders: Boolean = true,
        skipDuplicates: Boolean = true
    ): VaultImportResult = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject(
            "import/unified_execute",
            JSONObject()
                .put("fileBase64", fileBase64)
                .put("importCiphers", importCiphers)
                .put("importPasskeys", importPasskeys)
                .put("restoreFolders", restoreFolders)
                .put("skipDuplicates", skipDuplicates)
        )
        val res = VaultImportResult(
            imported = data.optInt("imported", 0),
            skipped = data.optInt("skipped", 0),
            foldersCreated = data.optInt("foldersCreated", 0),
            passkeysImported = data.optInt("passkeysImported", 0),
            warnings = data.optJSONArray("warnings").toStringList()
        )
        if (res.imported > 0 || res.foldersCreated > 0) {
            schedulePendingSync()
        }
        res
    }

    suspend fun previewTamaImport(fileBase64: String): VaultImportPreview = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject(
            "vault/import_preview",
            JSONObject().put("fileBase64", fileBase64)
        )
        val types = LinkedHashMap<String, Int>()
        val typesArr = data.optJSONArray("types")
        if (typesArr != null) {
            for (i in 0 until typesArr.length()) {
                val t = typesArr.optJSONObject(i) ?: continue
                val k = t.optString("type")
                if (k.isNotEmpty()) types[k] = t.optInt("count", 0)
            }
        }
        VaultImportPreview(
            isTamaVault = data.optBoolean("isTamaVault", false),
            format = data.optStringOrNull("format"),
            version = data.optInt("version", 0),
            error = data.optStringOrNull("error"),
            total = data.optInt("total", 0),
            types = types,
            folders = data.optJSONArray("folders").toStringList(),
            passkeys = data.optInt("passkeys", 0)
        )
    }

    suspend fun importTamaBackup(
        fileBase64: String,
        restoreFolders: Boolean = true,
        skipDuplicates: Boolean = true
    ): VaultImportResult = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject(
            "vault/import_tama",
            JSONObject()
                .put("fileBase64", fileBase64)
                .put("restoreFolders", restoreFolders)
                .put("skipDuplicates", skipDuplicates)
        )
        VaultImportResult(
            imported = data.optInt("imported", 0),
            skipped = data.optInt("skipped", 0),
            foldersCreated = data.optInt("foldersCreated", 0),
            passkeysImported = data.optInt("passkeysImported", 0),
            warnings = data.optJSONArray("warnings").toStringList()
        )
    }

    suspend fun parseKdbxGroups(fileBase64: String, password: String? = null): List<KdbxGroup> =
        withContext(Dispatchers.IO) {
            val params = JSONObject().put("fileBase64", fileBase64)
            if (!password.isNullOrEmpty()) params.put("password", password)
            val arr = TamaCoreClient.invokeArray("import/kdbx_groups", params)
            buildList(arr.length()) {
                for (i in 0 until arr.length()) {
                    val o = arr.optJSONObject(i) ?: continue
                    add(KdbxGroup(name = o.optString("name"), entryCount = o.optInt("entryCount", 0)))
                }
            }
        }

    suspend fun importKdbx(fileBase64: String, password: String? = null, group: String? = null): Int =
        withContext(Dispatchers.IO) {
            val params = JSONObject().put("fileBase64", fileBase64)
            if (!password.isNullOrEmpty()) params.put("password", password)
            if (!group.isNullOrEmpty()) params.put("group", group)
            TamaCoreClient.invokeObject("import/kdbx", params).optInt("count", 0)
        }

    // ───────────────────── Clock ─────────────────────

    suspend fun syncClock(force: Boolean = false): ClockSnapshot = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeObject("clock/sync", JSONObject().put("force", force))
        parseClockSnapshot(data)
    }

    suspend fun getLastClockSnapshot(): ClockSnapshot? = withContext(Dispatchers.IO) {
        val data = TamaCoreClient.invokeAny("clock/last")
        if (data is JSONObject) parseClockSnapshot(data) else null
    }

    private fun parseClockSnapshot(data: JSONObject): ClockSnapshot = ClockSnapshot(
        networkUtc = data.optString("networkUtc"),
        localUtc = data.optString("localUtc"),
        skewSeconds = data.optDouble("skewSeconds", 0.0),
        checkedAt = data.optString("checkedAt"),
        sources = data.optInt("sources", 0),
        isDrifted = data.optBoolean("isDrifted", false)
    )

    // ───────────────────── Platform Helpers ─────────────────────

    fun copySensitive(text: String, sensitive: Boolean = true) =
        host.copySensitive(text, sensitive = sensitive)

    suspend fun saveTextFile(
        fileName: String,
        content: String,
        mimeType: String = "application/json",
        usePicker: Boolean = true
    ): String? = host.saveFile(
        fileName = fileName,
        bytes = content.toByteArray(Charsets.UTF_8),
        mimeType = mimeType,
        usePicker = usePicker
    )

    suspend fun pickFile(mimeType: String = "*/*"): PickedFile? = host.pickFile(mimeType)

    suspend fun testBiometric(): Boolean = host.testBiometric()

    fun openSystemPasskeySettings() = host.openSystemPasskeySettings()

    fun openAutofillSettings() = host.openAutofillSettings()
}
