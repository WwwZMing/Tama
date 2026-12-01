package com.tama.app

import android.content.Intent
import android.os.Bundle
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.splashscreen.SplashScreen.Companion.installSplashScreen
import androidx.fragment.app.FragmentActivity
import com.tama.app.core.AuthStatus
import com.tama.app.core.TamaCoreClient
import com.tama.app.core.TamaRepository
import com.tama.app.platform.AndroidPlatformHost
import com.tama.app.platform.AndroidPlatformState
import com.tama.app.platform.AutofillLaunchRequest
import com.tama.app.ui.components.TamaAmbientBackground
import com.tama.app.ui.screens.HomeShell
import com.tama.app.ui.screens.UnlockScreen
import com.tama.app.ui.theme.LocalTamaColors
import com.tama.app.ui.theme.TamaTheme
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.launch

/**
 * 纯 Kotlin + Jetpack Compose 主宿主 Activity（继承 FragmentActivity 以支持原生 BiometricPrompt）。
 *
 * 与 TamaAutofillService / TamaCredentialProviderService / TamaLockTileService 共享进程内同一份
 * C# NativeAOT libtama_core.so，零 Flutter / 零 MethodChannel / 零 GC Bridge 开销。
 */
open class MainActivity : FragmentActivity() {
    companion object {
        const val ACTION_SHORTCUT = "com.tama.app.ACTION_SHORTCUT"
        const val EXTRA_SHORTCUT_TARGET = "shortcut_target"
        const val EXTRA_AUTOFILL_QUERY = "autofill_query"
        const val EXTRA_AUTOFILL_AUTO_CREATE = "autofill_auto_create"
        const val EXTRA_AUTOFILL_USERNAME = "autofill_username"
    }

    protected open val isAutofillAuthMode: Boolean = false

    protected open fun finishWithAutofillResult(label: String, username: String?, password: String?) = Unit

    protected open fun cancelAutofillSession() = Unit

    private lateinit var platformHost: AndroidPlatformHost
    private lateinit var repo: TamaRepository
    private val deepLinkEvents = MutableSharedFlow<String>(extraBufferCapacity = 4)
    private val shortcutEvents = MutableSharedFlow<String>(extraBufferCapacity = 4)
    private val autofillEvents = MutableSharedFlow<AutofillLaunchRequest>(extraBufferCapacity = 4)
    private val resumeEvents = MutableSharedFlow<Unit>(extraBufferCapacity = 4)

