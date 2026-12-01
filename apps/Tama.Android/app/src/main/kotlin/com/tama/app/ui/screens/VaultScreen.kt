package com.tama.app.ui.screens

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.AutoAwesome
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.ContentCopy
import androidx.compose.material.icons.rounded.CreditCard
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.Description
import androidx.compose.material.icons.rounded.Edit
import androidx.compose.material.icons.rounded.EditNote
import androidx.compose.material.icons.rounded.Folder
import androidx.compose.material.icons.rounded.FolderOpen
import androidx.compose.material.icons.rounded.Key
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.rounded.Person
import androidx.compose.material.icons.rounded.QrCodeScanner
import androidx.compose.material.icons.rounded.Search
import androidx.compose.material.icons.rounded.Shield
import androidx.compose.material.icons.rounded.Star
import androidx.compose.material.icons.rounded.StarBorder
import androidx.compose.material.icons.rounded.Visibility
import androidx.compose.material.icons.rounded.VisibilityOff
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tama.app.core.CipherCardData
import com.tama.app.core.CipherDetail
import com.tama.app.core.CipherIdentityData
import com.tama.app.core.CipherSearchFacets
import com.tama.app.core.CipherSummary
import com.tama.app.core.FolderItem
import com.tama.app.core.TamaRepository
import com.tama.app.core.TotpNow
import com.tama.app.platform.AutofillLaunchRequest
import com.tama.app.ui.components.CredentialAnomalyVisualTransformation
import com.tama.app.ui.components.QrScannerDialog
import com.tama.app.ui.components.convertFullWidthToHalfWidth
import com.tama.app.ui.components.hasBoundaryWhitespace
import com.tama.app.ui.components.hasFullWidthChars
import com.tama.app.ui.components.highlightCredentialAnomalies
import com.tama.app.ui.components.TamaCard
import com.tama.app.ui.components.TamaDangerButton
import com.tama.app.ui.components.TamaEmptyState
import com.tama.app.ui.components.TamaInset
import com.tama.app.ui.components.TamaItemBadge
import com.tama.app.ui.components.TamaPageHeader
import com.tama.app.ui.components.TamaPrimaryButton
import com.tama.app.ui.components.TamaSecondaryButton
import com.tama.app.ui.components.TamaSegmentedTabs
import com.tama.app.ui.components.TamaStatusPill
import com.tama.app.ui.components.TamaTextField
import com.tama.app.ui.components.TamaTone
import com.tama.app.ui.components.TotpRing
import com.tama.app.ui.theme.LocalTamaColors
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/**
 * 提升到 HomeShell 持有的保险库状态：切换 Tab 返回时保留滚动位置、搜索词与筛选结果，零闪屏重建。
 */
@Stable
class VaultTabState(initialQuery: String = "") {
    var query by mutableStateOf(initialQuery)
    var selectedType by mutableStateOf<Int?>(null)
    var selectedFolderId by mutableStateOf<String?>(null)
    var favoriteOnly by mutableStateOf(false)
    var totpOnly by mutableStateOf(false)
    var passkeyOnly by mutableStateOf(false)
    var ciphers by mutableStateOf<List<CipherSummary>>(emptyList())
    var facets by mutableStateOf(CipherSearchFacets())
    var folders by mutableStateOf<List<FolderItem>>(emptyList())
    var loadedOnce by mutableStateOf(false)
    val listState = LazyListState()

    val hasActiveFilterOrQuery: Boolean
        get() = query.isNotBlank() || selectedType != null || selectedFolderId != null ||
            favoriteOnly || totpOnly || passkeyOnly

