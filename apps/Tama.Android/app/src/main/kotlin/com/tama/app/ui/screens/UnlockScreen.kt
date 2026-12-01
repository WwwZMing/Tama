package com.tama.app.ui.screens

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.clickable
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
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.automirrored.rounded.ArrowBack
import androidx.compose.material.icons.rounded.Fingerprint
import androidx.compose.material.icons.rounded.Key
import androidx.compose.material.icons.rounded.LockOpen
import androidx.compose.material.icons.rounded.Shield
import androidx.compose.material.icons.rounded.Visibility
import androidx.compose.material.icons.rounded.VisibilityOff
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButton
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import com.tama.app.core.AuthStatus
import com.tama.app.core.TamaRepository
import com.tama.app.core.VaultAccessStatus
import com.tama.app.ui.components.TamaAmbientBackground
import com.tama.app.ui.components.TamaBrandBadge
import com.tama.app.ui.components.TamaCard
import com.tama.app.ui.components.TamaInset
import com.tama.app.ui.components.TamaPrimaryButton
import com.tama.app.ui.components.TamaSecondaryButton
import com.tama.app.ui.components.TamaSegmentedTabs
import com.tama.app.ui.components.TamaTextField
import com.tama.app.ui.theme.LocalTamaColors
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

@Composable
fun UnlockScreen(
    repo: TamaRepository,
    authStatus: AuthStatus,
    onUnlocked: () -> Unit,
    onToast: (String) -> Unit
) {
    val c = LocalTamaColors.current
    val scope = rememberCoroutineScope()
    val prefs by repo.prefs.collectAsState()
    val platformInfo by repo.platformInfo.collectAsState()

    var password by remember { mutableStateOf("") }
    var confirmPassword by remember { mutableStateOf("") }
    var obscure by remember { mutableStateOf(true) }
    var busy by remember { mutableStateOf(false) }
    var error by remember { mutableStateOf<String?>(null) }

    var accessStatus by remember { mutableStateOf<VaultAccessStatus?>(null) }
    var recoveryMode by remember { mutableStateOf(false) }
    var recoveryTab by remember { mutableIntStateOf(0) } // 0=短语, 1=2-of-3份额, 2=可信设备码
    var passphrase by remember { mutableStateOf("") }
    var share1 by remember { mutableStateOf("") }
    var share2 by remember { mutableStateOf("") }
    var trustedCode by remember { mutableStateOf("") }
    var newMasterPassword by remember { mutableStateOf("") }

    val canUseBiometric = authStatus.isSetup &&
        authStatus.bioUnlockAllowed &&
        platformInfo.biometricAvailable &&
        platformInfo.biometricConfigured

    fun triggerBiometricUnlock() {
        if (busy) return
        scope.launch {
            busy = true
            error = null
            runCatching {
                repo.unlockBiometric(alreadyVerified = false)
            }.onSuccess { ok ->
                busy = false
                if (ok) {
                    onToast("已通过系统验证解锁")
                    onUnlocked()
                } else {
                    error = "生物识别验证未通过或已取消"
                }
            }.onFailure { ex ->
                busy = false
                error = ex.message ?: "生物识别解锁失败"
            }
        }
    }

    LaunchedEffect(authStatus.isSetup) {
        if (authStatus.isSetup) {
            runCatching { repo.getVaultAccessStatus() }.onSuccess { accessStatus = it }
            if (canUseBiometric && prefs.autoBioPrompt) {
                delay(280)
                triggerBiometricUnlock()
            }
        }
    }

    fun submitPrimary() {
        if (busy) return
        val pwd = password
        if (pwd.isEmpty()) {
            error = "请输入主密码"
            return
        }
        if (!authStatus.isSetup) {
            if (pwd.length < 8) {
                error = "主密码至少需要 8 位字符"
                return
            }
            if (pwd != confirmPassword) {
                error = "两次输入的主密码不一致"
                return
            }
        }
        scope.launch {
            busy = true
            error = null
            runCatching {
                if (authStatus.isSetup) repo.unlock(pwd) else repo.setup(pwd)
            }.onSuccess {
                busy = false
                password = ""
                confirmPassword = ""
                onToast(if (authStatus.isSetup) "保险库已解锁" else "主密码创建成功")
                onUnlocked()
            }.onFailure { ex ->
                busy = false
                error = ex.message ?: "操作失败"
            }
        }
    }

    fun submitRecovery() {
        if (busy) return
        scope.launch {
            busy = true
            error = null
            runCatching {
                when (recoveryTab) {
                    0 -> {
                        if (passphrase.isBlank() || newMasterPassword.length < 8) {
                            throw IllegalArgumentException("请填写恢复短语及至少 8 位新主密码")
                        }
                        repo.recoverWithPassphrase(passphrase.trim(), newMasterPassword)
                    }
                    1 -> {
                        if (share1.isBlank() || share2.isBlank() || newMasterPassword.length < 8) {
                            throw IllegalArgumentException("请填写两份恢复份额及至少 8 位新主密码")
                        }
                        repo.recoverWithShares(share1.trim(), share2.trim(), newMasterPassword)
                    }
                    else -> {
                        if (trustedCode.isBlank()) {
                            throw IllegalArgumentException("请输入可信设备生成的登录恢复码")
                        }
                        repo.unlockWithTrustedCode(trustedCode.trim())
                    }
                }
            }.onSuccess {
                busy = false
                onToast("恢复并解锁成功")
                onUnlocked()
            }.onFailure { ex ->
                busy = false
                error = ex.message ?: "恢复失败"
            }
        }
    }

    TamaAmbientBackground {
        Box(
            modifier = Modifier
                .fillMaxSize()
                .statusBarsPadding()
                .imePadding()
                .verticalScroll(rememberScrollState())
                .padding(horizontal = 20.dp, vertical = 28.dp),
            contentAlignment = Alignment.Center
        ) {
            Column(
                modifier = Modifier.widthIn(max = 420.dp).fillMaxWidth(),
                horizontalAlignment = Alignment.CenterHorizontally
            ) {
                TamaBrandBadge(size = 60.dp, radius = 17.dp, padding = 12.dp)
                Spacer(Modifier.height(16.dp))
                Text(
                    text = if (!authStatus.isSetup) "欢迎使用 Tama" else if (recoveryMode) "账户恢复" else "解锁保险库",
                    fontSize = 24.sp,
                    fontWeight = FontWeight.Bold,
                    color = c.text
                )
                Spacer(Modifier.height(6.dp))
                Text(
                    text = if (!authStatus.isSetup) {
                        "创建主密码以加密本机保险库（SQLite3MC + Argon2）"
                    } else if (recoveryMode) {
                        "通过恢复短语、2-of-3 份额或可信设备一次性恢复码重获访问权"
                    } else {
                        "本地加密保险库 · C# NativeAOT 原生驱动"
                    },
                    fontSize = 13.sp,
                    color = c.muted
                )
                Spacer(Modifier.height(24.dp))

                TamaCard(
                    modifier = Modifier.fillMaxWidth(),
                    padding = PaddingValues(18.dp)
                ) {
                    if (!recoveryMode) {
                        TamaTextField(
                            value = password,
                            onValueChange = { password = it; error = null },
                            label = if (authStatus.isSetup) "主密码" else "设置主密码（至少 8 位）",
                            placeholder = "输入主密码",
                            visualTransformation = if (obscure) PasswordVisualTransformation() else VisualTransformation.None,
                            keyboardOptions = KeyboardOptions(
                                keyboardType = KeyboardType.Password,
                                imeAction = if (authStatus.isSetup) ImeAction.Done else ImeAction.Next
                            ),
                            keyboardActions = KeyboardActions(onDone = { submitPrimary() }),
                            trailingIcon = {
                                IconButton(onClick = { obscure = !obscure }) {
                                    Icon(
                                        if (obscure) Icons.Rounded.Visibility else Icons.Rounded.VisibilityOff,
                                        contentDescription = null,
                                        tint = c.muted
                                    )
                                }
                            }
                        )

                        if (!authStatus.isSetup) {
                            Spacer(Modifier.height(12.dp))
                            TamaTextField(
                                value = confirmPassword,
                                onValueChange = { confirmPassword = it; error = null },
                                label = "确认主密码",
                                placeholder = "再次输入主密码",
                                visualTransformation = if (obscure) PasswordVisualTransformation() else VisualTransformation.None,
                                keyboardOptions = KeyboardOptions(
                                    keyboardType = KeyboardType.Password,
                                    imeAction = ImeAction.Done
                                ),
                                keyboardActions = KeyboardActions(onDone = { submitPrimary() })
                            )
                        }

                        AnimatedVisibility(visible = !error.isNullOrBlank()) {
                            Column {
                                Spacer(Modifier.height(10.dp))
                                TamaInset(color = c.dangerSoft, padding = PaddingValues(10.dp)) {
                                    Text(error.orEmpty(), color = c.danger, fontSize = 12.5.sp)
                                }
                            }
                        }

                        Spacer(Modifier.height(16.dp))
                        TamaPrimaryButton(
                            text = if (authStatus.isSetup) "解锁保险库" else "创建保险库",
                            icon = if (authStatus.isSetup) Icons.Rounded.LockOpen else Icons.Rounded.Shield,
                            loading = busy,
                            onClick = { submitPrimary() },
                            modifier = Modifier.fillMaxWidth()
                        )

                        if (canUseBiometric) {
                            Spacer(Modifier.height(10.dp))
                            TamaSecondaryButton(
                                text = "指纹 / 面容 / 系统凭据解锁",
                                icon = Icons.Rounded.Fingerprint,
                                enabled = !busy,
                                onClick = { triggerBiometricUnlock() },
                                modifier = Modifier.fillMaxWidth()
                            )
                        }

                        if (authStatus.isSetup) {
                            val hasAnyRecovery = accessStatus?.let {
                                it.hasRecoveryPassphrase || it.hasRecovery || it.offlineTrustedDeviceCount > 0 || it.trustedDeviceCount > 0
                            } ?: true
                            if (hasAnyRecovery) {
                                Spacer(Modifier.height(14.dp))
                                Row(
                                    modifier = Modifier
                                        .fillMaxWidth()
                                        .clickable { recoveryMode = true; error = null }
                                        .padding(vertical = 4.dp),
                                    horizontalArrangement = Arrangement.Center,
                                    verticalAlignment = Alignment.CenterVertically
                                ) {
                                    Icon(Icons.Rounded.Key, contentDescription = null, tint = c.accent, modifier = Modifier.size(15.dp))
                                    Spacer(Modifier.width(6.dp))
                                    Text("忘记主密码？使用恢复方式解锁", color = c.accent, fontSize = 13.sp, fontWeight = FontWeight.Medium)
                                }
                            }
                        }
                    } else {
                        Row(
                            verticalAlignment = Alignment.CenterVertically,
                            modifier = Modifier
                                .clickable { recoveryMode = false; error = null }
                                .padding(bottom = 12.dp)
                        ) {
                            Icon(Icons.AutoMirrored.Rounded.ArrowBack, contentDescription = null, tint = c.muted, modifier = Modifier.size(18.dp))
                            Spacer(Modifier.width(6.dp))
                            Text("返回主密码解锁", color = c.muted, fontSize = 13.sp)
                        }

                        TamaSegmentedTabs(
                            labels = listOf("恢复短语", "2-of-3 份额", "可信设备码"),
                            selectedIndex = recoveryTab,
                            onChanged = { recoveryTab = it; error = null }
                        )
                        Spacer(Modifier.height(14.dp))

                        when (recoveryTab) {
                            0 -> {
                                TamaTextField(
                                    value = passphrase,
                                    onValueChange = { passphrase = it },
                                    label = "恢复短语",
                                    placeholder = "输入先前设置的恢复短语",
                                    singleLine = false,
                                    minLines = 2
                                )
                                Spacer(Modifier.height(10.dp))
                                TamaTextField(
                                    value = newMasterPassword,
                                    onValueChange = { newMasterPassword = it },
                                    label = "设置新主密码（至少 8 位）",
                                    visualTransformation = PasswordVisualTransformation()
                                )
                            }
                            1 -> {
                                TamaTextField(
                                    value = share1,
                                    onValueChange = { share1 = it },
                                    label = "份额 1",
                                    placeholder = "粘贴第一份恢复份额",
                                    monospace = true
                                )
                                Spacer(Modifier.height(10.dp))
                                TamaTextField(
                                    value = share2,
                                    onValueChange = { share2 = it },
                                    label = "份额 2",
                                    placeholder = "粘贴第二份恢复份额",
                                    monospace = true
                                )
                                Spacer(Modifier.height(10.dp))
                                TamaTextField(
                                    value = newMasterPassword,
                                    onValueChange = { newMasterPassword = it },
                                    label = "设置新主密码（至少 8 位）",
                                    visualTransformation = PasswordVisualTransformation()
                                )
                            }
                            else -> {
                                TamaTextField(
                                    value = trustedCode,
                                    onValueChange = { trustedCode = it },
                                    label = "可信设备一次性恢复码",
                                    placeholder = "输入可信设备出示的恢复码",
                                    monospace = true
                                )
                            }
                        }

                        AnimatedVisibility(visible = !error.isNullOrBlank()) {
                            Column {
                                Spacer(Modifier.height(10.dp))
                                TamaInset(color = c.dangerSoft, padding = PaddingValues(10.dp)) {
                                    Text(error.orEmpty(), color = c.danger, fontSize = 12.5.sp)
                                }
                            }
                        }

                        Spacer(Modifier.height(16.dp))
                        TamaPrimaryButton(
                            text = if (recoveryTab == 2) "验证并解锁" else "恢复并重设主密码",
                            loading = busy,
                            onClick = { submitRecovery() },
                            modifier = Modifier.fillMaxWidth()
                        )
                    }
                }
            }
        }
    }
}
