package com.tama.app

import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.graphics.drawable.Icon
import android.os.Build
import android.os.CancellationSignal
import android.os.OutcomeReceiver
import android.util.Log
import androidx.annotation.RequiresApi
import androidx.credentials.exceptions.ClearCredentialException
import androidx.credentials.exceptions.CreateCredentialException
import androidx.credentials.exceptions.CreateCredentialUnknownException
import androidx.credentials.exceptions.CreateCredentialUnsupportedException
import androidx.credentials.exceptions.GetCredentialException
import androidx.credentials.exceptions.GetCredentialUnknownException
import androidx.credentials.exceptions.NoCredentialException
import androidx.credentials.provider.AuthenticationAction
import androidx.credentials.provider.BeginCreateCredentialRequest
import androidx.credentials.provider.BeginCreateCredentialResponse
import androidx.credentials.provider.BeginCreatePublicKeyCredentialRequest
import androidx.credentials.provider.BeginGetCredentialRequest
import androidx.credentials.provider.BeginGetCredentialResponse
import androidx.credentials.provider.BeginGetPublicKeyCredentialOption
import androidx.credentials.provider.CreateEntry
import androidx.credentials.provider.CredentialProviderService
import androidx.credentials.provider.ProviderClearCredentialStateRequest
import androidx.credentials.provider.PublicKeyCredentialEntry
import com.tama.app.core.TamaCoreClient
import com.tama.app.platform.AndroidPrivilegedApps
import java.util.concurrent.atomic.AtomicInteger

/**
 * Android 14+ 原生通行密钥提供程序服务（纯 Kotlin 绑定，替代原 Xamarin/AndroidX 绑定）。
 * 所有密码学解析与凭据检索由 C# NativeAOT libtama_core.so 完成。
 */
@RequiresApi(Build.VERSION_CODES.UPSIDE_DOWN_CAKE)
class TamaCredentialProviderService : CredentialProviderService() {
    companion object {
        private const val TAG = "TamaCredProvider"
        private val nextRequestCode = AtomicInteger(4000)

        fun buildUnlockedGetResponse(
            context: Context,
            request: BeginGetCredentialRequest
        ): BeginGetCredentialResponse {
            val responseBuilder = BeginGetCredentialResponse.Builder()
            val icon = Icon.createWithResource(context, R.drawable.ic_tama_launcher)
            val fallbackHost = AndroidPrivilegedApps.tryExtractHost(
                AndroidPrivilegedApps.tryGetWebOrigin(request.callingAppInfo)
            )

            for (option in request.beginGetCredentialOptions.filterIsInstance<BeginGetPublicKeyCredentialOption>()) {
                val beginResult = runCatching {
                    TamaCoreClient.beginGetPasskeys(option.requestJson, fallbackHost)
                }.onFailure {
                    Log.w(TAG, "Skipped invalid BeginGetPublicKeyCredentialOption JSON", it)
                }.getOrNull() ?: continue

                for (candidate in beginResult.candidates) {
                    val pendingIntent = createPendingIntent(
                        context,
                        TamaCredentialProviderActivity.ACTION_GET_PASSKEY,
                        candidate.credentialId
                    )
                    val entry = PublicKeyCredentialEntry.Builder(
                        context,
                        candidate.userName,
                        pendingIntent,
                        option
                    )
                        .setDisplayName(candidate.rpName)
                        .setAutoSelectAllowed(false)
                        .setIcon(icon)
                        .build()
                    responseBuilder.addCredentialEntry(entry)
                }
            }
            return responseBuilder.build()
        }

        fun createPendingIntent(context: Context, action: String, credentialId: String?): PendingIntent {
            val intent = Intent(context, TamaCredentialProviderActivity::class.java).apply {
                this.action = action
                if (!credentialId.isNullOrEmpty()) {
                    putExtra(TamaCredentialProviderActivity.EXTRA_CREDENTIAL_ID, credentialId)
                }
            }
            // Android Credential Manager 强制要求 PendingIntent.FLAG_MUTABLE
            return PendingIntent.getActivity(
                context,
                nextRequestCode.incrementAndGet(),
                intent,
                PendingIntent.FLAG_MUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
            )
        }
    }