    fun clearAllFilters() {
        query = ""
        selectedType = null
        selectedFolderId = null
        favoriteOnly = false
        totpOnly = false
        passkeyOnly = false
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun VaultScreen(
    repo: TamaRepository,
    state: VaultTabState,
    refreshSignal: Int,
    isAutofillAuthMode: Boolean = false,
    onCompleteAutofill: ((label: String, username: String?, password: String?) -> Unit)? = null,
    pendingAutofillRequest: AutofillLaunchRequest?,
    onAutofillRequestConsumed: () -> Unit,
    pendingOpenCipherId: String?,
    onPendingCipherConsumed: () -> Unit,
    onToast: (String) -> Unit
) {
    val c = LocalTamaColors.current
    val scope = rememberCoroutineScope()

    var loading by remember { mutableStateOf(!state.loadedOnce) }
    var refreshing by remember { mutableStateOf(false) }

    var detailTarget by remember { mutableStateOf<CipherDetail?>(null) }
    var showEditor by remember { mutableStateOf(false) }
    var editInitial by remember { mutableStateOf<CipherDetail?>(null) }
    var editorDraftName by remember { mutableStateOf("") }
    var editorDraftUri by remember { mutableStateOf("") }
    var editorDraftUsername by remember { mutableStateOf("") }
    var showFolderManager by remember { mutableStateOf(false) }

    fun openNewEditor(name: String = "", uri: String = "", username: String = "") {
        editInitial = null
        editorDraftName = name
        editorDraftUri = uri
        editorDraftUsername = username
        showEditor = true
    }

    // 列表级 1 秒时钟脉冲，用于所有带 2FA 条目卡片同步刷新实时 TOTP
    var totpTick by remember { mutableIntStateOf(0) }
    LaunchedEffect(Unit) {
        while (true) {
            delay(1000)
            totpTick++
        }
    }

    // 承接自动填充跳转：先搜匹配条目，若无任何匹配则自动弹出「新建条目」并预填站点信息
    LaunchedEffect(pendingAutofillRequest) {
        val req = pendingAutofillRequest ?: return@LaunchedEffect
        onAutofillRequestConsumed()
        state.query = req.query
        if (req.autoCreateIfEmpty) {
            runCatching { repo.searchVault(query = req.query) }
                .onSuccess { res ->
                    state.ciphers = res.ciphers
                    state.facets = res.facets
                    state.loadedOnce = true
                    loading = false
                    if (res.ciphers.isEmpty()) {
                        val clean = req.query.trim().removePrefix("https://").removePrefix("http://").removePrefix("www.")
                        val isAndroidPkg = !clean.contains('/') && clean.count { it == '.' } >= 2 &&
                            (clean.startsWith("com.") || clean.startsWith("org.") || clean.startsWith("cn.") || clean.startsWith("net."))
                        val suggestedUri = when {
                            req.query.startsWith("http://") || req.query.startsWith("https://") -> req.query
                            isAndroidPkg -> "androidapp://$clean"
                            clean.contains('.') -> "https://$clean"
                            else -> ""
                        }
                        openNewEditor(
                            name = clean,
                            uri = suggestedUri,
                            username = req.suggestedUsername.orEmpty()
                        )
                        onToast("未找到 $clean 的条目，已为你打开新建表单")
                    }
                }
        }
    }

    // 承接安全卫士点击风险条目一键跳转
    LaunchedEffect(pendingOpenCipherId) {
        val cid = pendingOpenCipherId ?: return@LaunchedEffect
        onPendingCipherConsumed()
        runCatching { repo.getCipher(cid) }
            .onSuccess { d ->
                if (d != null) detailTarget = d else onToast("未找到该条目")
            }
            .onFailure { onToast(it.message ?: "读取条目失败") }
    }

    suspend fun reload() {
        if (!state.loadedOnce) loading = true
        runCatching {
            val res = repo.searchVault(
                query = state.query,
                types = state.selectedType?.let { listOf(it) },
                folderIds = state.selectedFolderId?.let { listOf(it) },
                favoriteOnly = if (state.favoriteOnly) true else null,
                hasTotp = if (state.totpOnly) true else null,
                hasPasskey = if (state.passkeyOnly) true else null
            )
            val f = repo.listFolders()
            res to f
        }.onSuccess { (res, f) ->
            state.ciphers = res.ciphers
            state.facets = res.facets
            state.folders = f
            state.loadedOnce = true
            loading = false
        }.onFailure { ex ->
            loading = false
            onToast(ex.message ?: "加载保险库失败")
        }
    }

    fun pullRefreshAndSync() {
        if (refreshing) return
        scope.launch {
            refreshing = true
            runCatching {
                val flushed = repo.flushPendingSync()
                val accounts = repo.listAccounts()
                var changed = 0
                for (acc in accounts) {
                    if (acc.hasToken) {
                        val r = repo.syncAccount(acc.id)
                        changed += r.totalChanges
                    }
                }
                reload()
                flushed.total to (accounts.size to changed)
            }.onSuccess { (pushed, pair) ->
                refreshing = false
                val (accCount, changed) = pair
                when {
                    accCount == 0 -> onToast("列表已刷新")
                    pushed > 0 || changed > 0 -> onToast("同步完成：推送 $pushed · 云端变更 $changed")
                    else -> onToast("已是最新")
                }
            }.onFailure { ex ->
                refreshing = false
                reload()
                onToast(ex.message ?: "同步失败，已刷新本地数据")
            }
        }
    }

    LaunchedEffect(
        state.query,
        state.selectedType,
        state.selectedFolderId,
        state.favoriteOnly,
        state.totpOnly,
        state.passkeyOnly,
        refreshSignal
    ) {
        if (state.query.isNotEmpty() && state.loadedOnce) delay(120)
        reload()
    }

    Column(modifier = Modifier.fillMaxSize()) {
        TamaPageHeader(
            title = if (isAutofillAuthMode) "点条目秒填 · 右侧查看编辑" else "保险库",
            subtitle = if (isAutofillAuthMode) "点击卡片直接回填；点右侧图标或长按可核对/修改错误密码" else "共 ${state.facets.total} 条加密凭据 · 下拉同步云端",
            trailing = {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    IconButton(onClick = { showFolderManager = true }) {
                        Icon(Icons.Rounded.FolderOpen, contentDescription = "文件夹", tint = c.muted)
                    }
                    TamaPrimaryButton(
                        text = "新建",
                        icon = Icons.Rounded.Add,
                        onClick = { openNewEditor() }
                    )
                }
            }
        )

        // 搜索框
        Box(modifier = Modifier.padding(horizontal = 16.dp)) {
            TamaTextField(
                value = state.query,
                onValueChange = { state.query = it },
                placeholder = "搜索名称、用户名、域名或备注...",
                leadingIcon = { Icon(Icons.Rounded.Search, contentDescription = null, tint = c.muted) },
                trailingIcon = if (state.query.isNotEmpty()) {
                    {
                        IconButton(onClick = { state.query = "" }) {
                            Icon(Icons.Rounded.Close, contentDescription = "清除", tint = c.muted)
                        }
                    }
                } else null
            )
        }

        // 分面筛选条
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .horizontalScroll(rememberScrollState())
                .padding(horizontal = 16.dp, vertical = 10.dp),
            horizontalArrangement = Arrangement.spacedBy(8.dp)
        ) {
            val allActive = state.selectedType == null && state.selectedFolderId == null &&
                !state.favoriteOnly && !state.totpOnly && !state.passkeyOnly
            VaultChip("全部 (${state.facets.total})", allActive) {
                state.selectedType = null; state.selectedFolderId = null
                state.favoriteOnly = false; state.totpOnly = false; state.passkeyOnly = false
            }
            if (state.facets.favorite > 0 || state.favoriteOnly) {
                VaultChip("收藏 (${state.facets.favorite})", state.favoriteOnly) { state.favoriteOnly = !state.favoriteOnly }
            }
            if (state.facets.hasTotp > 0 || state.totpOnly) {
                VaultChip("验证码 (${state.facets.hasTotp})", state.totpOnly) { state.totpOnly = !state.totpOnly }
            }
            if (state.facets.hasPasskey > 0 || state.passkeyOnly) {
                VaultChip("通行密钥 (${state.facets.hasPasskey})", state.passkeyOnly) { state.passkeyOnly = !state.passkeyOnly }
            }
            listOf(1 to "登录", 2 to "笔记", 3 to "银行卡", 4 to "身份").forEach { (t, lbl) ->
                val count = state.facets.types[t] ?: 0
                if (count > 0 || state.selectedType == t) {
                    VaultChip("$lbl ($count)", state.selectedType == t) {
                        state.selectedType = if (state.selectedType == t) null else t
                    }
                }
            }
            state.folders.forEach { folder ->
                val cnt = state.facets.folders[folder.id] ?: 0
                VaultChip("${folder.name} ($cnt)", state.selectedFolderId == folder.id) {
                    state.selectedFolderId = if (state.selectedFolderId == folder.id) null else folder.id
                }
            }
        }

        // 120Hz 列表 + 下拉同步
        PullToRefreshBox(
            isRefreshing = refreshing,
            onRefresh = { pullRefreshAndSync() },
            modifier = Modifier.weight(1f).fillMaxWidth()
        ) {
            if (loading && state.ciphers.isEmpty()) {
                Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                    CircularProgressIndicator(color = c.accent)
                }
            } else if (state.ciphers.isEmpty()) {
                TamaEmptyState(
                    icon = Icons.Rounded.Shield,
                    title = if (state.hasActiveFilterOrQuery) "未找到匹配条目" else "保险库为空",
                    subtitle = if (state.hasActiveFilterOrQuery) "尝试更换关键词或清除筛选条件" else "点击右上角「新建」或下拉同步 Bitwarden",
                    actionLabel = if (state.query.isNotBlank()) "为「${state.query.trim()}」新建条目" else if (state.hasActiveFilterOrQuery) "清除筛选" else "新建条目",
                    onAction = {
                        if (state.hasActiveFilterOrQuery) {
                            val q = state.query.trim()
                            if (q.isNotEmpty()) {
                                val uri = if (q.contains('.') && !q.contains(' ')) {
                                    if (q.startsWith("http://") || q.startsWith("https://")) q else "https://$q"
                                } else ""
                                openNewEditor(name = q, uri = uri)
                            } else {
                                state.clearAllFilters()
                            }
                        } else {
                            openNewEditor()
                        }
                    }
                )
            } else {
                LazyColumn(
                    state = state.listState,
                    modifier = Modifier.fillMaxSize(),
                    contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 110.dp),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    items(state.ciphers, key = { it.id }) { item ->
                        CipherRowCard(
                            repo = repo,
                            item = item,
                            totpTick = totpTick,
                            isAutofillAuthMode = isAutofillAuthMode,
                            onClick = {
                                scope.launch {
                                    runCatching { repo.getCipher(item.id) }
                                        .onSuccess { d ->
                                            if (d != null) {
                                                if (isAutofillAuthMode && onCompleteAutofill != null &&
                                                    (!d.username.isNullOrEmpty() || !d.password.isNullOrEmpty())
                                                ) {
                                                    onCompleteAutofill(d.name, d.username, d.password)
                                                } else {
                                                    detailTarget = d
                                                }
                                            }
                                        }
                                        .onFailure { onToast(it.message ?: "读取详情失败") }
                                }
                            },
                            onInspectDetail = {
                                scope.launch {
                                    runCatching { repo.getCipher(item.id) }
                                        .onSuccess { d -> if (d != null) detailTarget = d }
                                        .onFailure { onToast(it.message ?: "读取详情失败") }
                                }
                            },
                            onCopyTotp = { code ->
                                repo.copySensitive(code, sensitive = true)
                                onToast("验证码 $code 已复制")
                            },
                            onQuickCopy = {
                                scope.launch {
                                    runCatching { repo.getCipher(item.id) }
                                        .onSuccess { d ->
                                            val secret = d?.password ?: d?.card?.number ?: d?.notes
                                            if (!secret.isNullOrEmpty()) {
                                                repo.copySensitive(secret, sensitive = true)
                                                onToast("已复制 ${item.name} 凭据")
                                            } else {
                                                onToast("该条目没有可复制的密钥")
                                            }
                                        }
                                }
                            }
                        )
                    }
                }
            }
        }
    }

    // 条目详情 BottomSheet
    val detail = detailTarget
    if (detail != null) {
        ModalBottomSheet(
            onDismissRequest = { detailTarget = null },
            sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
            containerColor = c.card
        ) {
            CipherDetailSheet(
                repo = repo,
                detail = detail,
                folders = state.folders,
                isAutofillAuthMode = isAutofillAuthMode,
                onFillNow = if (isAutofillAuthMode && onCompleteAutofill != null) {
                    { onCompleteAutofill(detail.name, detail.username, detail.password) }
                } else null,
                onToast = onToast,
                onToggleFavorite = {
                    scope.launch {
                        runCatching { repo.setFavorite(detail.id, !detail.favorite) }
                            .onSuccess {
                                detailTarget = detail.copy(favorite = !detail.favorite)
                                reload()
                            }
                            .onFailure { onToast(it.message ?: "收藏失败") }
                    }
                },
                onEdit = {
                    editInitial = detail
                    detailTarget = null
                    showEditor = true
                },
                onDelete = {
                    scope.launch {
                        runCatching { repo.deleteCipher(detail.id) }
                            .onSuccess {
                                detailTarget = null
                                onToast("条目已删除")
                                reload()
                            }
                            .onFailure { onToast(it.message ?: "删除失败") }
                    }
                }
            )
        }
    }

    // 新建/编辑 BottomSheet
    if (showEditor) {
        ModalBottomSheet(
            onDismissRequest = { showEditor = false },
            sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
            containerColor = c.card
        ) {
            CipherEditorSheet(
                repo = repo,
                initial = editInitial,
                draftName = editorDraftName,
                draftUri = editorDraftUri,
                draftUsername = editorDraftUsername,
                folders = state.folders,
                primaryButtonLabel = if (isAutofillAuthMode) "保存并自动填充" else "保存",
                onSaved = { savedName, savedUsername, savedPassword ->
                    showEditor = false
                    if (isAutofillAuthMode && onCompleteAutofill != null &&
                        (!savedUsername.isNullOrEmpty() || !savedPassword.isNullOrEmpty())
                    ) {
                        onCompleteAutofill(savedName, savedUsername, savedPassword)
                    } else {
                        onToast(if (editInitial == null) "条目已创建" else "条目已更新")
                        scope.launch { reload() }
                    }
                },
                onCancel = { showEditor = false },
                onToast = onToast
            )
        }
    }

    // 文件夹管理弹窗
    if (showFolderManager) {
        FolderManagerDialog(
            repo = repo,
            folders = state.folders,
            onDismiss = { showFolderManager = false },
            onChanged = { scope.launch { reload() } },
            onToast = onToast
        )
    }
}

