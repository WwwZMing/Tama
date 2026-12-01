package com.tama.app.platform

import android.app.assist.AssistStructure
import android.text.InputType
import android.view.View
import android.view.autofill.AutofillId

internal enum class FieldKind { USERNAME, PASSWORD }
internal enum class FieldSource { USERNAME_HINT, EMAIL_HINT, PASSWORD_HINT, HTML_ATTR, HEURISTIC_NAME, INPUT_TYPE }
internal data class FoundField(val id: AutofillId, val kind: FieldKind, val source: FieldSource)

/**
 * 自动填充输入框识别与值提取（支持原生 Android 控件 + 浏览器 HTML <input> 节点）：
 *   · 强门禁：只处理真正可填充文本的可见节点（AUTOFILL_TYPE_TEXT 或 HTML <input>），
 *     彻底过滤浏览器内置的 0x0 ViewStub（如 com.android.browser:id/autologin_stub）与地址栏/搜索框；
 *   · autofillHints（username / emailAddress / password / current-password / new-password）
 *   · HTML htmlInfo（tag=input 的 type / autocomplete / name / id / placeholder）
 *   · 原生 hint / idEntry 启发式关键词 + InputType
 */
internal class AutofillFieldFinder {
    companion object {
        private val USERNAME_HINTS = setOf("username", "user", "login", "account")
        private val EMAIL_HINTS = setOf("emailaddress", "email")
        private val PASSWORD_HINTS = setOf("password", "current-password", "new-password", "passwd")
    }

    fun find(structure: AssistStructure): List<FoundField> {
        val candidates = mutableListOf<FoundField>()
        var focusedCandidate: FoundField? = null

        for (i in 0 until structure.windowNodeCount) {
            val root = structure.getWindowNodeAt(i)?.rootViewNode
            if (root != null) {
                walkNode(root, candidates) { focusedCandidate = it }
            }
        }

        val password = candidates.firstOrNull { it.kind == FieldKind.PASSWORD }
        val username = candidates.firstOrNull {
            it.kind == FieldKind.USERNAME && (
                it.source == FieldSource.USERNAME_HINT ||
                    it.source == FieldSource.HTML_ATTR ||
                    password != null
                )
        }

        val result = buildList(2) {
            if (username != null) add(username)
            if (password != null) add(password)
        }
        if (result.isNotEmpty()) return result

        // 如果网页只有一个独立账号步骤框且当前已聚焦（如多步登录第一步），也允许兜底识别
        return focusedCandidate?.let { listOf(it) } ?: emptyList()
    }

    fun extractFilledValues(structure: AssistStructure): Pair<String?, String?> {
        var username: String? = null
        var password: String? = null

        fun visit(node: AssistStructure.ViewNode?) {
            if (node == null) return
            if (isFillableTextNode(node) && !isAddressOrSearchBar(node)) {
                val text = node.text?.toString()?.takeIf { it.isNotEmpty() }
                    ?: node.autofillValue?.takeIf { it.isText }?.textValue?.toString()

                if (!text.isNullOrEmpty()) {
                    val hints = node.autofillHints?.map { it.lowercase() }?.toSet().orEmpty()
                    if (username == null && hints.any { it in USERNAME_HINTS || it in EMAIL_HINTS }) {
                        username = text
                    } else if (password == null && hints.any { it in PASSWORD_HINTS }) {
                        password = text
                    }

                    val htmlAttrs = extractHtmlAttrs(node)
                    val htmlType = htmlAttrs["type"].orEmpty()
                    val htmlAll = listOfNotNull(
                        htmlAttrs["autocomplete"],
                        htmlAttrs["name"],
                        htmlAttrs["id"],
                        htmlAttrs["placeholder"]
                    ).joinToString(" ")

                    if (password == null && (htmlType == "password" || hasKeyword(htmlAll, "password", "passwd", "pwd"))) {
                        password = text
                    } else if (username == null && (htmlType == "email" || hasKeyword(htmlAll, "username", "user", "email", "login", "account"))) {
                        username = text
                    }

                    val idText = ((node.hint ?: "") + " " + (node.idEntry ?: "")).lowercase()
                    if (username == null && hasKeyword(idText, "username", "email", "login", "account")) {
                        username = text
                    }
                    if (password == null && hasKeyword(idText, "password", "passwd", "pwd")) {
                        password = text
                    }
                }
            }
            for (i in 0 until node.childCount) {
                visit(node.getChildAt(i))
            }
        }

        for (i in 0 until structure.windowNodeCount) {
            visit(structure.getWindowNodeAt(i)?.rootViewNode)
        }
        return username to password
    }

