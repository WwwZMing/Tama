package com.tama.app.ui.screens

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.pager.HorizontalPager
import androidx.compose.foundation.pager.rememberPagerState
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.outlined.AutoAwesome
import androidx.compose.material.icons.outlined.Cloud
import androidx.compose.material.icons.outlined.Settings
import androidx.compose.material.icons.outlined.Shield
import androidx.compose.material.icons.outlined.VerifiedUser
import androidx.compose.material.icons.outlined.VpnKey
import androidx.compose.material.icons.rounded.AutoAwesome
import androidx.compose.material.icons.rounded.Close
import androidx.compose.material.icons.rounded.Cloud
import androidx.compose.material.icons.rounded.Schedule
import androidx.compose.material.icons.rounded.Settings
import androidx.compose.material.icons.rounded.Shield
import androidx.compose.material.icons.rounded.VerifiedUser
import androidx.compose.material.icons.rounded.VpnKey
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tama.app.core.TamaRepository
import com.tama.app.core.TamaUiPrefs
import com.tama.app.platform.AutofillLaunchRequest
import com.tama.app.ui.components.LiquidGlassTabBar
import com.tama.app.ui.components.TamaAmbientBackground
import com.tama.app.ui.components.TamaNavTab
import com.tama.app.ui.theme.LocalTamaColors
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlin.math.abs
import kotlin.math.roundToInt

private val TamaTabs = listOf(
    TamaNavTab("保险库", Icons.Outlined.Shield, Icons.Rounded.Shield),
    TamaNavTab("生成", Icons.Outlined.AutoAwesome, Icons.Rounded.AutoAwesome),
    TamaNavTab("安全", Icons.Outlined.VerifiedUser, Icons.Rounded.VerifiedUser),
    TamaNavTab("账号", Icons.Outlined.Cloud, Icons.Rounded.Cloud),
    TamaNavTab("密钥", Icons.Outlined.VpnKey, Icons.Rounded.VpnKey),
    TamaNavTab("设置", Icons.Outlined.Settings, Icons.Rounded.Settings)
)