@Composable
private fun VaultChip(label: String, selected: Boolean, onClick: () -> Unit) {
    val c = LocalTamaColors.current
    FilterChip(
        selected = selected,
        onClick = onClick,
        label = { Text(label, fontSize = 12.sp) },
        colors = FilterChipDefaults.filterChipColors(
            selectedContainerColor = c.accentSoft,
            selectedLabelColor = c.accent,
            containerColor = c.card,
            labelColor = c.muted
        )
    )
}

@Composable
private fun CipherRowCard(
    repo: TamaRepository,
    item: CipherSummary,
    totpTick: Int,
    isAutofillAuthMode: Boolean,
    onClick: () -> Unit,
    onInspectDetail: () -> Unit,
    onCopyTotp: (String) -> Unit,
    onQuickCopy: () -> Unit
) {
    val c = LocalTamaColors.current
    val (icon, tone) = when (item.type) {
        2 -> Icons.Rounded.Description to TamaTone.Warn
        3 -> Icons.Rounded.CreditCard to TamaTone.Ok
        4 -> Icons.Rounded.Person to TamaTone.Accent
        else -> Icons.Rounded.Lock to TamaTone.Accent
    }
    val tint = when (tone) {
        TamaTone.Ok -> c.ok
        TamaTone.Warn -> c.warn
        else -> c.accent
    }

    var liveTotp by remember(item.id, item.totp) { mutableStateOf<TotpNow?>(null) }
    LaunchedEffect(item.totp, totpTick) {
        val secret = item.totp?.trim()
        if (!secret.isNullOrEmpty()) {
            runCatching { repo.getTotp(secret) }.onSuccess { liveTotp = it }
        }
    }

    TamaCard(
        padding = PaddingValues(horizontal = 14.dp, vertical = 12.dp),
        onClick = onClick,
        onLongClick = if (isAutofillAuthMode) onInspectDetail else null
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            TamaItemBadge(tone = tone, size = 38.dp) {
                Icon(icon, contentDescription = null, tint = tint, modifier = Modifier.size(19.dp))
            }
            Spacer(Modifier.width(12.dp))
            Column(modifier = Modifier.weight(1f)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = item.name,
                        fontSize = 14.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = c.text,
                        maxLines = 1,
                        overflow = TextOverflow.Ellipsis,
                        modifier = Modifier.weight(1f, fill = false)
                    )
                    if (item.favorite) {
                        Spacer(Modifier.width(4.dp))
                        Icon(Icons.Rounded.Star, contentDescription = null, tint = c.warn, modifier = Modifier.size(14.dp))
                    }
                    if (item.hasPasskey) {
                        Spacer(Modifier.width(4.dp))
                        Icon(Icons.Rounded.Key, contentDescription = null, tint = c.ok, modifier = Modifier.size(14.dp))
                    }
                }
                val sub = item.username?.takeIf { it.isNotBlank() }
                    ?: item.uris.firstOrNull()?.takeIf { it.isNotBlank() }
                    ?: item.typeLabel
                Spacer(Modifier.height(2.dp))
                Text(
                    text = sub,
                    fontSize = 12.5.sp,
                    color = c.muted,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis
                )
            }

            val totp = liveTotp
            if (totp != null && totp.code.isNotEmpty()) {
                val ringColor = if (totp.isExpiring) c.danger else c.accent
                Row(
                    modifier = Modifier
                        .clip(RoundedCornerShape(999.dp))
                        .background(if (totp.isExpiring) c.dangerSoft else c.accentSoft)
                        .clickable { onCopyTotp(totp.code) }
                        .padding(horizontal = 8.dp, vertical = 4.dp),
                    verticalAlignment = Alignment.CenterVertically
                ) {
                    TotpRing(
                        progress = totp.progress,
                        ringColor = ringColor,
                        trackColor = c.field,
                        size = 14.dp,
                        strokeWidth = 2.dp
                    )
                    Spacer(Modifier.width(5.dp))
                    Text(
                        text = totp.formatted,
                        fontSize = 11.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        fontFamily = FontFamily.Monospace,
                        color = ringColor
                    )
                }
                Spacer(Modifier.width(2.dp))
            } else if (item.hasTotp) {
                TamaStatusPill("2FA", TamaTone.Accent)
                Spacer(Modifier.width(4.dp))
            }

            if (isAutofillAuthMode) {
                IconButton(onClick = onInspectDetail) {
                    Icon(Icons.Rounded.EditNote, contentDescription = "查看或编辑", tint = c.accent, modifier = Modifier.size(21.dp))
                }
            } else {
                IconButton(onClick = onQuickCopy) {
                    Icon(Icons.Rounded.ContentCopy, contentDescription = "快速复制", tint = c.muted, modifier = Modifier.size(18.dp))
                }
            }
        }
    }
}

