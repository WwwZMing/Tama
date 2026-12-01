package com.tama.app.ui.screens

import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Backup
import androidx.compose.material.icons.rounded.ContentCopy
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.Devices
import androidx.compose.material.icons.rounded.Download
import androidx.compose.material.icons.rounded.Fingerprint
import androidx.compose.material.icons.rounded.Info
import androidx.compose.material.icons.rounded.Key
import androidx.compose.material.icons.rounded.Lock
import androidx.compose.material.icons.automirrored.rounded.OpenInNew
import androidx.compose.material.icons.rounded.QrCode2
import androidx.compose.material.icons.rounded.QrCodeScanner
import androidx.compose.material.icons.rounded.Schedule
import androidx.compose.material.icons.rounded.Upload
import androidx.compose.material.icons.rounded.VpnKey
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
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
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tama.app.core.ClockSnapshot
import com.tama.app.core.KdbxGroup
import com.tama.app.core.PairedTrustedDevice
import com.tama.app.core.PickedFile
import com.tama.app.core.RecoveryKit
import com.tama.app.core.TamaRepository
import com.tama.app.core.TamaUiPrefs
import com.tama.app.core.TrustedDevicePairingOffer
import com.tama.app.core.UnifiedImportPreview
import com.tama.app.core.VaultAccessStatus
import com.tama.app.ui.components.QrScannerDialog
import com.tama.app.ui.components.TamaCard
import com.tama.app.ui.components.TamaDangerButton
import com.tama.app.ui.components.TamaInset
import com.tama.app.ui.components.TamaPageHeader
import com.tama.app.ui.components.TamaPrimaryButton
import com.tama.app.ui.components.TamaQrCode
import com.tama.app.ui.components.TamaSecondaryButton
import com.tama.app.ui.components.TamaSectionTitle
import com.tama.app.ui.components.TamaSegmentedTabs
import com.tama.app.ui.components.TamaStatusPill
import com.tama.app.ui.components.TamaTextField
import com.tama.app.ui.components.TamaTone
import com.tama.app.ui.theme.LocalTamaColors
import kotlinx.coroutines.launch
import kotlin.math.abs

