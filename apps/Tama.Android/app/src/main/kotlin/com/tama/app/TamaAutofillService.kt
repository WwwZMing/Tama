package com.tama.app

import android.annotation.SuppressLint
import android.app.PendingIntent
import android.app.assist.AssistStructure
import android.graphics.drawable.Icon
import android.os.Build
import android.os.CancellationSignal
import android.service.autofill.AutofillService
import android.service.autofill.Dataset
import android.service.autofill.FillCallback
import android.service.autofill.FillRequest
import android.service.autofill.FillResponse
import android.service.autofill.InlinePresentation
import android.service.autofill.SaveCallback
import android.service.autofill.SaveInfo
import android.service.autofill.SaveRequest
import android.util.Log
import android.view.View
import android.view.autofill.AutofillValue
import android.view.inputmethod.InlineSuggestionsRequest
import android.widget.RemoteViews
import androidx.annotation.RequiresApi
import androidx.autofill.inline.v1.InlineSuggestionUi
import com.tama.app.core.AutofillCredential
import com.tama.app.core.TamaCoreClient
import com.tama.app.platform.AndroidPlatformState
import com.tama.app.platform.AutofillFieldFinder
import com.tama.app.platform.AutofillLaunchRequest
import com.tama.app.platform.FieldKind
import com.tama.app.platform.FoundField
import com.tama.app.sync.PendingSyncScheduler
import java.util.concurrent.atomic.AtomicInteger

/**
 * 系统级自动填充服务（纯 Kotlin，直调 C# NativeAOT libtama_core.so）：
 *   · Android 11+ 自动在输入法键盘顶部建议条显示内联胶囊（Gboard / 微信输入法 / 系统输入法）；
 *   · 老设备自动回落传统下拉列表；
 *   · 安全边界：保险库锁定时绝不返回凭据，仅提供「打开 Tama」入口。
 */
@Suppress("DEPRECATION")
class TamaAutofillService : AutofillService() {
    companion object {
        private const val TAG = "TamaAutofill"
        private val requestCodeSeq = AtomicInteger(1000)
    }

    private val finder = AutofillFieldFinder()

    override fun onFillRequest(
        request: FillRequest,
        cancellationSignal: CancellationSignal,
        callback: FillCallback
    ) {
        try {
            val contexts = request.fillContexts
            if (contexts.isEmpty()) {
                callback.onFailure("No fill contexts")
                return
            }

            TamaCoreClient.ensureInitialized(applicationContext)

            val structure = contexts.last().structure
            val callingPkg = structure.activityComponent?.packageName.orEmpty()
            if (callingPkg == packageName) {
                callback.onSuccess(null)
                return
            }

            val fields = finder.find(structure)
            val searchKey = getSearchKey(structure)
            Log.i(
                TAG,
                "onFillRequest pkg=$callingPkg key=$searchKey fields=${fields.size} unlocked=${TamaCoreClient.isUnlocked()} inline=${Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && request.inlineSuggestionsRequest != null}"
            )
            if (fields.isEmpty()) {
                callback.onSuccess(null)
                return
            }

            val inlineReq = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                request.inlineSuggestionsRequest
            } else null

            val builder = FillResponse.Builder()
            var inlineIndex = 0
            val unlocked = TamaCoreClient.isUnlocked()
            var matchedCount = 0

            // 已解锁时优先展示匹配凭据
            if (unlocked && searchKey.isNotBlank()) {
                val credentials = runCatching {
                    TamaCoreClient.autofillSearch(searchKey, limit = 3)
                }.getOrDefault(emptyList())
                matchedCount = credentials.size
                for (cred in credentials) {
                    val inlineSpec = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                        nextInlinePresentation(
                            inlineReq = inlineReq,
                            index = inlineIndex++,
                            title = cred.username.ifBlank { cred.name },
                            subtitle = cred.name.takeIf { it.isNotBlank() && it != cred.username }
                        )
                    } else null
                    builder.addDataset(makeCredentialDataset(fields, cred, inlineSpec))
                }
            }

            // 无匹配条目时引导「在 Tama 中新建条目」并携带站点域名/已填用户名
            val (typedUsername, _) = runCatching { finder.extractFilledValues(structure) }
                .getOrDefault(null to null)
            val isEmptyCreate = unlocked && matchedCount == 0 && searchKey.isNotBlank()
            val shortLabel = searchKey.removePrefix("www.")
            val inlineTitle = when {
                !unlocked -> "解锁 Tama"
                isEmptyCreate -> "新建条目"
                else -> "打开 Tama"
            }
            val inlineSub = if (isEmptyCreate) shortLabel else null