    override fun onBeginCreateCredentialRequest(
        request: BeginCreateCredentialRequest,
        cancellationSignal: CancellationSignal,
        callback: OutcomeReceiver<BeginCreateCredentialResponse, CreateCredentialException>
    ) {
        try {
            val createReq = request as? BeginCreatePublicKeyCredentialRequest
            if (createReq == null) {
                callback.onError(CreateCredentialUnsupportedException("Tama 仅支持通行密钥（PublicKeyCredential）"))
                return
            }

            TamaCoreClient.ensureInitialized(this)

            val fallbackHost = AndroidPrivilegedApps.tryExtractHost(
                AndroidPrivilegedApps.tryGetWebOrigin(createReq.callingAppInfo)
            )
            val rpLabel = runCatching {
                val parsed = TamaCoreClient.parseCreatePasskey(
                    createReq.requestJson,
                    requireChallenge = false,
                    fallbackRpId = fallbackHost
                )
                parsed.rpName.ifBlank { parsed.rpId }
            }.getOrNull()

            val pendingIntent = createPendingIntent(
                this,
                TamaCredentialProviderActivity.ACTION_CREATE_PASSKEY,
                credentialId = null
            )

            val entryBuilder = CreateEntry.Builder("Tama", pendingIntent)
                .setDescription(
                    if (rpLabel.isNullOrBlank()) "保存通行密钥到 Tama 保险库"
                    else "保存到 Tama · $rpLabel"
                )
                .setIcon(Icon.createWithResource(this, R.drawable.ic_tama_launcher))

            TamaCoreClient.countUnlockedPasskeys()?.let { count ->
                entryBuilder.setPublicKeyCredentialCount(count)
            }

            val response = BeginCreateCredentialResponse.Builder()
                .addCreateEntry(entryBuilder.build())
                .build()
            callback.onResult(response)
        } catch (ex: Exception) {
            Log.w(TAG, "onBeginCreateCredentialRequest failed", ex)
            callback.onError(CreateCredentialUnknownException("无法准备 Tama 通行密钥创建入口"))
        }
    }

    override fun onBeginGetCredentialRequest(
        request: BeginGetCredentialRequest,
        cancellationSignal: CancellationSignal,
        callback: OutcomeReceiver<BeginGetCredentialResponse, GetCredentialException>
    ) {
        try {
            val pkOptions = request.beginGetCredentialOptions
                .filterIsInstance<BeginGetPublicKeyCredentialOption>()
            if (pkOptions.isEmpty()) {
                callback.onError(NoCredentialException("没有可处理的通行密钥请求"))
                return
            }

            TamaCoreClient.ensureInitialized(this)

            if (!TamaCoreClient.isUnlocked()) {
                val unlockIntent = createPendingIntent(
                    this,
                    TamaCredentialProviderActivity.ACTION_UNLOCK_AND_GET,
                    credentialId = null
                )
                val authAction = AuthenticationAction("解锁 Tama 查看通行密钥", unlockIntent)
                val lockedResponse = BeginGetCredentialResponse.Builder()
                    .addAuthenticationAction(authAction)
                    .build()
                callback.onResult(lockedResponse)
                return
            }

            val response = buildUnlockedGetResponse(this, request)
            if (response.credentialEntries.isEmpty()) {
                callback.onError(NoCredentialException("Tama 中没有该站点的通行密钥"))
                return
            }
            callback.onResult(response)
        } catch (ex: Exception) {
            Log.w(TAG, "onBeginGetCredentialRequest failed", ex)
            callback.onError(GetCredentialUnknownException("查询 Tama 通行密钥失败"))
        }
    }

    override fun onClearCredentialStateRequest(
        request: ProviderClearCredentialStateRequest,
        cancellationSignal: CancellationSignal,
        callback: OutcomeReceiver<Void?, ClearCredentialException>
    ) {
        callback.onResult(null)
    }
}