@Composable
private fun CipherDetailSheet(
    repo: TamaRepository,
    detail: CipherDetail,
    folders: List<FolderItem>,
    isAutofillAuthMode: Boolean = false,
    onFillNow: (() -> Unit)? = null,
    onToast: (String) -> Unit,
    onToggleFavorite: () -> Unit,
    onEdit: () -> Unit,
    onDelete: () -> Unit
) {
    val c = LocalTamaColors.current
    var showPassword by remember(detail.id) { mutableStateOf(false) }
    var showCardCode by remember(detail.id) { mutableStateOf(false) }
    var confirmDelete by remember(detail.id) { mutableStateOf(false) }
    var totpNow by remember(detail.id, detail.totp) { mutableStateOf<TotpNow?>(null) }

    LaunchedEffect(detail.totp) {
        val secret = detail.totp?.trim()
        if (secret.isNullOrEmpty()) {
            totpNow = null
            return@LaunchedEffect
        }
        while (true) {
            runCatching { repo.getTotp(secret) }.onSuccess { totpNow = it }
            delay(1000)
        }
    }

    val folderName = folders.firstOrNull { it.id == detail.folderId }?.name

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 20.dp)
            .padding(bottom = 32.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Column(modifier = Modifier.weight(1f)) {
                Text(detail.name, fontSize = 19.sp, fontWeight = FontWeight.Bold, color = c.text)
                Spacer(Modifier.height(4.dp))
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    TamaStatusPill(detail.typeLabel, TamaTone.Accent)
                    if (!folderName.isNullOrBlank()) TamaStatusPill(folderName, TamaTone.Neutral)
                }
            }
            IconButton(onClick = onToggleFavorite) {
                Icon(
                    if (detail.favorite) Icons.Rounded.Star else Icons.Rounded.StarBorder,
                    contentDescription = "收藏",
                    tint = if (detail.favorite) c.warn else c.muted
                )
            }
        }

        // TOTP 实时验证码卡片
        val totp = totpNow
        if (totp != null && totp.code.isNotEmpty()) {
            TamaInset(
                modifier = Modifier
                    .fillMaxWidth()
                    .clickable {
                        repo.copySensitive(totp.code, sensitive = true)
                        onToast("验证码已复制")
                    },
                padding = PaddingValues(14.dp)
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Column(modifier = Modifier.weight(1f)) {
                        Text("动态验证码 (TOTP)", fontSize = 11.5.sp, color = c.muted)
                        Spacer(Modifier.height(4.dp))
                        Text(
                            text = totp.formatted,
                            fontSize = 24.sp,
                            fontWeight = FontWeight.Bold,
                            fontFamily = FontFamily.Monospace,
                            color = if (totp.isExpiring) c.danger else c.accent
                        )
                    }
                    TotpRing(
                        progress = totp.progress,
                        ringColor = if (totp.isExpiring) c.danger else c.accent,
                        trackColor = c.field,
                        size = 38.dp,
                        strokeWidth = 3.5.dp
                    ) {
                        Text("${totp.secondsRemaining}", fontSize = 11.sp, fontWeight = FontWeight.SemiBold, color = c.text)
                    }
                }
            }
        }

        if (!detail.username.isNullOrBlank()) {
            DetailCopyField("用户名", detail.username, monospace = true, highlightSpaces = true, onCopy = {
                repo.copySensitive(detail.username, sensitive = false)
                onToast("用户名已复制")
            })
        }

        if (!detail.password.isNullOrBlank()) {
            DetailCopyField(
                label = "密码",
                value = if (showPassword) detail.password else "•".repeat(detail.password.length.coerceIn(8, 16)),
                monospace = true,
                highlightSpaces = showPassword,
                trailingExtra = {
                    IconButton(onClick = { showPassword = !showPassword }) {
                        Icon(
                            if (showPassword) Icons.Rounded.VisibilityOff else Icons.Rounded.Visibility,
                            contentDescription = "显示/隐藏",
                            tint = c.muted
                        )
                    }
                },
                onCopy = {
                    repo.copySensitive(detail.password, sensitive = true)
                    onToast("密码已复制（30 秒后自动清除）")
                }
            )
        }

        detail.uris.forEachIndexed { idx, uri ->
            DetailCopyField(if (idx == 0) "网址 / URI" else "网址 ${idx + 1}", uri, monospace = true, highlightSpaces = true, onCopy = {
                repo.copySensitive(uri, sensitive = false)
                onToast("网址已复制")
            })
        }

        detail.card?.let { card ->
            card.cardholderName?.let { DetailCopyField("持卡人", it, false) { repo.copySensitive(it, false); onToast("已复制") } }
            card.number?.let { DetailCopyField("卡号", it, true) { repo.copySensitive(it, true); onToast("卡号已复制") } }
            if (!card.expMonth.isNullOrBlank() || !card.expYear.isNullOrBlank()) {
                val exp = "${card.expMonth.orEmpty()}/${card.expYear.orEmpty()}"
                DetailCopyField("有效期", exp, true) { repo.copySensitive(exp, false); onToast("有效期已复制") }
            }
            card.code?.let { cvv ->
                DetailCopyField(
                    label = "安全码 (CVV)",
                    value = if (showCardCode) cvv else "•••",
                    monospace = true,
                    trailingExtra = {
                        IconButton(onClick = { showCardCode = !showCardCode }) {
                            Icon(if (showCardCode) Icons.Rounded.VisibilityOff else Icons.Rounded.Visibility, null, tint = c.muted)
                        }
                    },
                    onCopy = { repo.copySensitive(cvv, true); onToast("安全码已复制") }
                )
            }
        }

        detail.identity?.let { id ->
            listOfNotNull(
                id.firstName?.let { "名" to it },
                id.lastName?.let { "姓" to it },
                id.email?.let { "邮箱" to it },
                id.phone?.let { "电话" to it },
                id.address?.let { "地址" to it },
                id.ssn?.let { "证件号" to it }
            ).forEach { (k, v) ->
                DetailCopyField(k, v, false) { repo.copySensitive(v, true); onToast("$k 已复制") }
            }
        }

        detail.fields.forEach { f ->
            if (!f.value.isNullOrEmpty()) {
                DetailCopyField(f.name, if (f.hidden) "••••••" else f.value, f.hidden) {
                    repo.copySensitive(f.value, sensitive = f.hidden)
                    onToast("${f.name} 已复制")
                }
            }
        }

        if (!detail.notes.isNullOrBlank()) {
            DetailCopyField("备注", detail.notes, false) {
                repo.copySensitive(detail.notes, sensitive = true)
                onToast("备注已复制")
            }
        }

        Spacer(Modifier.height(4.dp))
        if (isAutofillAuthMode && onFillNow != null) {
            TamaPrimaryButton(
                text = "填充此条目",
                icon = Icons.Rounded.Shield,
                onClick = onFillNow,
                modifier = Modifier.fillMaxWidth()
            )
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                TamaSecondaryButton(text = "编辑后填充", icon = Icons.Rounded.Edit, onClick = onEdit, modifier = Modifier.weight(1f))
                TamaDangerButton(
                    text = if (confirmDelete) "确认删除" else "删除",
                    icon = Icons.Rounded.DeleteOutline,
                    onClick = {
                        if (confirmDelete) onDelete() else confirmDelete = true
                    },
                    modifier = Modifier.weight(1f)
                )
            }
        } else {
            Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                TamaPrimaryButton(text = "编辑", icon = Icons.Rounded.Edit, onClick = onEdit, modifier = Modifier.weight(1f))
                TamaDangerButton(
                    text = if (confirmDelete) "确认删除" else "删除",
                    icon = Icons.Rounded.DeleteOutline,
                    onClick = {
                        if (confirmDelete) onDelete() else confirmDelete = true
                    },
                    modifier = Modifier.weight(1f)
                )
            }
        }
    }
}

