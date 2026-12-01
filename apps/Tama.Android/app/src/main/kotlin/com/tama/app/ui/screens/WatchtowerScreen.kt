package com.tama.app.ui.screens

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
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.rounded.GppBad
import androidx.compose.material.icons.rounded.GppGood
import androidx.compose.material.icons.rounded.Refresh
import androidx.compose.material.icons.rounded.WarningAmber
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.FilterChip
import androidx.compose.material3.FilterChipDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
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
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tama.app.core.SecurityIssue
import com.tama.app.core.TamaRepository
import com.tama.app.core.WatchtowerReport
import com.tama.app.ui.components.TamaCard
import com.tama.app.ui.components.TamaEmptyState
import com.tama.app.ui.components.TamaInset
import com.tama.app.ui.components.TamaItemBadge
import com.tama.app.ui.components.TamaPageHeader
import com.tama.app.ui.components.TamaStatusPill
import com.tama.app.ui.components.TamaTone
import com.tama.app.ui.components.TotpRing
import com.tama.app.ui.theme.LocalTamaColors
import kotlinx.coroutines.launch
import kotlin.math.roundToInt

@Composable
fun WatchtowerScreen(
    repo: TamaRepository,
    onOpenCipher: (String) -> Unit = {},
    onToast: (String) -> Unit = {}
) {
    val c = LocalTamaColors.current
    val scope = rememberCoroutineScope()

    var report by remember { mutableStateOf<WatchtowerReport?>(null) }
    var loading by remember { mutableStateOf(true) }
    var selectedType by remember { mutableStateOf<String?>(null) }

    fun load(force: Boolean) {
        scope.launch {
            loading = true
            runCatching { repo.getWatchtowerReport(forceRefresh = force) }
                .onSuccess {
                    report = it
                    loading = false
                    if (force) onToast("安全体检已刷新")
                }
                .onFailure { ex ->
                    loading = false
                    onToast(ex.message ?: "安全体检加载失败")
                }
        }
    }

    LaunchedEffect(Unit) { load(false) }

    val r = report
    val filteredIssues = remember(r, selectedType) {
        val all = r?.issues ?: emptyList()
        if (selectedType == null) all else all.filter { it.type == selectedType }
    }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(bottom = 110.dp)
    ) {
        item {
            TamaPageHeader(
                title = "安全卫士",
                subtitle = "弱密码、复用、撞库（k-anonymity）与 2FA 审计",
                trailing = {
                    IconButton(onClick = { if (!loading) load(true) }) {
                        if (loading) {
                            CircularProgressIndicator(modifier = Modifier.size(18.dp), strokeWidth = 2.dp, color = c.accent)
                        } else {
                            Icon(Icons.Rounded.Refresh, contentDescription = "重新检测", tint = c.text)
                        }
                    }
                }
            )
        }

        if (r != null) {
            item {
                val scoreInt = r.score.roundToInt().coerceIn(0, 100)
                val scoreColor = when {
                    scoreInt >= 85 -> c.ok
                    scoreInt >= 60 -> c.warn
                    else -> c.danger
                }
                TamaCard(modifier = Modifier.padding(horizontal = 16.dp)) {
                    Row(verticalAlignment = Alignment.CenterVertically) {
                        TotpRing(
                            progress = scoreInt / 100f,
                            ringColor = scoreColor,
                            trackColor = c.field,
                            size = 84.dp,
                            strokeWidth = 7.dp
                        ) {
                            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                                Text("$scoreInt", fontSize = 24.sp, fontWeight = FontWeight.Bold, color = c.text)
                                Text("安全分", fontSize = 11.sp, color = c.muted)
                            }
                        }
                        Spacer(Modifier.width(18.dp))
                        Column(modifier = Modifier.weight(1f)) {
                            Text(
                                text = when {
                                    scoreInt >= 85 -> "保险库状态良好"
                                    scoreInt >= 60 -> "存在部分可优化风险"
                                    else -> "建议尽快修复高危密码"
                                },
                                fontSize = 16.sp,
                                fontWeight = FontWeight.SemiBold,
                                color = c.text
                            )
                            Spacer(Modifier.height(6.dp))
                            Text(
                                text = "已扫描 ${r.stats.totalItems} 条凭据，发现 ${r.issues.size} 项提醒",
                                fontSize = 12.5.sp,
                                color = c.muted
                            )
                        }
                    }

                    Spacer(Modifier.height(14.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        StatTile("撞库泄露", r.stats.breachedPasswords, TamaTone.Danger, Modifier.weight(1f)) {
                            selectedType = if (selectedType == "breached") null else "breached"
                        }
                        StatTile("弱密码", r.stats.weakPasswords, TamaTone.Warn, Modifier.weight(1f)) {
                            selectedType = if (selectedType == "weak") null else "weak"
                        }
                        StatTile("重复使用", r.stats.reusedPasswords, TamaTone.Warn, Modifier.weight(1f)) {
                            selectedType = if (selectedType == "reused") null else "reused"
                        }
                    }
                    Spacer(Modifier.height(8.dp))
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp)
                    ) {
                        StatTile("未开 2FA", r.stats.no2Fa, TamaTone.Accent, Modifier.weight(1f)) {
                            selectedType = if (selectedType == "no2fa") null else "no2fa"
                        }
                        StatTile("不安全链接", r.stats.unsecure, TamaTone.Neutral, Modifier.weight(1f)) {
                            selectedType = if (selectedType == "unsecure") null else "unsecure"
                        }
                    }
                }
            }

            item {
                val filterChips = listOf(
                    null to "全部 (${r.issues.size})",
                    "breached" to "撞库 (${r.stats.breachedPasswords})",
                    "weak" to "弱密码 (${r.stats.weakPasswords})",
                    "reused" to "复用 (${r.stats.reusedPasswords})",
                    "no2fa" to "无 2FA (${r.stats.no2Fa})",
                    "unsecure" to "HTTP (${r.stats.unsecure})"
                )
                Row(
                    modifier = Modifier
                        .fillMaxWidth()
                        .horizontalScroll(rememberScrollState())
                        .padding(horizontal = 16.dp, vertical = 12.dp),
                    horizontalArrangement = Arrangement.spacedBy(8.dp)
                ) {
                    filterChips.forEach { (key, label) ->
                        val active = selectedType == key
                        FilterChip(
                            selected = active,
                            onClick = { selectedType = key },
                            label = { Text(label, fontSize = 12.sp) },
                            colors = FilterChipDefaults.filterChipColors(
                                selectedContainerColor = c.accentSoft,
                                selectedLabelColor = c.accent,
                                containerColor = c.card,
                                labelColor = c.muted
                            )
                        )
                    }
                }
            }

            if (filteredIssues.isEmpty()) {
                item {
                    TamaEmptyState(
                        icon = Icons.Rounded.GppGood,
                        title = "未发现风险项",
                        subtitle = if (selectedType == null) "你的密码安全状况非常健康" else "当前分类下没有安全问题"
                    )
                }
            } else {
                items(filteredIssues) { issue ->
                    IssueCard(issue, onClick = {
                        if (issue.cipherId.isNotBlank()) onOpenCipher(issue.cipherId)
                    })
                }
            }
        } else if (loading) {
            item {
                Box(modifier = Modifier.fillMaxWidth().padding(48.dp), contentAlignment = Alignment.Center) {
                    CircularProgressIndicator(color = c.accent)
                }
            }
        }
    }
}