@Composable
fun HomeShell(
    repo: TamaRepository,
    isAutofillAuthMode: Boolean = false,
    onCompleteAutofill: ((label: String, username: String?, password: String?) -> Unit)? = null,
    onCancelAutofill: (() -> Unit)? = null,
    pendingAutofillRequest: AutofillLaunchRequest?,
    onAutofillRequestConsumed: () -> Unit,
    incomingDeepLink: String?,
    onDeepLinkConsumed: () -> Unit,
    shortcutTarget: String?,
    onShortcutConsumed: () -> Unit,
    onLocked: () -> Unit,
    onPrefsChanged: (TamaUiPrefs) -> Unit,
    onToast: (String) -> Unit
) {
    val c = LocalTamaColors.current
    val scope = rememberCoroutineScope()
    val prefs by repo.prefs.collectAsState()

    val pagerState = rememberPagerState(initialPage = 0, pageCount = { TamaTabs.size })
    var vaultRefreshSignal by remember { mutableIntStateOf(0) }
    var pendingOpenCipherId by remember { mutableStateOf<String?>(null) }
    var settingsDeepLink by remember { mutableStateOf<String?>(null) }
    var openUnifiedImportSignal by remember { mutableIntStateOf(0) }
    var preferPasskeysOnlyImport by remember { mutableStateOf(false) }
    var lastInteractionMs by remember { mutableLongStateOf(System.currentTimeMillis()) }
    var clockWarning by remember { mutableStateOf<String?>(null) }

    // 跨 Tab 保持保险库搜索词、筛选、数据与滚动位置
    val vaultState = remember { VaultTabState(initialQuery = pendingAutofillRequest?.query.orEmpty()) }
    var autofillSessionLabel by remember { mutableStateOf(pendingAutofillRequest?.query.orEmpty()) }

    LaunchedEffect(pendingAutofillRequest) {
        if (pendingAutofillRequest != null) {
            autofillSessionLabel = pendingAutofillRequest.query.removePrefix("www.")
            if (pagerState.currentPage != 0) {
                pagerState.animateScrollToPage(0)
            }
        }
    }

    // 系统返回键体验：非首页先滑回保险库；首页有搜索/筛选先清空
    BackHandler(enabled = pagerState.currentPage != 0 || vaultState.hasActiveFilterOrQuery) {
        if (pagerState.currentPage != 0) {
            scope.launch { pagerState.animateScrollToPage(0) }
        } else if (vaultState.hasActiveFilterOrQuery) {
            vaultState.clearAllFilters()
        }
    }

    // 深度链接闭环（tama://pair / tama://login 自动跳设置并弹出对应确认框）
    LaunchedEffect(incomingDeepLink) {
        val link = incomingDeepLink?.trim()
        if (link.isNullOrEmpty()) return@LaunchedEffect
        onDeepLinkConsumed()
        if (link.startsWith("tama://pair", ignoreCase = true) ||
            link.startsWith("tama://login", ignoreCase = true)
        ) {
            settingsDeepLink = link
            pagerState.animateScrollToPage(5)
        } else {
            onToast("未识别的深度链接：$link")
        }
    }

    // 桌面长按快捷方式路由
    LaunchedEffect(shortcutTarget) {
        val target = shortcutTarget ?: return@LaunchedEffect
        onShortcutConsumed()
        when (target) {
            "search" -> pagerState.animateScrollToPage(0)
            "generator" -> pagerState.animateScrollToPage(1)
            "lock" -> {
                repo.lock()
                onToast("保险库已锁定")
                onLocked()
            }
        }
    }

    // 解锁进入主页：静默推送离线写入队列 + 调度联网兜底任务
    LaunchedEffect(Unit) {
        repo.schedulePendingSync()
        runCatching { repo.flushPendingSync() }.onSuccess { res ->
            if (res.total > 0) {
                vaultRefreshSignal++
                onToast("已自动推送 ${res.total} 条离线变更")
            }
        }
    }

    // 静默网络校时
    LaunchedEffect(Unit) {
        runCatching { repo.syncClock(force = false) }.onSuccess { snap ->
            if (snap.isDrifted) {
                val absSec = abs(snap.skewSeconds)
                val mins = (absSec / 60.0).roundToInt()
                val dir = if (snap.skewSeconds < 0) "慢" else "快"
                val span = if (mins >= 1) "$mins 分钟" else "${absSec.roundToInt()} 秒"
                clockWarning = "系统时钟比网络时间$dir $span，验证码已自动校正"
            }
        }
    }

    // 无操作自动锁定计时器
    LaunchedEffect(prefs.autoLockMinutes, lastInteractionMs) {
        val minutes = prefs.autoLockMinutes
        if (minutes <= 0) return@LaunchedEffect
        delay(minutes * 60_000L)
        repo.lock()
        onToast("超时已自动锁定")
        onLocked()
    }

    val imeBottomPx = WindowInsets.ime.getBottom(LocalDensity.current)
    val keyboardOpen = imeBottomPx > 120

    TamaAmbientBackground(showGlow = false) {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .statusBarsPadding()
                .pointerInput(Unit) {
                    awaitPointerEventScope {
                        while (true) {
                            awaitPointerEvent(PointerEventPass.Initial)
                            lastInteractionMs = System.currentTimeMillis()
                        }
                    }
                }
        ) {
            Column(modifier = Modifier.fillMaxSize()) {
                if (isAutofillAuthMode) {
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .background(c.accentSoft)
                            .padding(horizontal = 14.dp, vertical = 9.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Icon(Icons.Rounded.Shield, contentDescription = null, tint = c.accent, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(8.dp))
                        Text(
                            text = if (autofillSessionLabel.isNotBlank()) "正在为 $autofillSessionLabel 自动填充" else "自动填充模式",
                            fontSize = 12.5.sp,
                            color = c.accent,
                            fontWeight = FontWeight.SemiBold,
                            modifier = Modifier.weight(1f)
                        )
                        if (onCancelAutofill != null) {
                            Text(
                                text = "取消",
                                fontSize = 12.5.sp,
                                color = c.text,
                                fontWeight = FontWeight.SemiBold,
                                modifier = Modifier
                                    .clickable { onCancelAutofill() }
                                    .padding(horizontal = 6.dp, vertical = 2.dp)
                            )
                        }
                    }
                }

                val warn = clockWarning
                if (warn != null) {
                    Row(
                        modifier = Modifier
                            .fillMaxWidth()
                            .background(c.warnSoft)
                            .padding(horizontal = 14.dp, vertical = 8.dp),
                        verticalAlignment = Alignment.CenterVertically
                    ) {
                        Icon(Icons.Rounded.Schedule, contentDescription = null, tint = c.warn, modifier = Modifier.size(15.dp))
                        Spacer(Modifier.width(8.dp))
                        Text(
                            text = warn,
                            fontSize = 12.sp,
                            color = c.warn,
                            fontWeight = FontWeight.Medium,
                            modifier = Modifier.weight(1f)
                        )
                        Icon(
                            Icons.Rounded.Close,
                            contentDescription = "关闭",
                            tint = c.warn,
                            modifier = Modifier.size(16.dp).clickable { clockWarning = null }
                        )
                    }
                }

                // 6-Tab 原生 120Hz 左右滑动切页（自动填充拾取模式下锁定单页聚焦）
                HorizontalPager(
                    state = pagerState,
                    beyondViewportPageCount = 1,
                    userScrollEnabled = !isAutofillAuthMode,
                    modifier = Modifier.weight(1f).fillMaxWidth()
                ) { page ->
                    when (page) {
                        0 -> VaultScreen(
                            repo = repo,
                            state = vaultState,
                            refreshSignal = vaultRefreshSignal,
                            isAutofillAuthMode = isAutofillAuthMode,
                            onCompleteAutofill = onCompleteAutofill,
                            pendingAutofillRequest = pendingAutofillRequest,
                            onAutofillRequestConsumed = onAutofillRequestConsumed,
                            pendingOpenCipherId = pendingOpenCipherId,
                            onPendingCipherConsumed = { pendingOpenCipherId = null },
                            onToast = onToast
                        )
                        1 -> GeneratorScreen(repo = repo, onToast = onToast)
                        2 -> WatchtowerScreen(
                            repo = repo,
                            onOpenCipher = { cipherId ->
                                pendingOpenCipherId = cipherId
                                scope.launch { pagerState.animateScrollToPage(0) }
                            },
                            onToast = onToast
                        )
                        3 -> AccountsScreen(
                            repo = repo,
                            onToast = onToast,
                            onVaultSynced = { vaultRefreshSignal++ }
                        )
                        4 -> PasskeysScreen(
                            repo = repo,
                            onNavigateToUnifiedImport = {
                                preferPasskeysOnlyImport = true
                                openUnifiedImportSignal++
                                scope.launch { pagerState.animateScrollToPage(5) }
                            },
                            onToast = onToast
                        )
                        5 -> SettingsScreen(
                            repo = repo,
                            incomingDeepLink = settingsDeepLink,
                            onDeepLinkConsumed = { settingsDeepLink = null },
                            openUnifiedImportSignal = openUnifiedImportSignal,
                            preferPasskeysOnlyImport = preferPasskeysOnlyImport,
                            onUnifiedImportConsumed = {
                                openUnifiedImportSignal = 0
                                preferPasskeysOnlyImport = false
                            },
                            onLocked = onLocked,
                            onPrefsChanged = onPrefsChanged,
                            onToast = onToast,
                            onVaultRestored = { vaultRefreshSignal++ }
                        )
                    }
                }
            }

            if (!keyboardOpen && !isAutofillAuthMode) {
                LiquidGlassTabBar(
                    tabs = TamaTabs,
                    currentIndex = pagerState.currentPage,
                    onSelected = { idx ->
                        scope.launch { pagerState.animateScrollToPage(idx) }
                    },
                    modifier = Modifier.align(Alignment.BottomCenter)
                )
            }
        }
    }
}