    private fun isFillableTextNode(node: AssistStructure.ViewNode): Boolean {
        val isHtmlInput = node.htmlInfo?.tag.equals("input", ignoreCase = true)
        if (!isHtmlInput && node.autofillType != View.AUTOFILL_TYPE_TEXT) return false
        if (node.visibility != View.VISIBLE) return false
        // 过滤 0x0 的 ViewStub / 隐藏占位节点（允许 WebView 未上报宽高但带 htmlInfo 的节点）
        if (!isHtmlInput && (node.width <= 0 || node.height <= 0)) return false
        return true
    }

    private fun isAddressOrSearchBar(node: AssistStructure.ViewNode): Boolean {
        val id = (node.idEntry ?: "").lowercase()
        val hint = (node.hint ?: "").lowercase()
        val cls = (node.className ?: "").lowercase()
        if (id == "url" || id.contains("url_bar") || id.contains("address") || id.contains("omnibox") ||
            id.contains("search_box") || id.contains("search_src_text")
        ) {
            return true
        }
        if (hasKeyword(hint, "输入网址", "搜索或输入", "search or type", "search web", "enter url")) {
            return true
        }
        if (cls.contains("autocompletetextview") && (id.contains("url") || hint.contains("网址"))) {
            return true
        }
        return false
    }

    private fun walkNode(
        node: AssistStructure.ViewNode,
        fields: MutableList<FoundField>,
        onFocusedEditable: (FoundField) -> Unit
    ) {
        val autofillId = node.autofillId
        if (autofillId != null && isFillableTextNode(node) && !isAddressOrSearchBar(node)) {
            val hints = node.autofillHints?.map { it.lowercase() }?.toSet()
            if (!hints.isNullOrEmpty()) {
                when {
                    hints.any { it in USERNAME_HINTS } -> addField(fields, FieldKind.USERNAME, autofillId, FieldSource.USERNAME_HINT)
                    hints.any { it in EMAIL_HINTS } -> addField(fields, FieldKind.USERNAME, autofillId, FieldSource.EMAIL_HINT)
                    hints.any { it in PASSWORD_HINTS } -> addField(fields, FieldKind.PASSWORD, autofillId, FieldSource.PASSWORD_HINT)
                }
            }

            matchByHtmlInfo(node, autofillId, fields, onFocusedEditable)
            matchByName(node, autofillId, fields)
            matchByInputType(node, autofillId, fields, onFocusedEditable)
        }
        for (i in 0 until node.childCount) {
            node.getChildAt(i)?.let { walkNode(it, fields, onFocusedEditable) }
        }
    }

    private fun extractHtmlAttrs(node: AssistStructure.ViewNode): Map<String, String> {
        val info = node.htmlInfo ?: return emptyMap()
        if (!info.tag.equals("input", ignoreCase = true)) return emptyMap()
        val map = HashMap<String, String>()
        info.attributes?.forEach { pair ->
            val k = pair.first?.lowercase() ?: return@forEach
            val v = pair.second?.lowercase() ?: ""
            map[k] = v
        }
        return map
    }