@Composable
private fun DetailCopyField(
    label: String,
    value: String,
    monospace: Boolean,
    highlightSpaces: Boolean = false,
    trailingExtra: (@Composable () -> Unit)? = null,
    onCopy: () -> Unit
) {
    val c = LocalTamaColors.current
    val hasWs = highlightSpaces && hasBoundaryWhitespace(value)
    val hasFw = highlightSpaces && hasFullWidthChars(value)
    TamaInset(
        modifier = Modifier.fillMaxWidth().clickable(onClick = onCopy),
        padding = PaddingValues(horizontal = 14.dp, vertical = 10.dp)
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Column(modifier = Modifier.weight(1f)) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    Text(label, fontSize = 11.5.sp, color = c.muted)
                    if (hasWs) {
                        TamaStatusPill("首尾含空格", TamaTone.Warn)
                    }
                    if (hasFw) {
                        TamaStatusPill("含全角字符", TamaTone.Danger)
                    }
                }
                Spacer(Modifier.height(2.dp))
                if (highlightSpaces) {
                    Text(
                        text = highlightCredentialAnomalies(value, c.warn, c.warnSoft, c.danger, c.dangerSoft),
                        fontSize = 14.sp,
                        fontFamily = if (monospace) FontFamily.Monospace else FontFamily.Default,
                        letterSpacing = if (monospace) 0.25.sp else 0.sp,
                        color = c.text
                    )
                } else {
                    Text(
                        text = value,
                        fontSize = 14.sp,
                        fontFamily = if (monospace) FontFamily.Monospace else FontFamily.Default,
                        letterSpacing = if (monospace) 0.25.sp else 0.sp,
                        color = c.text
                    )
                }
            }
            if (trailingExtra != null) trailingExtra()
            IconButton(onClick = onCopy) {
                Icon(Icons.Rounded.ContentCopy, contentDescription = "复制", tint = c.accent, modifier = Modifier.size(18.dp))
            }
        }
    }
}

