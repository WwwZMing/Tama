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
import androidx.compose.material.icons.rounded.DeleteOutline
import androidx.compose.material.icons.rounded.DownloadDone
import androidx.compose.material.icons.rounded.FileUpload
import androidx.compose.material.icons.rounded.Key
import androidx.compose.material.icons.automirrored.rounded.OpenInNew
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.VpnKey
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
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
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tama.app.core.PasskeyItem
import com.tama.app.core.TamaRepository
import com.tama.app.ui.components.TamaCard
import com.tama.app.ui.components.TamaEmptyState
import com.tama.app.ui.components.TamaInset
import com.tama.app.ui.components.TamaItemBadge
import com.tama.app.ui.components.TamaPageHeader
import com.tama.app.ui.components.TamaPrimaryButton
import com.tama.app.ui.components.TamaSecondaryButton
import com.tama.app.ui.components.TamaStatusPill
import com.tama.app.ui.components.TamaTone
import com.tama.app.ui.theme.LocalTamaColors
import kotlinx.coroutines.launch

@Composable
fun PasskeysScreen(
    repo: TamaRepository,
    onNavigateToUnifiedImport: () -> Unit = {},
    onToast: (String) -> Unit
) {
    val c = LocalTamaColors.current
    val scope = rememberCoroutineScope()
    val platformInfo by repo.platformInfo.collectAsState()

    var passkeys by remember { mutableStateOf<List<PasskeyItem>>(emptyList()) }
    var loading by remember { mutableStateOf(true) }
    var busyAction by remember { mutableStateOf(false) }
    var deleteTarget by remember { mutableStateOf<PasskeyItem?>(null) }

    fun load() {
        scope.launch {
            loading = true
            runCatching { repo.listPasskeys() }
                .onSuccess { passkeys = it; loading = false }
                .onFailure { loading = false; onToast(it.message ?: "加载通行密钥失败") }
        }
    }

    LaunchedEffect(Unit) { load() }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(bottom = 110.dp)
    ) {
        item {
            TamaPageHeader(
                title = "通行密钥",
                subtitle = "Android 14+ 原生 Credential Manager 提供程序",
                trailing = {
                    IconButton(onClick = { load() }) {
                        Icon(Icons.Rounded.Refresh, contentDescription = "刷新", tint = c.muted)
                    }
                }
            )
        }

        item {
            TamaCard(
                modifier = Modifier.padding(horizontal = 16.dp),
                padding = PaddingValues(16.dp)
            ) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    TamaItemBadge(tone = TamaTone.Accent, size = 38.dp) {
                        Icon(Icons.Rounded.VpnKey, contentDescription = null, tint = c.accent)
                    }
                    Spacer(Modifier.width(12.dp))
                    Column(modifier = Modifier.weight(1f)) {
                        Text("系统通行密钥提供程序", fontSize = 15.sp, fontWeight = FontWeight.SemiBold, color = c.text)
                        Spacer(Modifier.height(2.dp))
                        Text(
                            text = platformInfo.nativePasskeyStatus.ifBlank { "Android API ${platformInfo.sdkInt}" },
                            fontSize = 12.sp,
                            color = c.muted
                        )
                    }
                }
                Spacer(Modifier.height(12.dp))
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    TamaPrimaryButton(
                        text = "系统设置",
                        icon = Icons.AutoMirrored.Rounded.OpenInNew,
                        onClick = { repo.openSystemPasskeySettings() },
                        modifier = Modifier.weight(1f)
                    )
                    TamaSecondaryButton(
                        text = "采纳同步密钥",
                        icon = Icons.Rounded.DownloadDone,
                        enabled = !busyAction,
                        onClick = {
                            scope.launch {
                                busyAction = true
                                runCatching { repo.adoptSyncedPasskeys() }
                                    .onSuccess { res ->
                                        busyAction = false
                                        onToast("已采纳 ${res.imported} 个，跳过 ${res.skipped} 个")
                                        load()
                                    }
                                    .onFailure {
                                        busyAction = false
                                        onToast(it.message ?: "采纳失败")
                                    }
                            }
                        },
                        modifier = Modifier.weight(1f)
                    )
                }
                Spacer(Modifier.height(10.dp))
                TamaInset(padding = PaddingValues(12.dp)) {
                    Text(
                        text = "从 JSON 备份导入通行密钥已统一收口至「设置 → 数据导入」，支持 C# 自动识别 Tama / Bitwarden JSON 并仅勾选导入通行密钥。",
                        fontSize = 12.sp,
                        color = c.muted,
                        lineHeight = 17.sp
                    )
                    Spacer(Modifier.height(8.dp))
                    TamaSecondaryButton(
                        text = "前往统一数据导入入口",
                        icon = Icons.Rounded.FileUpload,
                        onClick = onNavigateToUnifiedImport,
                        modifier = Modifier.fillMaxWidth()
                    )
                }
            }
        }

        item { Spacer(Modifier.height(12.dp)) }

        if (loading && passkeys.isEmpty()) {
            item {
                Box(modifier = Modifier.fillMaxWidth().padding(48.dp), contentAlignment = Alignment.Center) {
                    CircularProgressIndicator(color = c.accent)
                }
            }
        } else if (passkeys.isEmpty()) {
            item {
                TamaEmptyState(
                    icon = Icons.Rounded.Key,
                    title = "暂无通行密钥",
                    subtitle = "在系统设置中将 Tama 设为通行密钥提供程序后，网站注册的 Passkey 将显示于此"
                )
            }
        } else {
            items(passkeys, key = { it.credentialId }) { pk ->
                TamaCard(
                    modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
                    padding = PaddingValues(14.dp)
                ) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        TamaItemBadge(
                            tone = if (pk.isLocal) TamaTone.Accent else TamaTone.Ok,
                            size = 38.dp
                        ) {
                            Icon(
                                Icons.Rounded.Key,
                                contentDescription = null,
                                tint = if (pk.isLocal) c.accent else c.ok,
                                modifier = Modifier.size(20.dp)
                            )
                        }
                        Spacer(Modifier.width(12.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Row(verticalAlignment = Alignment.CenterVertically) {
                                Text(
                                    text = pk.rpName?.takeIf { it.isNotBlank() } ?: pk.rpId,
                                    fontSize = 14.5.sp,
                                    fontWeight = FontWeight.SemiBold,
                                    color = c.text,
                                    modifier = Modifier.weight(1f)
                                )
                                Spacer(Modifier.width(6.dp))
                                TamaStatusPill(
                                    text = if (pk.isLocal) "本机" else "已同步",
                                    tone = if (pk.isLocal) TamaTone.Accent else TamaTone.Ok
                                )
                            }
                            Spacer(Modifier.height(2.dp))
                            Text(
                                text = listOfNotNull(pk.userName, pk.rpId).joinToString(" · "),
                                fontSize = 12.sp,
                                color = c.muted
                            )
                        }
                        IconButton(onClick = { deleteTarget = pk }) {
                            Icon(Icons.Rounded.DeleteOutline, contentDescription = "删除", tint = c.danger)
                        }
                    }
                }
            }
        }
    }

    val target = deleteTarget
    if (target != null) {
        AlertDialog(
            onDismissRequest = { deleteTarget = null },
            containerColor = c.card,
            title = { Text("删除通行密钥？", color = c.text, fontWeight = FontWeight.SemiBold) },
            text = {
                Text(
                    "确定永久删除 ${target.rpName ?: target.rpId} (${target.userName ?: ""}) 的通行密钥吗？此操作不可撤销。",
                    color = c.muted,
                    fontSize = 13.5.sp
                )
            },
            confirmButton = {
                TextButton(onClick = {
                    scope.launch {
                        runCatching { repo.deletePasskey(target.credentialId) }
                            .onSuccess {
                                deleteTarget = null
                                onToast("通行密钥已删除")
                                load()
                            }
                            .onFailure { onToast(it.message ?: "删除失败") }
                    }
                }) { Text("永久删除", color = c.danger) }
            },
            dismissButton = {
                TextButton(onClick = { deleteTarget = null }) { Text("取消", color = c.muted) }
            }
        )
    }
}
