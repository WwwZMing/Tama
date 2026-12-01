package com.tama.app.ui.screens

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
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
import androidx.compose.foundation.lazy.items
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.Add
import androidx.compose.material.icons.rounded.Cloud
import androidx.compose.material.icons.rounded.CloudSync
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tama.app.core.AccountSummary
import com.tama.app.core.TamaRepository
import com.tama.app.ui.components.TamaCard
import com.tama.app.ui.components.TamaDangerButton
import com.tama.app.ui.components.TamaEmptyState
import com.tama.app.ui.components.TamaInset
import com.tama.app.ui.components.TamaItemBadge
import com.tama.app.ui.components.TamaPageHeader
import com.tama.app.ui.components.TamaPrimaryButton
import com.tama.app.ui.components.TamaSecondaryButton
import com.tama.app.ui.components.TamaStatusPill
import com.tama.app.ui.components.TamaTextField
import com.tama.app.ui.components.TamaTone
import com.tama.app.ui.theme.LocalTamaColors
import kotlinx.coroutines.launch

@Composable
fun AccountsScreen(
    repo: TamaRepository,
    onToast: (String) -> Unit,
    onVaultSynced: () -> Unit
) {
    val c = LocalTamaColors.current
    val scope = rememberCoroutineScope()

    var accounts by remember { mutableStateOf<List<AccountSummary>>(emptyList()) }
    var loading by remember { mutableStateOf(true) }
    var syncingId by remember { mutableStateOf<String?>(null) }
    var showLoginDialog by remember { mutableStateOf(false) }
    var deleteTarget by remember { mutableStateOf<AccountSummary?>(null) }

    fun load() {
        scope.launch {
            loading = true
            runCatching { repo.listAccounts() }
                .onSuccess { accounts = it; loading = false }
                .onFailure { loading = false; onToast(it.message ?: "读取账号失败") }
        }
    }

    LaunchedEffect(Unit) { load() }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(bottom = 110.dp)
    ) {
        item {
            TamaPageHeader(
                title = "云端账号",
                subtitle = "Bitwarden 同步账号（增量拉取 + 离线队列推送）",
                trailing = {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        IconButton(onClick = { load() }) {
                            Icon(Icons.Rounded.Refresh, contentDescription = "刷新", tint = c.muted)
                        }
                        TamaPrimaryButton(
                            text = "关联",
                            icon = Icons.Rounded.Add,
                            onClick = { showLoginDialog = true }
                        )
                    }
                }
            )
        }

        if (loading && accounts.isEmpty()) {
            item {
                Box(modifier = Modifier.fillMaxWidth().padding(48.dp), contentAlignment = Alignment.Center) {
                    CircularProgressIndicator(color = c.accent)
                }
            }
        } else if (accounts.isEmpty()) {
            item {
                TamaEmptyState(
                    icon = Icons.Rounded.Cloud,
                    title = "尚未关联云端账号",
                    subtitle = "关联 Bitwarden 官方账号后可自动双向同步密码库",
                    actionLabel = "登录 Bitwarden",
                    onAction = { showLoginDialog = true }
                )
            }
        } else {
            items(accounts, key = { it.id }) { acc ->
                val isSyncing = syncingId == acc.id
                TamaCard(
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 6.dp),
                    padding = PaddingValues(16.dp)
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        TamaItemBadge(tone = TamaTone.Accent, size = 40.dp) {
                            Icon(Icons.Rounded.Cloud, contentDescription = null, tint = c.accent)
                        }
                        Spacer(Modifier.width(12.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(acc.email, fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = c.text)
                            Spacer(Modifier.height(2.dp))
                            Text(
                                text = acc.serverUrl ?: "Bitwarden 官方云",
                                fontSize = 12.sp,
                                color = c.muted
                            )
                        }
                        TamaStatusPill(
                            text = if (acc.hasToken) "已登录" else "需重新验证",
                            tone = if (acc.hasToken) TamaTone.Ok else TamaTone.Warn
                        )
                    }

                    Spacer(Modifier.height(14.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(10.dp)
                    ) {
                        TamaPrimaryButton(
                            text = if (isSyncing) "同步中..." else "立即同步",
                            icon = Icons.Rounded.CloudSync,
                            loading = isSyncing,
                            onClick = {
                                if (syncingId != null) return@TamaPrimaryButton
                                scope.launch {
                                    syncingId = acc.id
                                    runCatching { repo.syncAccount(acc.id) }
                                        .onSuccess { res ->
                                            syncingId = null
                                            if (res.busy) {
                                                onToast("已有同步任务正在执行")
                                            } else {
                                                onToast("同步完成：新增 ${res.imported} · 更新 ${res.updated} · 删除 ${res.removed}")
                                                onVaultSynced()
                                            }
                                        }
                                        .onFailure { ex ->
                                            syncingId = null
                                            onToast(ex.message ?: "同步失败")
                                        }
                                }
                            },
                            modifier = Modifier.weight(1f)
                        )
                        TamaDangerButton(
                            text = "移除",
                            icon = Icons.Rounded.DeleteOutline,
                            onClick = { deleteTarget = acc }
                        )
                    }
                }
            }
        }
    }

    if (showLoginDialog) {
        BitwardenLoginDialog(
            repo = repo,
            onDismiss = { showLoginDialog = false },
            onLoggedIn = {
                showLoginDialog = false
                onToast("Bitwarden 登录成功")
                load()
                onVaultSynced()
            }
        )
    }

    val target = deleteTarget
    if (target != null) {
        AlertDialog(
            onDismissRequest = { deleteTarget = null },
            containerColor = c.card,
            title = { Text("移除账号？", color = c.text, fontWeight = FontWeight.SemiBold) },
            text = { Text("移除 ${target.email} 不会删除本机已同步的密码条目。", color = c.muted, fontSize = 13.5.sp) },
            confirmButton = {
                TextButton(onClick = {
                    scope.launch {
                        runCatching { repo.deleteAccount(target.id) }
                            .onSuccess {
                                deleteTarget = null
                                onToast("账号已移除")
                                load()
                            }
                            .onFailure { onToast(it.message ?: "移除失败") }
                    }
                }) {
                    Text("确认移除", color = c.danger)
                }
            },
            dismissButton = {
                TextButton(onClick = { deleteTarget = null }) {
                    Text("取消", color = c.muted)
                }
            }
        )
    }
}