@Composable
private fun StatTile(
    label: String,
    count: Int,
    tone: TamaTone,
    modifier: Modifier = Modifier,
    onClick: () -> Unit
) {
    val c = LocalTamaColors.current
    val fg = when (tone) {
        TamaTone.Danger -> if (count > 0) c.danger else c.muted
        TamaTone.Warn -> if (count > 0) c.warn else c.muted
        TamaTone.Accent -> if (count > 0) c.accent else c.muted
        TamaTone.Ok -> c.ok
        TamaTone.Neutral -> c.muted
    }
    TamaInset(
        modifier = modifier.clickable(onClick = onClick),
        padding = PaddingValues(horizontal = 12.dp, vertical = 10.dp)
    ) {
        Text("$count", fontSize = 18.sp, fontWeight = FontWeight.Bold, color = fg)
        Spacer(Modifier.height(2.dp))
        Text(label, fontSize = 11.5.sp, color = c.muted)
    }
}

@Composable
private fun IssueCard(issue: SecurityIssue, onClick: () -> Unit) {
    val c = LocalTamaColors.current
    val tone = when (issue.severity.lowercase()) {
        "critical", "high" -> TamaTone.Danger
        "medium" -> TamaTone.Warn
        else -> TamaTone.Accent
    }
    val iconColor = when (tone) {
        TamaTone.Danger -> c.danger
        TamaTone.Warn -> c.warn
        else -> c.accent
    }
    TamaCard(
        modifier = Modifier.padding(horizontal = 16.dp, vertical = 4.dp),
        padding = PaddingValues(14.dp),
        onClick = onClick
    ) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            TamaItemBadge(tone = tone, size = 36.dp) {
                Icon(
                    if (tone == TamaTone.Danger) Icons.Rounded.GppBad else Icons.Rounded.WarningAmber,
                    contentDescription = null,
                    tint = iconColor,
                    modifier = Modifier.size(20.dp)
                )
            }
            Spacer(Modifier.width(12.dp))
            Column(modifier = Modifier.weight(1f)) {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(
                        text = issue.cipherName,
                        fontSize = 14.5.sp,
                        fontWeight = FontWeight.SemiBold,
                        color = c.text,
                        modifier = Modifier.weight(1f)
                    )
                    Spacer(Modifier.width(8.dp))
                    TamaStatusPill(issue.typeLabel, tone)
                }
                if (issue.description.isNotBlank()) {
                    Spacer(Modifier.height(4.dp))
                    Text(issue.description, fontSize = 12.5.sp, color = c.muted)
                }
            }
        }
    }
}