@Composable
private fun BoundaryWhitespaceHint(
    fieldLabel: String,
    onTrim: () -> Unit
) {
    val c = LocalTamaColors.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(8.dp))
            .background(c.warnSoft)
            .clickable(onClick = onTrim)
            .padding(horizontal = 10.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        Text(
            text = "${fieldLabel}首尾包含空格（已标黄为 ·）",
            fontSize = 12.sp,
            color = c.warn,
            fontWeight = FontWeight.Medium
        )
        Text(
            text = "一键清除",
            fontSize = 12.sp,
            color = c.warn,
            fontWeight = FontWeight.Bold
        )
    }
}

@Composable
private fun FullWidthCharHint(
    fieldLabel: String,
    onConvert: () -> Unit
) {
    val c = LocalTamaColors.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clip(RoundedCornerShape(8.dp))
            .background(c.dangerSoft)
            .clickable(onClick = onConvert)
            .padding(horizontal = 10.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.SpaceBetween
    ) {
        Text(
            text = "${fieldLabel}含全角/中文标点（已标红）",
            fontSize = 12.sp,
            color = c.danger,
            fontWeight = FontWeight.Medium
        )
        Text(
            text = "一键转半角",
            fontSize = 12.sp,
            color = c.danger,
            fontWeight = FontWeight.Bold
        )
    }
}