    private fun matchByHtmlInfo(
        node: AssistStructure.ViewNode,
        id: AutofillId,
        fields: MutableList<FoundField>,
        onFocusedEditable: (FoundField) -> Unit
    ) {
        val attrs = extractHtmlAttrs(node)
        if (attrs.isEmpty()) return

        val type = attrs["type"] ?: "text"
        if (type in setOf("hidden", "submit", "button", "checkbox", "radio", "file", "image", "reset", "search")) {
            return
        }

        val autocomplete = attrs["autocomplete"].orEmpty()
        val combined = listOfNotNull(
            autocomplete,
            attrs["name"],
            attrs["id"],
            attrs["placeholder"],
            attrs["aria-label"]
        ).joinToString(" ")

        when {
            type == "password" || hasKeyword(autocomplete, "password") -> {
                val f = FoundField(id, FieldKind.PASSWORD, FieldSource.PASSWORD_HINT)
                addField(fields, f.kind, f.id, f.source)
                if (node.isFocused) onFocusedEditable(f)
            }
            type == "email" || hasKeyword(autocomplete, "username", "email") -> {
                val f = FoundField(id, FieldKind.USERNAME, FieldSource.USERNAME_HINT)
                addField(fields, f.kind, f.id, f.source)
                if (node.isFocused) onFocusedEditable(f)
            }
            hasKeyword(combined, "password", "passwd", "pwd", "密码") -> {
                val f = FoundField(id, FieldKind.PASSWORD, FieldSource.HTML_ATTR)
                addField(fields, f.kind, f.id, f.source)
                if (node.isFocused) onFocusedEditable(f)
            }
            hasKeyword(combined, "username", "user", "email", "login", "account", "phone", "mobile", "账号", "用户", "邮箱", "手机") -> {
                val f = FoundField(id, FieldKind.USERNAME, FieldSource.HTML_ATTR)
                addField(fields, f.kind, f.id, f.source)
                if (node.isFocused) onFocusedEditable(f)
            }
            node.isFocused && (type == "text" || type == "tel") -> {
                onFocusedEditable(FoundField(id, FieldKind.USERNAME, FieldSource.HTML_ATTR))
            }
        }
    }

    private fun matchByName(node: AssistStructure.ViewNode, id: AutofillId, fields: MutableList<FoundField>) {
        val text = ((node.hint ?: "") + " " + (node.idEntry ?: "") + " " + (node.contentDescription ?: "")).lowercase()
        if (text.isBlank()) return
        if (hasKeyword(text, "username", "email", "login", "account", "账号", "用户名", "邮箱")) {
            addField(fields, FieldKind.USERNAME, id, FieldSource.HEURISTIC_NAME)
        }
        if (hasKeyword(text, "password", "passwd", "pwd", "密码")) {
            addField(fields, FieldKind.PASSWORD, id, FieldSource.HEURISTIC_NAME)
        }
    }

    private fun matchByInputType(
        node: AssistStructure.ViewNode,
        id: AutofillId,
        fields: MutableList<FoundField>,
        onFocusedEditable: (FoundField) -> Unit
    ) {
        val inputType = node.inputType
        if (inputType == 0) return
        val variation = inputType and InputType.TYPE_MASK_VARIATION
        val isPassword = variation == InputType.TYPE_TEXT_VARIATION_PASSWORD ||
            variation == InputType.TYPE_TEXT_VARIATION_WEB_PASSWORD ||
            variation == InputType.TYPE_NUMBER_VARIATION_PASSWORD
        if (isPassword) {
            val f = FoundField(id, FieldKind.PASSWORD, FieldSource.INPUT_TYPE)
            addField(fields, f.kind, f.id, f.source)
            if (node.isFocused) onFocusedEditable(f)
            return
        }
        val isEmail = variation == InputType.TYPE_TEXT_VARIATION_EMAIL_ADDRESS ||
            variation == InputType.TYPE_TEXT_VARIATION_WEB_EMAIL_ADDRESS
        if (isEmail) {
            val f = FoundField(id, FieldKind.USERNAME, FieldSource.EMAIL_HINT)
            addField(fields, f.kind, f.id, f.source)
            if (node.isFocused) onFocusedEditable(f)
        }
    }

    private fun addField(fields: MutableList<FoundField>, kind: FieldKind, id: AutofillId, source: FieldSource) {
        val idx = fields.indexOfFirst { it.kind == kind }
        if (idx < 0) {
            fields.add(FoundField(id, kind, source))
        } else if (priority(source) > priority(fields[idx].source)) {
            fields[idx] = FoundField(id, kind, source)
        }
    }

    private fun priority(source: FieldSource): Int = when (source) {
        FieldSource.USERNAME_HINT, FieldSource.PASSWORD_HINT -> 4
        FieldSource.HTML_ATTR -> 3
        FieldSource.EMAIL_HINT, FieldSource.INPUT_TYPE -> 2
        FieldSource.HEURISTIC_NAME -> 1
    }

    private fun hasKeyword(text: String, vararg keywords: String): Boolean =
        keywords.any { it in text }
}