    override fun onCreate(savedInstanceState: Bundle?) {
        if (!isAutofillAuthMode) {
            installSplashScreen()
        }
        enableEdgeToEdge()
        super.onCreate(savedInstanceState)

        AndroidPlatformState.setCurrentActivity(this)
        handleIncomingIntent(intent, isNewIntent = false)
        TamaCoreClient.ensureInitialized(applicationContext)

        platformHost = AndroidPlatformHost(this)
        platformHost.applyScreenSecurity(platformHost.getPrefs().preventScreenshots)
        repo = TamaRepository(platformHost)

        val initialShortcut = extractShortcutTarget(intent)

        setContent {
            TamaRootApp(
                repo = repo,
                initialShortcut = initialShortcut,
                isAutofillAuthMode = isAutofillAuthMode,
                onCompleteAutofill = if (isAutofillAuthMode) {
                    { label, username, password -> finishWithAutofillResult(label, username, password) }
                } else null,
                onCancelAutofill = if (isAutofillAuthMode) {
                    { cancelAutofillSession() }
                } else null,
                deepLinkEvents = deepLinkEvents,
                shortcutEvents = shortcutEvents,
                autofillEvents = autofillEvents,
                resumeEvents = resumeEvents
            )
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        handleIncomingIntent(intent, isNewIntent = true)
    }

    private fun handleIncomingIntent(intent: Intent?, isNewIntent: Boolean) {
        val link = intent?.dataString
        if (!link.isNullOrBlank()) {
            AndroidPlatformState.pushDeepLink(link)
            if (isNewIntent) deepLinkEvents.tryEmit(link)
        }
        val afQuery = intent?.getStringExtra(EXTRA_AUTOFILL_QUERY)
        if (!afQuery.isNullOrBlank()) {
            val req = AutofillLaunchRequest(
                query = afQuery,
                autoCreateIfEmpty = intent.getBooleanExtra(EXTRA_AUTOFILL_AUTO_CREATE, true),
                suggestedUsername = intent.getStringExtra(EXTRA_AUTOFILL_USERNAME)
            )
            AndroidPlatformState.pushAutofillRequest(req)
            if (isNewIntent) autofillEvents.tryEmit(req)
        }
        val shortcut = extractShortcutTarget(intent)
        if (!shortcut.isNullOrBlank()) {
            if (shortcut == "lock") {
                TamaCoreClient.lock()
            }
            if (isNewIntent) shortcutEvents.tryEmit(shortcut)
        }
    }

    private fun extractShortcutTarget(intent: Intent?): String? {
        if (intent?.action != ACTION_SHORTCUT) return null
        return intent.getStringExtra(EXTRA_SHORTCUT_TARGET)?.takeIf { it.isNotBlank() }
    }

    override fun onResume() {
        super.onResume()
        AndroidPlatformState.markResumed(this)
        resumeEvents.tryEmit(Unit)
    }

    override fun onPause() {
        AndroidPlatformState.markPaused(this)
        super.onPause()
    }

    override fun onDestroy() {
        AndroidPlatformState.clearCurrentActivity(this)
        platformHost.dispose()
        super.onDestroy()
    }
}

@Composable
private fun TamaRootApp(
    repo: TamaRepository,
    initialShortcut: String?,
    isAutofillAuthMode: Boolean,
    onCompleteAutofill: ((label: String, username: String?, password: String?) -> Unit)?,
    onCancelAutofill: (() -> Unit)?,
    deepLinkEvents: MutableSharedFlow<String>,
    shortcutEvents: MutableSharedFlow<String>,
    autofillEvents: MutableSharedFlow<AutofillLaunchRequest>,
    resumeEvents: MutableSharedFlow<Unit>
) {
    val prefs by repo.prefs.collectAsState()
    val scope = rememberCoroutineScope()

    var ready by remember { mutableStateOf(false) }
    var authStatus by remember { mutableStateOf(AuthStatus(isSetup = false, isUnlocked = false, bioUnlockAllowed = false)) }
    var pendingAutofill by remember { mutableStateOf<AutofillLaunchRequest?>(null) }
    var pendingDeepLink by remember { mutableStateOf<String?>(null) }
    var pendingShortcut by remember { mutableStateOf(initialShortcut) }
    var toastMessage by remember { mutableStateOf<String?>(null) }

    fun showToast(msg: String) {
        toastMessage = msg
    }

    suspend fun refreshAuth() {
        runCatching { repo.getAuthStatus() }.onSuccess { authStatus = it }
    }

    LaunchedEffect(toastMessage) {
        if (toastMessage != null) {
            delay(2600)
            toastMessage = null
        }
    }

    LaunchedEffect(Unit) {
        runCatching {
            repo.initialize()
            authStatus = repo.getAuthStatus()
            pendingAutofill = AndroidPlatformState.consumeAutofillRequest()
            AndroidPlatformState.consumeDeepLink()?.let { link ->
                pendingDeepLink = link
                if (!authStatus.isUnlocked) {
                    showToast("请先解锁保险库以处理深度链接")
                }
            }
        }.onFailure { ex ->
            showToast(ex.message ?: "核心初始化失败")
        }
        ready = true
    }

    // 返回前台时同步检查息屏/磁贴是否已锁定 + Autofill 搜索/新建接力 + 静默补推离线写入队列
    LaunchedEffect(Unit) {
        resumeEvents.collect {
            if (!ready) return@collect
            AndroidPlatformState.consumeAutofillRequest()?.let { pendingAutofill = it }
            refreshAuth()
            if (authStatus.isUnlocked) {
                launch {
                    runCatching { repo.flushPendingSync() }.onSuccess { res ->
                        if (res.total > 0) showToast("已自动推送 ${res.total} 条离线变更")
                    }
                }
            }
        }
    }

    LaunchedEffect(Unit) {
        autofillEvents.collect { req ->
            pendingAutofill = req
        }
    }

    LaunchedEffect(Unit) {
        deepLinkEvents.collect { link ->
            pendingDeepLink = link
            if (!authStatus.isUnlocked) {
                showToast("请先解锁保险库以继续配对/登录")
            }
        }
    }

    LaunchedEffect(Unit) {
        shortcutEvents.collect { target ->
            if (target == "lock") {
                repo.lock()
                refreshAuth()
                showToast("保险库已锁定")
            } else {
                pendingShortcut = target
            }
        }
    }

    TamaTheme(themeMode = prefs.themeMode) {
        val c = LocalTamaColors.current
        Box(modifier = Modifier.fillMaxSize()) {
            if (!ready) {
                TamaAmbientBackground {
                    Box(modifier = Modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
                        CircularProgressIndicator(color = c.accent)
                    }
                }
            } else if (!authStatus.isUnlocked) {
                UnlockScreen(
                    repo = repo,
                    authStatus = authStatus,
                    onUnlocked = { scope.launch { refreshAuth() } },
                    onToast = ::showToast
                )
            } else {
                HomeShell(
                    repo = repo,
                    isAutofillAuthMode = isAutofillAuthMode,
                    onCompleteAutofill = onCompleteAutofill,
                    onCancelAutofill = onCancelAutofill,
                    pendingAutofillRequest = pendingAutofill,
                    onAutofillRequestConsumed = { pendingAutofill = null },
                    incomingDeepLink = pendingDeepLink,
                    onDeepLinkConsumed = { pendingDeepLink = null },
                    shortcutTarget = pendingShortcut,
                    onShortcutConsumed = { pendingShortcut = null },
                    onLocked = { scope.launch { refreshAuth() } },
                    onPrefsChanged = { next -> repo.updatePrefs(next) },
                    onToast = ::showToast
                )
            }

            // 顶部胶囊 Toast 提示
            AnimatedVisibility(
                visible = toastMessage != null,
                enter = fadeIn(),
                exit = fadeOut(),
                modifier = Modifier
                    .align(Alignment.TopCenter)
                    .statusBarsPadding()
                    .padding(top = 12.dp, start = 20.dp, end = 20.dp)
            ) {
                val msg = toastMessage.orEmpty()
                val shape = RoundedCornerShape(999.dp)
                Box(
                    modifier = Modifier
                        .shadow(10.dp, shape)
                        .clip(shape)
                        .background(c.card)
                        .border(1.dp, c.hairline, shape)
                        .padding(horizontal = 16.dp, vertical = 10.dp)
                ) {
                    Text(
                        text = msg,
                        fontSize = 13.sp,
                        fontWeight = FontWeight.Medium,
                        color = c.text
                    )
                }
            }
        }
    }
}