@Composable
private fun CipherEditorSheet(
    repo: TamaRepository,
    initial: CipherDetail?,
    draftName: String = "",
    draftUri: String = "",
    draftUsername: String = "",
    folders: List<FolderItem>,
    primaryButtonLabel: String = "保存",
    onSaved: (name: String, username: String?, password: String?) -> Unit,
    onCancel: () -> Unit,
    onToast: (String) -> Unit
) {
    val c = LocalTamaColors.current
    val scope = rememberCoroutineScope()

    var type by remember { mutableIntStateOf(initial?.type ?: 1) }
    var name by remember { mutableStateOf(initial?.name ?: draftName) }
    var username by remember { mutableStateOf(initial?.username ?: draftUsername) }
    var password by remember { mutableStateOf(initial?.password.orEmpty()) }
    var uri by remember { mutableStateOf(initial?.uris?.firstOrNull() ?: draftUri) }
    var totp by remember { mutableStateOf(initial?.totp.orEmpty()) }
    var notes by remember { mutableStateOf(initial?.notes.orEmpty()) }
    var folderId by remember { mutableStateOf(initial?.folderId) }
    var favorite by remember { mutableStateOf(initial?.favorite ?: false) }

    // Card
    var cardholder by remember { mutableStateOf(initial?.card?.cardholderName.orEmpty()) }
    var cardNumber by remember { mutableStateOf(initial?.card?.number.orEmpty()) }
    var cardExpMonth by remember { mutableStateOf(initial?.card?.expMonth.orEmpty()) }
    var cardExpYear by remember { mutableStateOf(initial?.card?.expYear.orEmpty()) }
    var cardCode by remember { mutableStateOf(initial?.card?.code.orEmpty()) }

    // Identity
    var firstName by remember { mutableStateOf(initial?.identity?.firstName.orEmpty()) }
    var lastName by remember { mutableStateOf(initial?.identity?.lastName.orEmpty()) }
    var idEmail by remember { mutableStateOf(initial?.identity?.email.orEmpty()) }
    var idPhone by remember { mutableStateOf(initial?.identity?.phone.orEmpty()) }

    var showPwd by remember { mutableStateOf(false) }
    var saving by remember { mutableStateOf(false) }
    var showTotpScanner by remember { mutableStateOf(false) }

    Column(
        modifier = Modifier
            .fillMaxWidth()
            .imePadding()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 20.dp)
            .padding(bottom = 32.dp),
        verticalArrangement = Arrangement.spacedBy(10.dp)
    ) {
        Text(
            text = if (initial == null) "新建条目" else "编辑条目",
            fontSize = 18.sp,
            fontWeight = FontWeight.Bold,
            color = c.text
        )

        if (initial == null) {
            TamaSegmentedTabs(
                labels = listOf("登录", "安全笔记", "银行卡", "身份"),
                selectedIndex = (type - 1).coerceIn(0, 3),
                onChanged = { type = it + 1 }
            )
        }

        TamaTextField(value = name, onValueChange = { name = it }, label = "条目名称 *", placeholder = "例如 GitHub / 招商银行")

        when (type) {
            1 -> {
                val anomalyHighlight = remember(c.warn, c.warnSoft, c.danger, c.dangerSoft) {
                    CredentialAnomalyVisualTransformation(c.warn, c.warnSoft, c.danger, c.dangerSoft)
                }
                TamaTextField(
                    value = username,
                    onValueChange = { username = it },
                    label = "用户名 / 邮箱",
                    monospace = true,
                    visualTransformation = anomalyHighlight,
                    keyboardOptions = KeyboardOptions(
                        keyboardType = KeyboardType.Email,
                        autoCorrectEnabled = false
                    )
                )
                if (hasBoundaryWhitespace(username)) {
                    BoundaryWhitespaceHint("用户名") { username = username.trim() }
                }
                if (hasFullWidthChars(username)) {
                    FullWidthCharHint("用户名") { username = convertFullWidthToHalfWidth(username) }
                }
                TamaTextField(
                    value = password,
                    onValueChange = { password = it },
                    label = "密码",
                    monospace = true,
                    visualTransformation = if (showPwd) anomalyHighlight else PasswordVisualTransformation(),
                    keyboardOptions = KeyboardOptions(
                        keyboardType = KeyboardType.Password,
                        autoCorrectEnabled = false
                    ),
                    trailingIcon = {
                        Row {
                            IconButton(onClick = { showPwd = !showPwd }) {
                                Icon(if (showPwd) Icons.Rounded.VisibilityOff else Icons.Rounded.Visibility, null, tint = c.muted)
                            }
                            IconButton(onClick = {
                                scope.launch {
                                    val p = repo.prefs.value
                                    runCatching {
                                        repo.generatePassword(
                                            length = p.genLength,
                                            uppercase = p.genUppercase,
                                            lowercase = p.genLowercase,
                                            numbers = p.genNumbers,
                                            symbols = p.genSymbols
                                        )
                                    }.onSuccess { password = it; showPwd = true }
                                }
                            }) {
                                Icon(Icons.Rounded.AutoAwesome, contentDescription = "随机生成", tint = c.accent)
                            }
                        }
                    }
                )
                if (hasBoundaryWhitespace(password)) {
                    BoundaryWhitespaceHint("密码") { password = password.trim() }
                }
                if (hasFullWidthChars(password)) {
                    FullWidthCharHint("密码") { password = convertFullWidthToHalfWidth(password) }
                }
                TamaTextField(
                    value = uri,
                    onValueChange = { uri = it },
                    label = "网站地址 (URL)",
                    placeholder = "https://...",
                    monospace = true,
                    visualTransformation = anomalyHighlight,
                    keyboardOptions = KeyboardOptions(
                        keyboardType = KeyboardType.Uri,
                        autoCorrectEnabled = false
                    )
                )
                if (hasBoundaryWhitespace(uri)) {
                    BoundaryWhitespaceHint("网址") { uri = uri.trim() }
                }
                if (hasFullWidthChars(uri)) {
                    FullWidthCharHint("网址") { uri = convertFullWidthToHalfWidth(uri) }
                }
                TamaTextField(
                    value = totp,
                    onValueChange = { totp = it },
                    label = "TOTP 密钥 / otpauth://",
                    monospace = true,
                    visualTransformation = anomalyHighlight,
                    keyboardOptions = KeyboardOptions(
                        keyboardType = KeyboardType.Ascii,
                        autoCorrectEnabled = false
                    ),
                    trailingIcon = {
                        IconButton(onClick = { showTotpScanner = true }) {
                            Icon(Icons.Rounded.QrCodeScanner, contentDescription = "扫码录入 2FA", tint = c.accent)
                        }
                    }
                )
                if (hasFullWidthChars(totp)) {
                    FullWidthCharHint("TOTP 密钥") { totp = convertFullWidthToHalfWidth(totp) }
                }
            }
            3 -> {
                TamaTextField(value = cardholder, onValueChange = { cardholder = it }, label = "持卡人姓名")
                TamaTextField(value = cardNumber, onValueChange = { cardNumber = it }, label = "卡号", monospace = true)
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TamaTextField(value = cardExpMonth, onValueChange = { cardExpMonth = it }, label = "到期月", modifier = Modifier.weight(1f))
                    TamaTextField(value = cardExpYear, onValueChange = { cardExpYear = it }, label = "到期年", modifier = Modifier.weight(1f))
                    TamaTextField(value = cardCode, onValueChange = { cardCode = it }, label = "CVV", modifier = Modifier.weight(1f), monospace = true)
                }
            }
            4 -> {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TamaTextField(value = lastName, onValueChange = { lastName = it }, label = "姓", modifier = Modifier.weight(1f))
                    TamaTextField(value = firstName, onValueChange = { firstName = it }, label = "名", modifier = Modifier.weight(1f))
                }
                TamaTextField(value = idEmail, onValueChange = { idEmail = it }, label = "电子邮箱")
                TamaTextField(value = idPhone, onValueChange = { idPhone = it }, label = "联系电话")
            }
        }

        if (folders.isNotEmpty()) {
            Row(
                modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(6.dp)
            ) {
                VaultChip("无文件夹", folderId == null) { folderId = null }
                folders.forEach { f ->
                    VaultChip(f.name, folderId == f.id) { folderId = f.id }
                }
            }
        }

        TamaTextField(value = notes, onValueChange = { notes = it }, label = "安全备注", singleLine = false, minLines = 2)

        Spacer(Modifier.height(6.dp))
        Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            TamaSecondaryButton(text = "取消", enabled = !saving, onClick = onCancel, modifier = Modifier.weight(1f))
            TamaPrimaryButton(
                text = primaryButtonLabel,
                loading = saving,
                onClick = {
                    if (name.isBlank()) {
                        onToast("请填写条目名称")
                        return@TamaPrimaryButton
                    }
                    scope.launch {
                        saving = true
                        runCatching {
                            val cardData = if (type == 3) CipherCardData(
                                cardholderName = cardholder.ifBlank { null },
                                number = cardNumber.ifBlank { null },
                                expMonth = cardExpMonth.ifBlank { null },
                                expYear = cardExpYear.ifBlank { null },
                                code = cardCode.ifBlank { null }
                            ) else null
                            val idData = if (type == 4) CipherIdentityData(
                                firstName = firstName.ifBlank { null },
                                lastName = lastName.ifBlank { null },
                                email = idEmail.ifBlank { null },
                                phone = idPhone.ifBlank { null }
                            ) else null
                            if (initial == null) {
                                repo.createCipher(
                                    type = type, name = name.trim(),
                                    username = username.ifBlank { null },
                                    password = password.ifBlank { null },
                                    uri = uri.ifBlank { null },
                                    totp = totp.ifBlank { null },
                                    notes = notes.ifBlank { null },
                                    folderId = folderId, favorite = favorite,
                                    card = cardData, identity = idData
                                )
                            } else {
                                repo.updateCipher(
                                    id = initial.id, type = type, name = name.trim(),
                                    username = username.ifBlank { null },
                                    password = password.ifBlank { null },
                                    uri = uri.ifBlank { null },
                                    totp = totp.ifBlank { null },
                                    notes = notes.ifBlank { null },
                                    folderId = folderId, favorite = favorite,
                                    card = cardData, identity = idData
                                )
                            }
                        }.onSuccess {
                            saving = false
                            onSaved(name.trim(), username.ifBlank { null }, password.ifBlank { null })
                        }.onFailure {
                            saving = false
                            onToast(it.message ?: "保存失败")
                        }
                    }
                },
                modifier = Modifier.weight(1f)
            )
        }
    }

    if (showTotpScanner) {
        QrScannerDialog(
            title = "扫描 2FA 二维码",
            hint = "对准网站展示的 TOTP / Authenticator 二维码",
            onResult = { scanned ->
                totp = scanned.trim()
                showTotpScanner = false
                onToast("已识别并填入 TOTP 密钥")
            },
            onDismiss = { showTotpScanner = false }
        )
    }
}