@Composable
private fun BitwardenLoginDialog(
    repo: TamaRepository,
    onDismiss: () -> Unit,
    onLoggedIn: () -> Unit
) {
    val c = LocalTamaColors.current
    val scope = rememberCoroutineScope()

    var email by remember { mutableStateOf("") }
    var masterPassword by remember { mutableStateOf("") }
    var twoFactorCode by remember { mutableStateOf("") }
    var selectedProvider by remember { mutableStateOf<Int?>(null) }
    var providers by remember { mutableStateOf<Map<Int, String>>(emptyMap()) }
    var needsNewDevice by remember { mutableStateOf(false) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }

    fun submit() {
        if (busy) return
        if (email.isBlank() || masterPassword.isEmpty()) {
            error = "请填写邮箱和主密码"
            return
        }
        scope.launch {
            busy = true
            error = null
            runCatching {
                repo.loginBitwarden(
                    email = email.trim(),
                    masterPassword = masterPassword,
                    twoFactorCode = twoFactorCode.trim().ifEmpty { null },
                    twoFactorProvider = selectedProvider,
                    newDeviceVerification = needsNewDevice
                )
            }.onSuccess { res ->
                busy = false
                if (res.requiresTwoFactor) {
                    providers = res.twoFactorProviders
                    needsNewDevice = res.requiresNewDeviceVerification
                    if (selectedProvider == null && res.twoFactorProviders.isNotEmpty()) {
                        selectedProvider = res.twoFactorProviders.keys.first()
                    }
                    error = if (res.requiresNewDeviceVerification) {
                        "需要新设备邮箱验证码，请查收邮件并填入下方"
                    } else {
                        "需要两步验证码，请输入后继续登录"
                    }
                } else {
                    onLoggedIn()
                }
            }.onFailure { ex ->
                busy = false
                error = ex.message ?: "登录失败"
            }
        }
    }

    AlertDialog(
        onDismissRequest = { if (!busy) onDismiss() },
        containerColor = c.card,
        title = { Text("登录 Bitwarden", color = c.text, fontWeight = FontWeight.SemiBold) },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                TamaTextField(
                    value = email,
                    onValueChange = { email = it },
                    label = "邮箱地址",
                    placeholder = "name@example.com"
                )
                TamaTextField(
                    value = masterPassword,
                    onValueChange = { masterPassword = it },
                    label = "Bitwarden 主密码",
                    visualTransformation = PasswordVisualTransformation()
                )
                if (providers.isNotEmpty() || needsNewDevice) {
                    TamaTextField(
                        value = twoFactorCode,
                        onValueChange = { twoFactorCode = it },
                        label = if (needsNewDevice) "新设备邮箱验证码" else "两步验证码 (2FA)",
                        placeholder = "输入 6~8 位验证码",
                        monospace = true
                    )
                }
                if (!error.isNullOrBlank()) {
                    TamaInset(color = c.dangerSoft, padding = PaddingValues(10.dp)) {
                        Text(error.orEmpty(), color = c.danger, fontSize = 12.sp)
                    }
                }
            }
        },
        confirmButton = {
            TamaPrimaryButton(text = "登录", loading = busy, onClick = { submit() })
        },
        dismissButton = {
            TamaSecondaryButton(text = "取消", enabled = !busy, onClick = onDismiss)
        }
    )
}