            val launchInline = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                nextInlinePresentation(
                    inlineReq = inlineReq,
                    index = inlineIndex,
                    title = inlineTitle,
                    subtitle = inlineSub
                )
            } else null
            builder.addDataset(
                makeLaunchDataset(
                    fields = fields,
                    searchKey = searchKey,
                    unlocked = unlocked,
                    isEmptyCreate = isEmptyCreate,
                    suggestedUsername = typedUsername,
                    inlinePresentation = launchInline
                )
            )

            val ids = fields.map { it.id }.toTypedArray()
            val saveInfo = SaveInfo.Builder(
                SaveInfo.SAVE_DATA_TYPE_USERNAME or SaveInfo.SAVE_DATA_TYPE_PASSWORD,
                ids
            ).build()
            builder.setSaveInfo(saveInfo)

            callback.onSuccess(builder.build())
        } catch (ex: Exception) {
            Log.w(TAG, "Autofill fill request failed", ex)
            callback.onFailure("Tama autofill failed")
        }
    }

    override fun onSaveRequest(request: SaveRequest, callback: SaveCallback) {
        try {
            val structure = request.fillContexts.lastOrNull()?.structure
            if (structure != null && TamaCoreClient.isUnlocked()) {
                val (username, password) = finder.extractFilledValues(structure)
                val searchKey = getSearchKey(structure)
                if (!username.isNullOrEmpty() && !password.isNullOrEmpty()) {
                    TamaCoreClient.autofillSave(username, password, searchKey)
                    PendingSyncScheduler.enqueue(applicationContext)
                }
            }
        } catch (ex: Exception) {
            Log.w(TAG, "Autofill save request failed", ex)
        }
        callback.onSuccess()
    }

    @RequiresApi(Build.VERSION_CODES.R)
    @SuppressLint("RestrictedApi")
    private fun nextInlinePresentation(
        inlineReq: InlineSuggestionsRequest?,
        index: Int,
        title: String,
        subtitle: String?
    ): InlinePresentation? {
        if (inlineReq == null) return null
        val specs = inlineReq.inlinePresentationSpecs
        if (specs.isEmpty() || index >= inlineReq.maxSuggestionCount) return null
        val spec = specs[index.coerceAtMost(specs.lastIndex)]
        return runCatching {
            val attributionIntent = packageManager.getLaunchIntentForPackage(packageName)
                ?: return null
            val attribution = PendingIntent.getActivity(
                this,
                requestCodeSeq.incrementAndGet(),
                attributionIntent,
                PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
            )
            val contentBuilder = InlineSuggestionUi.newContentBuilder(attribution)
                .setTitle(title)
                .setStartIcon(Icon.createWithResource(this, R.drawable.ic_tama_launcher))
            if (!subtitle.isNullOrBlank()) {
                contentBuilder.setSubtitle(subtitle)
            }
            InlinePresentation(contentBuilder.build().slice, spec, false)
        }.getOrNull()
    }

    private fun makeLaunchDataset(
        fields: List<FoundField>,
        searchKey: String,
        unlocked: Boolean,
        isEmptyCreate: Boolean,
        suggestedUsername: String?,
        inlinePresentation: InlinePresentation?
    ): Dataset {
        val anchor = fields.firstOrNull { it.kind == FieldKind.USERNAME }
            ?: fields.firstOrNull { it.kind == FieldKind.PASSWORD }

        if (searchKey.isNotEmpty()) {
            AndroidPlatformState.pushAutofillRequest(
                AutofillLaunchRequest(
                    query = searchKey,
                    autoCreateIfEmpty = true,
                    suggestedUsername = suggestedUsername
                )
            )
        }

        val shortHost = searchKey.removePrefix("www.")
        val dropdownLabel = when {
            !unlocked -> "解锁 Tama 自动填充"
            isEmptyCreate -> "在 Tama 中为 $shortHost 新建条目"
            else -> "打开 Tama 自动填充"
        }

        val builder = Dataset.Builder()
        if (anchor != null) {
            val views = RemoteViews(packageName, R.layout.autofill_dataset_item).apply {
                setTextViewText(R.id.autofill_label, dropdownLabel)
                setImageViewResource(R.id.autofill_icon, R.drawable.ic_tama_launcher)
            }
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && inlinePresentation != null) {
                builder.setValue(anchor.id, AutofillValue.forText("open_tama"), views, inlinePresentation)
            } else {
                builder.setValue(anchor.id, AutofillValue.forText("open_tama"), views)
            }
        }

        val usernameField = fields.firstOrNull { it.kind == FieldKind.USERNAME }
        val passwordField = fields.firstOrNull { it.kind == FieldKind.PASSWORD }
        val launchIntent = android.content.Intent(this, AutofillAuthActivity::class.java).apply {
            putExtra(MainActivity.EXTRA_AUTOFILL_QUERY, searchKey)
            putExtra(MainActivity.EXTRA_AUTOFILL_AUTO_CREATE, true)
            if (!suggestedUsername.isNullOrBlank()) {
                putExtra(MainActivity.EXTRA_AUTOFILL_USERNAME, suggestedUsername)
            }
            usernameField?.id?.let { putExtra(AutofillAuthActivity.EXTRA_USERNAME_ID, it) }
            passwordField?.id?.let { putExtra(AutofillAuthActivity.EXTRA_PASSWORD_ID, it) }
        }
        val pi = PendingIntent.getActivity(
            this,
            requestCodeSeq.incrementAndGet(),
            launchIntent,
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE
        )
        builder.setAuthentication(pi.intentSender)
        return builder.build()
    }

    private fun makeCredentialDataset(
        fields: List<FoundField>,
        cred: AutofillCredential,
        inlinePresentation: InlinePresentation?
    ): Dataset {
        val usernameField = fields.firstOrNull { it.kind == FieldKind.USERNAME }
        val passwordField = fields.firstOrNull { it.kind == FieldKind.PASSWORD }
        val builder = Dataset.Builder()

        if (usernameField != null) {
            val views = RemoteViews(packageName, R.layout.autofill_dataset_item).apply {
                setTextViewText(R.id.autofill_label, cred.username.ifBlank { cred.name })
                setViewVisibility(R.id.autofill_icon, View.GONE)
            }
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && inlinePresentation != null) {
                builder.setValue(usernameField.id, AutofillValue.forText(cred.username), views, inlinePresentation)
            } else {
                builder.setValue(usernameField.id, AutofillValue.forText(cred.username), views)
            }
        }
        if (passwordField != null) {
            if (usernameField == null) {
                val views = RemoteViews(packageName, R.layout.autofill_dataset_item).apply {
                    setTextViewText(R.id.autofill_label, cred.name.ifBlank { cred.username })
                    setViewVisibility(R.id.autofill_icon, View.GONE)
                }
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R && inlinePresentation != null) {
                    builder.setValue(passwordField.id, AutofillValue.forText(cred.password), views, inlinePresentation)
                } else {
                    builder.setValue(passwordField.id, AutofillValue.forText(cred.password), views)
                }
            } else {
                builder.setValue(passwordField.id, AutofillValue.forText(cred.password))
            }
        }
        return builder.build()
    }

    private fun getSearchKey(structure: AssistStructure): String {
        for (i in 0 until structure.windowNodeCount) {
            val root = structure.getWindowNodeAt(i)?.rootViewNode
            val domain = findWebDomain(root)
            if (!domain.isNullOrEmpty()) return domain
        }
        // 兼容模式下的 AOSP 浏览器地址栏通常把 URL 放在 EditText 文本里
        for (i in 0 until structure.windowNodeCount) {
            val root = structure.getWindowNodeAt(i)?.rootViewNode
            val urlHost = findBrowserUrlHost(root)
            if (!urlHost.isNullOrEmpty()) return urlHost
        }
        return structure.activityComponent?.packageName.orEmpty()
    }

    private fun findBrowserUrlHost(node: AssistStructure.ViewNode?): String? {
        if (node == null) return null
        val id = (node.idEntry ?: "").lowercase()
        if (id.contains("url") || id.contains("address") || id.contains("location")) {
            val raw = node.text?.toString()?.trim().orEmpty()
            if (raw.contains('.') && !raw.contains(' ')) {
                val normalized = if (raw.startsWith("http://") || raw.startsWith("https://")) raw else "https://$raw"
                runCatching { android.net.Uri.parse(normalized).host }
                    .getOrNull()
                    ?.takeIf { it.isNotBlank() }
                    ?.let { return it }
            }
        }
        for (i in 0 until node.childCount) {
            val found = findBrowserUrlHost(node.getChildAt(i))
            if (!found.isNullOrEmpty()) return found
        }
        return null
    }

    private fun findWebDomain(node: AssistStructure.ViewNode?): String? {
        if (node == null) return null
        if (!node.webDomain.isNullOrEmpty()) return node.webDomain
        for (i in 0 until node.childCount) {
            val found = findWebDomain(node.getChildAt(i))
            if (!found.isNullOrEmpty()) return found
        }
        return null
    }
}