@Composable
private fun FolderManagerDialog(
    repo: TamaRepository,
    folders: List<FolderItem>,
    onDismiss: () -> Unit,
    onChanged: () -> Unit,
    onToast: (String) -> Unit
) {
    val c = LocalTamaColors.current
    val scope = rememberCoroutineScope()
    var newName by remember { mutableStateOf("") }
    var renameTarget by remember { mutableStateOf<FolderItem?>(null) }
    var renameText by remember { mutableStateOf("") }

    AlertDialog(
        onDismissRequest = onDismiss,
        containerColor = c.card,
        title = { Text("文件夹管理", color = c.text, fontWeight = FontWeight.SemiBold) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TamaTextField(
                        value = newName,
                        onValueChange = { newName = it },
                        placeholder = "新文件夹名称",
                        modifier = Modifier.weight(1f)
                    )
                    TamaPrimaryButton(text = "创建", onClick = {
                        val trimmed = newName.trim()
                        if (trimmed.isEmpty()) return@TamaPrimaryButton
                        scope.launch {
                            runCatching { repo.createFolder(trimmed) }
                                .onSuccess { newName = ""; onToast("已创建文件夹"); onChanged() }
                                .onFailure { onToast(it.message ?: "创建失败") }
                        }
                    })
                }
                if (folders.isEmpty()) {
                    Text("暂无文件夹", fontSize = 13.sp, color = c.muted)
                } else {
                    Column(
                        modifier = Modifier.verticalScroll(rememberScrollState()),
                        verticalArrangement = Arrangement.spacedBy(6.dp)
                    ) {
                        folders.forEach { f ->
                            TamaInset(padding = PaddingValues(horizontal = 12.dp, vertical = 8.dp)) {
                                Row(verticalAlignment = Alignment.CenterVertically) {
                                    Icon(Icons.Rounded.Folder, null, tint = c.accent, modifier = Modifier.size(18.dp))
                                    Spacer(Modifier.width(8.dp))
                                    Text(f.name, fontSize = 13.5.sp, color = c.text, modifier = Modifier.weight(1f))
                                    IconButton(onClick = { renameTarget = f; renameText = f.name }) {
                                        Icon(Icons.Rounded.Edit, null, tint = c.muted, modifier = Modifier.size(16.dp))
                                    }
                                    IconButton(onClick = {
                                        scope.launch {
                                            runCatching { repo.deleteFolder(f.id) }
                                                .onSuccess { onToast("文件夹已删除"); onChanged() }
                                                .onFailure { onToast(it.message ?: "删除失败") }
                                        }
                                    }) {
                                        Icon(Icons.Rounded.DeleteOutline, null, tint = c.danger, modifier = Modifier.size(16.dp))
                                    }
                                }
                            }
                        }
                    }
                }
            }
        },
        confirmButton = {
            TextButton(onClick = onDismiss) { Text("完成", color = c.accent) }
        }
    )

    val rt = renameTarget
    if (rt != null) {
        AlertDialog(
            onDismissRequest = { renameTarget = null },
            containerColor = c.card,
            title = { Text("重命名文件夹", color = c.text) },
            text = { TamaTextField(value = renameText, onValueChange = { renameText = it }, label = "新名称") },
            confirmButton = {
                TextButton(onClick = {
                    val trimmed = renameText.trim()
                    if (trimmed.isEmpty()) return@TextButton
                    scope.launch {
                        runCatching { repo.renameFolder(rt.id, trimmed) }
                            .onSuccess { renameTarget = null; onToast("已重命名"); onChanged() }
                            .onFailure { onToast(it.message ?: "重命名失败") }
                    }
                }) { Text("保存", color = c.accent) }
            },
            dismissButton = { TextButton(onClick = { renameTarget = null }) { Text("取消", color = c.muted) } }
        )
    }
}