@Composable
fun SettingsScreen(
    repo: TamaRepository,
    incomingDeepLink: String? = null,
    onDeepLinkConsumed: () -> Unit = {},
    openUnifiedImportSignal: Int = 0,
    preferPasskeysOnlyImport: Boolean = false,
    onUnifiedImportConsumed: () -> Unit = {},
    onLocked: () -> Unit,
    onPrefsChanged: (TamaUiPrefs) -> Unit,
    onToast: (String) -> Unit,
    onVaultRestored: () -> Unit
) {
    val c = LocalTamaColors.current
    val scope = rememberCoroutineScope()
    val prefs by repo.prefs.collectAsState()
    val platformInfo by repo.platformInfo.collectAsState()
    val coreVersion by repo.coreVersion.collectAsState()

    var accessStatus by remember { mutableStateOf<VaultAccessStatus?>(null) }
    var pairedDevices by remember { mutableStateOf<List<PairedTrustedDevice>>(emptyList()) }
    var clockSnap by remember { mutableStateOf<ClockSnapshot?>(null) }

    // 各类弹窗状态
    var showBioPasswordDialog by remember { mutableStateOf(false) }
    var showPassphraseDialog by remember { mutableStateOf(false) }
    var recoveryKit by remember { mutableStateOf<RecoveryKit?>(null) }
    var pairingOffer by remember { mutableStateOf<TrustedDevicePairingOffer?>(null) }
    var showImportPairingDialog by remember { mutableStateOf(false) }
    var importPairingInitialPayload by remember { mutableStateOf("") }
    var showLoginRequestDialog by remember { mutableStateOf(false) }
    var loginRequestInitialPayload by remember { mutableStateOf("") }
    var showUnifiedImportEntry by remember { mutableStateOf(false) }
    var unifiedImportPreferPasskeys by remember { mutableStateOf(false) }
    var pendingUnifiedImport by remember { mutableStateOf<Pair<PickedFile, UnifiedImportPreview>?>(null) }
    var pendingKdbxFile by remember { mutableStateOf<PickedFile?>(null) }

    fun pickUnifiedJsonForImport(preferPasskeys: Boolean) {
        scope.launch {
            runCatching {
                val picked = repo.pickFile("application/json") ?: return@runCatching null
                val preview = repo.previewUnifiedImport(picked.base64)
                picked to preview
            }.onSuccess { pair ->
                if (pair != null) {
                    unifiedImportPreferPasskeys = preferPasskeys
                    pendingUnifiedImport = pair
                }
            }.onFailure { onToast(it.message ?: "解析备份失败") }
        }
    }

    LaunchedEffect(openUnifiedImportSignal) {
        if (openUnifiedImportSignal > 0) {
            unifiedImportPreferPasskeys = preferPasskeysOnlyImport
            showUnifiedImportEntry = true
            onUnifiedImportConsumed()
        }
    }

    fun reloadStatus() {
        scope.launch {
            runCatching { repo.getVaultAccessStatus() }.onSuccess { accessStatus = it }
            runCatching { repo.listPairedDevices() }.onSuccess { pairedDevices = it }
            runCatching { repo.getLastClockSnapshot() }.onSuccess { clockSnap = it }
        }
    }

    LaunchedEffect(Unit) { reloadStatus() }

    LaunchedEffect(incomingDeepLink) {
        val link = incomingDeepLink?.trim()
        if (link.isNullOrEmpty()) return@LaunchedEffect
        onDeepLinkConsumed()
        when {
            link.startsWith("tama://pair", ignoreCase = true) -> {
                importPairingInitialPayload = link
                showImportPairingDialog = true
            }
            link.startsWith("tama://login", ignoreCase = true) -> {
                loginRequestInitialPayload = link
                showLoginRequestDialog = true
            }
        }
    }

    val themeIndex = when (prefs.themeMode) {
        "dark" -> 1
        "light" -> 2
        else -> 0
    }
    val autoLockOptions = listOf(1, 5, 15, 30, 0)
    val autoLockLabels = listOf("1分", "5分", "15分", "30分", "从不")
    val autoLockIndex = autoLockOptions.indexOf(prefs.autoLockMinutes).coerceAtLeast(1)

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(start = 16.dp, end = 16.dp, bottom = 110.dp),
        verticalArrangement = Arrangement.spacedBy(12.dp)
    ) {
        item {
            TamaPageHeader(title = "设置", subtitle = "安全策略、系统集成、恢复方案与备份")
        }

        // 1. 外观与锁定
        item {
            TamaSectionTitle("外观与锁定")
            TamaCard(padding = PaddingValues(16.dp)) {
                Text("界面主题", fontSize = 13.5.sp, fontWeight = FontWeight.Medium, color = c.text)
                Spacer(Modifier.height(8.dp))
                TamaSegmentedTabs(
                    labels = listOf("跟随系统", "深色", "浅色"),
                    selectedIndex = themeIndex,
                    onChanged = { idx ->
                        val mode = when (idx) {
                            1 -> "dark"
                            2 -> "light"
                            else -> "system"
                        }
                        onPrefsChanged(prefs.copy(themeMode = mode))
                    }
                )
                Spacer(Modifier.height(14.dp))
                Text("无操作自动锁定", fontSize = 13.5.sp, fontWeight = FontWeight.Medium, color = c.text)
                Spacer(Modifier.height(8.dp))
                TamaSegmentedTabs(
                    labels = autoLockLabels,
                    selectedIndex = autoLockIndex,
                    onChanged = { idx ->
                        onPrefsChanged(prefs.copy(autoLockMinutes = autoLockOptions[idx]))
                    }
                )
                Spacer(Modifier.height(10.dp))
                SettingsSwitchRow("息屏时立即锁定并清零密钥", prefs.lockOnScreenOff) {
                    onPrefsChanged(prefs.copy(lockOnScreenOff = it))
                }
                SettingsSwitchRow("启动解锁页自动弹出指纹验证", prefs.autoBioPrompt) {
                    onPrefsChanged(prefs.copy(autoBioPrompt = it))
                }
                SettingsSwitchRow("防截屏与多任务预览隐藏内容 (FLAG_SECURE)", prefs.preventScreenshots) {
                    onPrefsChanged(prefs.copy(preventScreenshots = it))
                }
            }
        }

        // 2. 生物识别与系统服务
        item {
            TamaSectionTitle("生物识别与系统集成")
            TamaCard(padding = PaddingValues(16.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.Rounded.Fingerprint, null, tint = c.accent, modifier = Modifier.size(20.dp))
                        Spacer(Modifier.width(8.dp))
                        Text("Android KeyStore 生物识别解锁", fontSize = 14.sp, fontWeight = FontWeight.Medium, color = c.text)
                    }
                    TamaStatusPill(
                        text = if (platformInfo.biometricConfigured) "已开启" else if (platformInfo.biometricAvailable) "未配置" else "不可用",
                        tone = if (platformInfo.biometricConfigured) TamaTone.Ok else TamaTone.Neutral
                    )
                }
                Spacer(Modifier.height(10.dp))
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    if (platformInfo.biometricConfigured) {
                        TamaSecondaryButton(
                            text = "测试验证",
                            onClick = {
                                scope.launch {
                                    val ok = repo.testBiometric()
                                    onToast(if (ok) "系统生物识别验证通过" else "验证未通过或已取消")
                                }
                            },
                            modifier = Modifier.weight(1f)
                        )
                        TamaDangerButton(
                            text = "关闭生物识别",
                            onClick = {
                                scope.launch {
                                    runCatching { repo.clearBiometric() }
                                        .onSuccess { onToast("已清除生物识别密钥"); reloadStatus() }
                                        .onFailure { onToast(it.message ?: "清除失败") }
                                }
                            },
                            modifier = Modifier.weight(1f)
                        )
                    } else if (platformInfo.biometricAvailable) {
                        TamaPrimaryButton(
                            text = "开启指纹 / 面容解锁",
                            icon = Icons.Rounded.Fingerprint,
                            onClick = { showBioPasswordDialog = true },
                            modifier = Modifier.fillMaxWidth()
                        )
                    }
                }
                Spacer(Modifier.height(12.dp))
                HorizontalDivider(color = c.separator)
                Spacer(Modifier.height(12.dp))
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TamaSecondaryButton(
                        text = "系统自动填充设置",
                        icon = Icons.AutoMirrored.Rounded.OpenInNew,
                        onClick = { repo.openAutofillSettings() },
                        modifier = Modifier.weight(1f)
                    )
                    TamaSecondaryButton(
                        text = "通行密钥提供程序",
                        icon = Icons.Rounded.VpnKey,
                        onClick = { repo.openSystemPasskeySettings() },
                        modifier = Modifier.weight(1f)
                    )
                }
            }
        }

        // 3. 恢复方式与可信设备
        item {
            TamaSectionTitle("恢复方式与可信设备")
            TamaCard(padding = PaddingValues(16.dp)) {
                val st = accessStatus
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Text("恢复短语", fontSize = 14.sp, fontWeight = FontWeight.Medium, color = c.text)
                    TamaStatusPill(
                        if (st?.hasRecoveryPassphrase == true) "已设置" else "未设置",
                        if (st?.hasRecoveryPassphrase == true) TamaTone.Ok else TamaTone.Neutral
                    )
                }
                Spacer(Modifier.height(8.dp))
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TamaSecondaryButton(
                        text = if (st?.hasRecoveryPassphrase == true) "更新恢复短语" else "设置恢复短语",
                        icon = Icons.Rounded.Key,
                        onClick = { showPassphraseDialog = true },
                        modifier = Modifier.weight(1f)
                    )
                    if (st?.hasRecoveryPassphrase == true) {
                        TamaDangerButton(
                            text = "清除",
                            onClick = {
                                scope.launch {
                                    runCatching { repo.clearRecoveryPassphrase() }
                                        .onSuccess { onToast("恢复短语已清除"); reloadStatus() }
                                        .onFailure { onToast(it.message ?: "清除失败") }
                                }
                            }
                        )
                    }
                }

                Spacer(Modifier.height(12.dp))
                HorizontalDivider(color = c.separator)
                Spacer(Modifier.height(12.dp))

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Text("2-of-3 门限恢复工具包", fontSize = 14.sp, fontWeight = FontWeight.Medium, color = c.text)
                    TamaStatusPill(
                        if (st?.hasRecovery == true) "已激活" else "未生成",
                        if (st?.hasRecovery == true) TamaTone.Ok else TamaTone.Neutral
                    )
                }
                Spacer(Modifier.height(8.dp))
                TamaSecondaryButton(
                    text = "生成 3 份恢复份额 (Shamir 2-of-3)",
                    icon = Icons.Rounded.Backup,
                    onClick = {
                        scope.launch {
                            runCatching { repo.createRecoveryKit() }
                                .onSuccess { recoveryKit = it }
                                .onFailure { onToast(it.message ?: "生成失败") }
                        }
                    },
                    modifier = Modifier.fillMaxWidth()
                )

                Spacer(Modifier.height(12.dp))
                HorizontalDivider(color = c.separator)
                Spacer(Modifier.height(12.dp))

                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.Rounded.Devices, null, tint = c.accent, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(6.dp))
                        Text("离线可信设备 (${pairedDevices.size})", fontSize = 14.sp, fontWeight = FontWeight.Medium, color = c.text)
                    }
                }
                Spacer(Modifier.height(8.dp))
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TamaSecondaryButton(
                        text = "发起配对码",
                        icon = Icons.Rounded.QrCode2,
                        onClick = {
                            scope.launch {
                                runCatching { repo.createPairingOffer() }
                                    .onSuccess { pairingOffer = it }
                                    .onFailure { onToast(it.message ?: "发起配对失败") }
                            }
                        },
                        modifier = Modifier.weight(1f)
                    )
                    TamaSecondaryButton(
                        text = "导入配对",
                        onClick = { showImportPairingDialog = true },
                        modifier = Modifier.weight(1f)
                    )
                }
                Spacer(Modifier.height(6.dp))
                TamaSecondaryButton(
                    text = "协助已配对设备登录（读取登录请求）",
                    onClick = { showLoginRequestDialog = true },
                    modifier = Modifier.fillMaxWidth()
                )

                if (pairedDevices.isNotEmpty()) {
                    Spacer(Modifier.height(10.dp))
                    pairedDevices.forEach { dev ->
                        TamaInset(
                            modifier = Modifier.fillMaxWidth().padding(vertical = 3.dp),
                            padding = PaddingValues(horizontal = 12.dp, vertical = 8.dp)
                        ) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Column(modifier = Modifier.weight(1f)) {
                                    Text(dev.name, fontSize = 13.5.sp, fontWeight = FontWeight.Medium, color = c.text)
                                    Text(
                                        if (dev.side == 0) "已授权可信设备" else "本机保存的恢复链接",
                                        fontSize = 11.5.sp,
                                        color = c.muted
                                    )
                                }
                                if (dev.side == 1) {
                                    TextButton(onClick = {
                                        scope.launch {
                                            runCatching { repo.revealRecoveryCode(dev.id) }
                                                .onSuccess { code ->
                                                    repo.copySensitive(code.code, sensitive = true)
                                                    onToast("恢复码 ${code.code} 已复制")
                                                }
                                                .onFailure { onToast(it.message ?: "生成失败") }
                                        }
                                    }) { Text("出示恢复码", color = c.accent, fontSize = 12.sp) }
                                }
                                IconButton(onClick = {
                                    scope.launch {
                                        runCatching { repo.removePairedDevice(dev.id, dev.side) }
                                            .onSuccess { onToast("已解除配对"); reloadStatus() }
                                            .onFailure { onToast(it.message ?: "移除失败") }
                                    }
                                }) {
                                    Icon(Icons.Rounded.DeleteOutline, null, tint = c.danger, modifier = Modifier.size(18.dp))
                                }
                            }
                        }
                    }
                }
            }
        }

        // 4. 数据导入与导出
        item {
            TamaSectionTitle("数据导入与导出")
            TamaCard(padding = PaddingValues(16.dp)) {
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TamaSecondaryButton(
                        text = "导出 Tama 备份",
                        icon = Icons.Rounded.Download,
                        onClick = {
                            scope.launch {
                                runCatching {
                                    val payload = repo.buildTamaExport()
                                    val saved = repo.saveTextFile(payload.fileName, payload.json)
                                    payload to saved
                                }.onSuccess { (payload, saved) ->
                                    if (saved != null) onToast("已导出 ${payload.count} 条到 $saved")
                                }.onFailure { onToast(it.message ?: "导出失败") }
                            }
                        },
                        modifier = Modifier.weight(1f)
                    )
                    TamaSecondaryButton(
                        text = "导出 Bitwarden",
                        icon = Icons.Rounded.Download,
                        onClick = {
                            scope.launch {
                                runCatching {
                                    val payload = repo.buildBitwardenExport()
                                    val saved = repo.saveTextFile(payload.fileName, payload.json)
                                    payload to saved
                                }.onSuccess { (payload, saved) ->
                                    if (saved != null) onToast("已导出 ${payload.count} 条到 $saved")
                                }.onFailure { onToast(it.message ?: "导出失败") }
                            }
                        },
                        modifier = Modifier.weight(1f)
                    )
                }
                Spacer(Modifier.height(8.dp))
                Row(modifier = Modifier.fillMaxWidth(), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    TamaPrimaryButton(
                        text = "统一导入 (JSON)",
                        icon = Icons.Rounded.Upload,
                        onClick = { pickUnifiedJsonForImport(preferPasskeys = false) },
                        modifier = Modifier.weight(1f)
                    )
                    TamaSecondaryButton(
                        text = "导入 KeePass",
                        icon = Icons.Rounded.Upload,
                        onClick = {
                            scope.launch {
                                runCatching { repo.pickFile("*/*") }
                                    .onSuccess { if (it != null) pendingKdbxFile = it }
                                    .onFailure { onToast(it.message ?: "选择文件失败") }
                            }
                        },
                        modifier = Modifier.weight(1f)
                    )
                }
                Spacer(Modifier.height(6.dp))
                Text(
                    text = "统一导入支持 C# 自动识别 Tama 备份与 Bitwarden 明文 JSON，可按需勾选密码条目、文件夹与通行密钥。",
                    fontSize = 11.5.sp,
                    color = c.muted
                )
            }
        }

        // 5. 网络校时与核心信息
        item {
            TamaSectionTitle("网络校时与核心信息")
            TamaCard(padding = PaddingValues(16.dp)) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.SpaceBetween
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        Icon(Icons.Rounded.Schedule, null, tint = c.accent, modifier = Modifier.size(18.dp))
                        Spacer(Modifier.width(8.dp))
                        Column {
                            Text("TOTP 网络校时", fontSize = 14.sp, fontWeight = FontWeight.Medium, color = c.text)
                            Text(
                                text = clockSnap?.let {
                                    if (it.isDrifted) "偏差 ${abs(it.skewSeconds).toInt()} 秒（已自动校正）"
                                    else "时钟准确（偏差 ${String.format("%.1f", abs(it.skewSeconds))} 秒）"
                                } ?: "尚未校时",
                                fontSize = 12.sp,
                                color = if (clockSnap?.isDrifted == true) c.warn else c.muted
                            )
                        }
                    }
                    TamaSecondaryButton(text = "立即校时", onClick = {
                        scope.launch {
                            runCatching { repo.syncClock(force = true) }
                                .onSuccess { clockSnap = it; onToast("网络校时完成") }
                                .onFailure { onToast(it.message ?: "校时失败") }
                        }
                    })
                }

                Spacer(Modifier.height(12.dp))
                HorizontalDivider(color = c.separator)
                Spacer(Modifier.height(12.dp))

                Row(verticalAlignment = Alignment.Top) {
                    Icon(Icons.Rounded.Info, null, tint = c.muted, modifier = Modifier.size(18.dp))
                    Spacer(Modifier.width(8.dp))
                    Column(verticalArrangement = Arrangement.spacedBy(3.dp)) {
                        Text(
                            "Tama Android · 纯 Kotlin + Jetpack Compose",
                            fontSize = 13.5.sp,
                            fontWeight = FontWeight.SemiBold,
                            color = c.text
                        )
                        coreVersion?.let { v ->
                            Text("核心版本：${v.version} (${v.runtime})", fontSize = 12.sp, color = c.muted)
                            Text("加密引擎：${v.sqlite}", fontSize = 12.sp, color = c.muted)
                        }
                        Text("数据目录：${platformInfo.dataDir}", fontSize = 11.5.sp, color = c.muted)
                    }
                }
            }
        }

        // 6. 立即锁定
        item {
            TamaDangerButton(
                text = "立即锁定保险库",
                icon = Icons.Rounded.Lock,
                onClick = {
                    scope.launch {
                        repo.lock()
                        onToast("保险库已锁定")
                        onLocked()
                    }
                },
                modifier = Modifier.fillMaxWidth()
            )
        }
    }

    // 开启生物识别确认主密码弹窗
    if (showBioPasswordDialog) {
        var pwd by remember { mutableStateOf("") }
        var busy by remember { mutableStateOf(false) }
        AlertDialog(
            onDismissRequest = { if (!busy) showBioPasswordDialog = false },
            containerColor = c.card,
            title = { Text("验证主密码以开启生物识别", color = c.text) },
            text = {
                TamaTextField(
                    value = pwd,
                    onValueChange = { pwd = it },
                    label = "当前主密码",
                    visualTransformation = PasswordVisualTransformation()
                )
            },
            confirmButton = {
                TamaPrimaryButton(text = "确认开启", loading = busy, onClick = {
                    scope.launch {
                        busy = true
                        runCatching { repo.configureBiometric(pwd) }
                            .onSuccess {
                                busy = false
                                showBioPasswordDialog = false
                                onToast("生物识别解锁已开启")
                                reloadStatus()
                            }
                            .onFailure {
                                busy = false
                                onToast(it.message ?: "配置失败")
                            }
                    }
                })
            },
            dismissButton = { TextButton(onClick = { showBioPasswordDialog = false }) { Text("取消", color = c.muted) } }
        )
    }

    // 设置恢复短语弹窗
    if (showPassphraseDialog) {
        var phrase by remember { mutableStateOf("") }
        AlertDialog(
            onDismissRequest = { showPassphraseDialog = false },
            containerColor = c.card,
            title = { Text("设置恢复短语", color = c.text) },
            text = {
                TamaTextField(
                    value = phrase,
                    onValueChange = { phrase = it },
                    label = "高熵恢复短语",
                    placeholder = "建议 4 个以上随机词组合",
                    singleLine = false,
                    minLines = 2
                )
            },
            confirmButton = {
                TamaPrimaryButton(text = "保存", onClick = {
                    scope.launch {
                        runCatching { repo.setRecoveryPassphrase(phrase.trim()) }
                            .onSuccess { showPassphraseDialog = false; onToast("恢复短语已设置"); reloadStatus() }
                            .onFailure { onToast(it.message ?: "设置失败") }
                    }
                })
            },
            dismissButton = { TextButton(onClick = { showPassphraseDialog = false }) { Text("取消", color = c.muted) } }
        )
    }

    // 2-of-3 恢复份额展示与提交弹窗
    val kit = recoveryKit
    if (kit != null) {
        AlertDialog(
            onDismissRequest = { recoveryKit = null },
            containerColor = c.card,
            title = { Text("妥善保存 3 份恢复份额", color = c.text) },
            text = {
                Column(
                    modifier = Modifier.verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Text("任意 2 份即可恢复保险库。请抄录或分别保存后点击「确认激活」。", fontSize = 12.5.sp, color = c.muted)
                    kit.shares.forEachIndexed { idx, s ->
                        TamaInset(
                            modifier = Modifier.fillMaxWidth().clickable {
                                repo.copySensitive(s, sensitive = true)
                                onToast("份额 ${idx + 1} 已复制")
                            },
                            padding = PaddingValues(10.dp)
                        ) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Column(modifier = Modifier.weight(1f)) {
                                    Text("份额 ${idx + 1}", fontSize = 11.5.sp, color = c.accent, fontWeight = FontWeight.SemiBold)
                                    Text(s, fontSize = 11.5.sp, fontFamily = FontFamily.Monospace, color = c.text)
                                }
                                Icon(Icons.Rounded.ContentCopy, null, tint = c.muted, modifier = Modifier.size(16.dp))
                            }
                        }
                    }
                }
            },
            confirmButton = {
                TamaPrimaryButton(text = "确认激活", onClick = {
                    scope.launch {
                        runCatching { repo.commitRecoveryKit(kit.envelopeJson) }
                            .onSuccess { recoveryKit = null; onToast("恢复工具包已激活"); reloadStatus() }
                            .onFailure { onToast(it.message ?: "激活失败") }
                    }
                })
            },
            dismissButton = { TextButton(onClick = { recoveryKit = null }) { Text("取消", color = c.muted) } }
        )
    }

    // 发起可信设备配对二维码弹窗
    val offer = pairingOffer
    if (offer != null) {
        var mutualInput by remember { mutableStateOf("") }
        AlertDialog(
            onDismissRequest = {
                scope.launch { runCatching { repo.cancelPairing(offer.offerId) } }
                pairingOffer = null
            },
            containerColor = c.card,
            title = { Text("可信设备离线配对", color = c.text) },
            text = {
                Column(
                    modifier = Modifier.verticalScroll(rememberScrollState()),
                    horizontalAlignment = Alignment.CenterHorizontally,
                    verticalArrangement = Arrangement.spacedBy(10.dp)
                ) {
                    TamaQrCode(data = offer.qrPayload, size = 180.dp)
                    TamaInset(
                        modifier = Modifier.fillMaxWidth().clickable {
                            repo.copySensitive(offer.qrPayload, sensitive = true)
                            onToast("配对载荷已复制")
                        },
                        padding = PaddingValues(10.dp)
                    ) {
                        Text("配对码：${offer.pairingCode}", fontFamily = FontFamily.Monospace, fontWeight = FontWeight.Bold, color = c.accent)
                        Text("双向核验码：${offer.mutualCode}", fontFamily = FontFamily.Monospace, fontSize = 12.sp, color = c.text)
                    }
                    TamaTextField(
                        value = mutualInput,
                        onValueChange = { mutualInput = it },
                        label = "输入对方确认的双向核验码",
                        monospace = true
                    )
                }
            },
            confirmButton = {
                TamaPrimaryButton(text = "完成配对", onClick = {
                    scope.launch {
                        runCatching { repo.commitPairing(offer.offerId, mutualInput.trim()) }
                            .onSuccess { pairingOffer = null; onToast("可信设备配对成功"); reloadStatus() }
                            .onFailure { onToast(it.message ?: "确认失败") }
                    }
                })
            },
            dismissButton = {
                TextButton(onClick = {
                    scope.launch { runCatching { repo.cancelPairing(offer.offerId) } }
                    pairingOffer = null
                }) { Text("取消", color = c.muted) }
            }
        )
    }

    // 导入配对弹窗（支持相机扫码 & DeepLink 预填）
    if (showImportPairingDialog) {
        var qrPayload by remember(importPairingInitialPayload) { mutableStateOf(importPairingInitialPayload) }
        var pairingCode by remember { mutableStateOf("") }
        var scanning by remember { mutableStateOf(false) }
        AlertDialog(
            onDismissRequest = { showImportPairingDialog = false; importPairingInitialPayload = "" },
            containerColor = c.card,
            title = { Text("导入可信设备配对", color = c.text) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    TamaSecondaryButton(
                        text = "相机扫描配对二维码",
                        icon = Icons.Rounded.QrCodeScanner,
                        onClick = { scanning = true },
                        modifier = Modifier.fillMaxWidth()
                    )
                    TamaTextField(
                        value = qrPayload,
                        onValueChange = { qrPayload = it },
                        label = "配对二维码文本 (tama://pair...)",
                        singleLine = false,
                        minLines = 2
                    )
                    TamaTextField(value = pairingCode, onValueChange = { pairingCode = it }, label = "配对码", monospace = true)
                }
            },
            confirmButton = {
                TamaPrimaryButton(text = "导入", onClick = {
                    scope.launch {
                        runCatching { repo.importPairing(qrPayload.trim(), pairingCode.trim()) }
                            .onSuccess { res ->
                                showImportPairingDialog = false
                                importPairingInitialPayload = ""
                                onToast("已导入 ${res.sourceDeviceName}，核验码：${res.mutualCode}")
                                reloadStatus()
                            }
                            .onFailure { onToast(it.message ?: "导入配对失败") }
                    }
                })
            },
            dismissButton = {
                TextButton(onClick = { showImportPairingDialog = false; importPairingInitialPayload = "" }) {
                    Text("取消", color = c.muted)
                }
            }
        )
        if (scanning) {
            QrScannerDialog(
                title = "扫描配对二维码",
                hint = "对准另一台设备上的 Tama 配对二维码",
                onResult = { scanned ->
                    qrPayload = scanned.trim()
                    scanning = false
                    onToast("已识别配对二维码")
                },
                onDismiss = { scanning = false }
            )
        }
    }

    // 协助登录读取请求弹窗（支持相机扫码 & DeepLink 预填）
    if (showLoginRequestDialog) {
        var qrPayload by remember(loginRequestInitialPayload) { mutableStateOf(loginRequestInitialPayload) }
        var scanning by remember { mutableStateOf(false) }
        AlertDialog(
            onDismissRequest = { showLoginRequestDialog = false; loginRequestInitialPayload = "" },
            containerColor = c.card,
            title = { Text("读取设备登录请求", color = c.text) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    TamaSecondaryButton(
                        text = "相机扫描登录二维码",
                        icon = Icons.Rounded.QrCodeScanner,
                        onClick = { scanning = true },
                        modifier = Modifier.fillMaxWidth()
                    )
                    TamaTextField(
                        value = qrPayload,
                        onValueChange = { qrPayload = it },
                        label = "登录请求链接 (tama://login...)",
                        singleLine = false,
                        minLines = 2
                    )
                }
            },
            confirmButton = {
                TamaPrimaryButton(text = "出示一次性恢复码", onClick = {
                    scope.launch {
                        runCatching {
                            val prompt = repo.readLoginRequest(qrPayload.trim())
                            repo.revealRecoveryCode(prompt.linkId)
                        }.onSuccess { code ->
                            showLoginRequestDialog = false
                            loginRequestInitialPayload = ""
                            repo.copySensitive(code.code, sensitive = true)
                            onToast("设备 ${code.sourceDeviceName} 恢复码：${code.code}（已复制）")
                        }.onFailure { onToast(it.message ?: "解析请求失败") }
                    }
                })
            },
            dismissButton = {
                TextButton(onClick = { showLoginRequestDialog = false; loginRequestInitialPayload = "" }) {
                    Text("取消", color = c.muted)
                }
            }
        )
        if (scanning) {
            QrScannerDialog(
                title = "扫描登录请求码",
                hint = "对准待解锁设备上的 Tama 扫码登录二维码",
                onResult = { scanned ->
                    qrPayload = scanned.trim()
                    scanning = false
                    onToast("已识别登录请求二维码")
                },
                onDismiss = { scanning = false }
            )
        }
    }

    // 从通行密钥页跳入的统一数据导入入口引导弹窗
    if (showUnifiedImportEntry) {
        AlertDialog(
            onDismissRequest = { showUnifiedImportEntry = false },
            containerColor = c.card,
            title = { Text("统一数据导入入口", color = c.text, fontWeight = FontWeight.SemiBold) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                    Text(
                        text = if (unifiedImportPreferPasskeys) {
                            "请选择 Tama 备份或 Bitwarden 明文 JSON 文件。C# 核心解析完成后，默认仅勾选「通行密钥」（你也可以按需同时勾选密码条目与文件夹）。"
                        } else {
                            "支持自动识别 Tama JSON 备份、Bitwarden 明文 JSON 导出（含通行密钥）及 KeePass (.kdbx)。"
                        },
                        fontSize = 13.sp,
                        color = c.muted
                    )
                    TamaPrimaryButton(
                        text = "选择 JSON 文件（Tama / Bitwarden）",
                        icon = Icons.Rounded.Upload,
                        onClick = {
                            val preferPk = unifiedImportPreferPasskeys
                            showUnifiedImportEntry = false
                            pickUnifiedJsonForImport(preferPasskeys = preferPk)
                        },
                        modifier = Modifier.fillMaxWidth()
                    )
                    TamaSecondaryButton(
                        text = "选择 KeePass 数据库 (.kdbx)",
                        icon = Icons.Rounded.Upload,
                        onClick = {
                            showUnifiedImportEntry = false
                            scope.launch {
                                runCatching { repo.pickFile("*/*") }
                                    .onSuccess { if (it != null) pendingKdbxFile = it }
                                    .onFailure { onToast(it.message ?: "选择文件失败") }
                            }
                        },
                        modifier = Modifier.fillMaxWidth()
                    )
                }
            },
            confirmButton = {},
            dismissButton = {
                TextButton(onClick = { showUnifiedImportEntry = false }) { Text("关闭", color = c.muted) }
            }
        )
    }

    // 统一 JSON 解析预览与选择性导入弹窗（Tama JSON & Bitwarden 明文 JSON）
    val importPair = pendingUnifiedImport
    if (importPair != null) {
        val (file, preview) = importPair
        val defaultCiphers = preview.totalCiphers > 0 && !(unifiedImportPreferPasskeys && preview.passkeys > 0)
        val defaultPasskeys = preview.passkeys > 0
        var importCiphers by remember(file.fileName, preview.format) { mutableStateOf(defaultCiphers) }
        var importPasskeys by remember(file.fileName, preview.format) { mutableStateOf(defaultPasskeys) }
        var restoreFolders by remember(file.fileName, preview.format) { mutableStateOf(preview.folders.isNotEmpty()) }
        var skipDuplicates by remember(file.fileName, preview.format) { mutableStateOf(true) }
        var importing by remember { mutableStateOf(false) }

        AlertDialog(
            onDismissRequest = { if (!importing) pendingUnifiedImport = null },
            containerColor = c.card,
            title = { Text("选择性数据导入", color = c.text, fontWeight = FontWeight.SemiBold) },
            text = {
                Column(
                    modifier = Modifier.verticalScroll(rememberScrollState()),
                    verticalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    Text("文件：${file.fileName}", fontSize = 13.sp, color = c.text, fontWeight = FontWeight.Medium)
                    if (!preview.error.isNullOrBlank()) {
                        TamaInset(color = c.dangerSoft, padding = PaddingValues(10.dp)) {
                            Text(preview.error, color = c.danger, fontSize = 12.5.sp)
                        }
                    } else {
                        TamaInset(padding = PaddingValues(10.dp)) {
                            Text(
                                text = "已识别格式：${preview.formatLabel}",
                                fontSize = 12.5.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = c.accent
                            )
                            val breakdown = preview.types.entries.joinToString(" · ") { "${it.key} ${it.value}" }
                            if (breakdown.isNotEmpty()) {
                                Spacer(Modifier.height(3.dp))
                                Text(breakdown, fontSize = 12.sp, color = c.muted)
                            }
                            Spacer(Modifier.height(3.dp))
                            Text(
                                text = "共 ${preview.totalCiphers} 条凭据 · ${preview.folders.size} 个文件夹 · ${preview.passkeys} 枚通行密钥",
                                fontSize = 12.sp,
                                color = c.muted
                            )
                        }

                        if (preview.totalCiphers > 0) {
                            Row(
                                modifier = Modifier.fillMaxWidth().clickable { importCiphers = !importCiphers },
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Checkbox(checked = importCiphers, onCheckedChange = { importCiphers = it })
                                Text("导入密码条目（${preview.totalCiphers} 条）", color = c.text, fontSize = 13.sp)
                            }
                        }

                        if (preview.folders.isNotEmpty() && importCiphers) {
                            Row(
                                modifier = Modifier.fillMaxWidth().clickable { restoreFolders = !restoreFolders },
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Checkbox(checked = restoreFolders, onCheckedChange = { restoreFolders = it })
                                Text("还原文件夹结构（${preview.folders.size} 个）", color = c.text, fontSize = 13.sp)
                            }
                        }

                        if (preview.passkeys > 0) {
                            Row(
                                modifier = Modifier.fillMaxWidth().clickable { importPasskeys = !importPasskeys },
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Checkbox(checked = importPasskeys, onCheckedChange = { importPasskeys = it })
                                Text("导入通行密钥（${preview.passkeys} 枚）", color = c.text, fontSize = 13.sp)
                            }
                        }

                        if (importCiphers) {
                            Row(
                                modifier = Modifier.fillMaxWidth().clickable { skipDuplicates = !skipDuplicates },
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Checkbox(checked = skipDuplicates, onCheckedChange = { skipDuplicates = it })
                                Text("跳过重复条目", color = c.text, fontSize = 13.sp)
                            }
                        }
                    }
                }
            },
            confirmButton = {
                if (preview.error.isNullOrBlank()) {
                    TamaPrimaryButton(
                        text = "开始导入",
                        loading = importing,
                        enabled = importCiphers || importPasskeys,
                        onClick = {
                            scope.launch {
                                importing = true
                                runCatching {
                                    repo.executeUnifiedImport(
                                        fileBase64 = file.base64,
                                        importCiphers = importCiphers,
                                        importPasskeys = importPasskeys,
                                        restoreFolders = restoreFolders,
                                        skipDuplicates = skipDuplicates
                                    )
                                }.onSuccess { res ->
                                    importing = false
                                    pendingUnifiedImport = null
                                    onToast("导入完成：条目 ${res.imported}（跳过 ${res.skipped}）· 通行密钥 ${res.passkeysImported}")
                                    onVaultRestored()
                                }.onFailure {
                                    importing = false
                                    onToast(it.message ?: "导入失败")
                                }
                            }
                        }
                    )
                }
            },
            dismissButton = {
                TextButton(onClick = { if (!importing) pendingUnifiedImport = null }) {
                    Text("取消", color = c.muted)
                }
            }
        )
    }

    // KeePass KDBX 导入弹窗
    val kdbxFile = pendingKdbxFile
    if (kdbxFile != null) {
        var kdbxPwd by remember { mutableStateOf("") }
        var groups by remember { mutableStateOf<List<KdbxGroup>>(emptyList()) }
        var selectedGroup by remember { mutableStateOf<String?>(null) }
        AlertDialog(
            onDismissRequest = { pendingKdbxFile = null },
            containerColor = c.card,
            title = { Text("导入 KeePass (.kdbx)", color = c.text) },
            text = {
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Text("文件：${kdbxFile.fileName}", fontSize = 13.sp, color = c.muted)
                    TamaTextField(
                        value = kdbxPwd,
                        onValueChange = { kdbxPwd = it },
                        label = "KDBX 数据库密码",
                        visualTransformation = PasswordVisualTransformation()
                    )
                    TamaSecondaryButton(text = "读取分组列表（可选）", onClick = {
                        scope.launch {
                            runCatching { repo.parseKdbxGroups(kdbxFile.base64, kdbxPwd) }
                                .onSuccess { groups = it; onToast("解析到 ${it.size} 个分组") }
                                .onFailure { onToast(it.message ?: "密码错误或文件无效") }
                        }
                    }, modifier = Modifier.fillMaxWidth())
                    if (groups.isNotEmpty()) {
                        groups.forEach { g ->
                            Row(
                                modifier = Modifier.fillMaxWidth().clickable {
                                    selectedGroup = if (selectedGroup == g.name) null else g.name
                                }.padding(vertical = 4.dp),
                                verticalAlignment = Alignment.CenterVertically
                            ) {
                                Text(
                                    text = "${if (selectedGroup == g.name) "● " else "○ "}${g.name} (${g.entryCount})",
                                    fontSize = 13.sp,
                                    color = if (selectedGroup == g.name) c.accent else c.text
                                )
                            }
                        }
                    }
                }
            },
            confirmButton = {
                TamaPrimaryButton(text = "立即导入", onClick = {
                    scope.launch {
                        runCatching { repo.importKdbx(kdbxFile.base64, kdbxPwd, selectedGroup) }
                            .onSuccess { count ->
                                pendingKdbxFile = null
                                onToast("成功导入 $count 条 KeePass 条目")
                                onVaultRestored()
                            }
                            .onFailure { onToast(it.message ?: "导入失败") }
                    }
                })
            },
            dismissButton = { TextButton(onClick = { pendingKdbxFile = null }) { Text("取消", color = c.muted) } }
        )
    }
}

@Composable
private fun SettingsSwitchRow(
    label: String,
    checked: Boolean,
    onCheckedChange: (Boolean) -> Unit
) {
    val c = LocalTamaColors.current
    Row(
        modifier = Modifier
            .fillMaxWidth()
            .clickable { onCheckedChange(!checked) }
            .padding(vertical = 4.dp),
        horizontalArrangement = Arrangement.SpaceBetween,
        verticalAlignment = Alignment.CenterVertically
    ) {
        Text(label, fontSize = 13.5.sp, color = c.text, modifier = Modifier.weight(1f))
        Spacer(Modifier.width(8.dp))
        Switch(
            checked = checked,
            onCheckedChange = onCheckedChange,
            colors = SwitchDefaults.colors(
                checkedThumbColor = c.card,
                checkedTrackColor = c.accent,
                uncheckedThumbColor = c.muted,
                uncheckedTrackColor = c.field
            )
        )
    }
}
