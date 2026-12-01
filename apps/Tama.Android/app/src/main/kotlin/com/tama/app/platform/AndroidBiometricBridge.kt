package com.tama.app.platform

import android.content.Context
import android.os.Handler
import android.os.Looper
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import android.util.Log
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricPrompt
import androidx.core.content.ContextCompat
import androidx.fragment.app.FragmentActivity
import java.security.Key
import java.security.KeyStore
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.spec.IvParameterSpec

/**
 * 纯 Kotlin 生物识别与 AndroidKeyStore 桥接（由 libtama_jni.so 注册为 C# NativeAOT 的 IBiometricService 回调）。
 *
 * 与原 Xamarin 实现 100% 存储兼容：
 *   · KeyStore 别名：`TamaVaultKey`（AES-256 / CBC / PKCS7）
 *   · SharedPreferences：`tama_biometric` / `encrypted_password`，格式 `Base64(iv).Base64(ct)`，同步 `commit()`。
 */
class AndroidBiometricBridge(private val appContext: Context) {
    companion object {
        private const val TAG = "TamaBiometric"
        private const val KEY_ALIAS = "TamaVaultKey"
        private const val KEY_STORE_NAME = "AndroidKeyStore"
        private const val PREF_NAME = "tama_biometric"
        private const val PREF_ENCRYPTED_PASSWORD = "encrypted_password"
        private val CBC_TRANSFORMATIONS = arrayOf(
            "AES/CBC/PKCS7Padding",
            "AES/CBC/PKCS5Padding"
        )
        private const val AUTHENTICATORS =
            BiometricManager.Authenticators.BIOMETRIC_STRONG or
                BiometricManager.Authenticators.DEVICE_CREDENTIAL

        fun isAvailableStatic(context: Context): Boolean = runCatching {
            BiometricManager.from(context).canAuthenticate(AUTHENTICATORS) == BiometricManager.BIOMETRIC_SUCCESS
        }.getOrDefault(false)

        fun isConfiguredStatic(context: Context): Boolean {
            val prefs = context.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
            return !prefs.getString(PREF_ENCRYPTED_PASSWORD, null).isNullOrEmpty()
        }

        fun showPromptOnActivity(
            activity: FragmentActivity,
            title: String,
            subtitle: String,
            onResult: (Boolean) -> Unit
        ) {
            val mainHandler = Handler(Looper.getMainLooper())
            mainHandler.post {
                if (activity.isFinishing || activity.isDestroyed) {
                    onResult(false)
                    return@post
                }
                if (!isAvailableStatic(activity)) {
                    onResult(false)
                    return@post
                }
                try {
                    val executor = ContextCompat.getMainExecutor(activity)
                    val prompt = BiometricPrompt(
                        activity,
                        executor,
                        object : BiometricPrompt.AuthenticationCallback() {
                            override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
                                onResult(true)
                            }

                            override fun onAuthenticationError(errorCode: Int, errString: CharSequence) {
                                Log.i(TAG, "BiometricPrompt ended: code=$errorCode msg=$errString")
                                onResult(false)
                            }

                            override fun onAuthenticationFailed() {
                                // 非致命：等用户重试或取消
                            }
                        }
                    )
                    val info = BiometricPrompt.PromptInfo.Builder()
                        .setTitle(title.ifEmpty { "Tama" })
                        .setSubtitle(subtitle)
                        .setAllowedAuthenticators(AUTHENTICATORS)
                        .build()
                    prompt.authenticate(info)
                } catch (ex: Exception) {
                    Log.w(TAG, "BiometricPrompt launch failed", ex)
                    onResult(false)
                }
            }
        }
    }

    // ─────────────────── 以下方法签名被 tama_jni.cpp 通过 JNI 直接反射调用 ───────────────────

    fun isAvailable(): Boolean = isAvailableStatic(appContext)

    fun isConfigured(): Boolean = isConfiguredStatic(appContext)

    fun setupKey(): Boolean = runCatching {
        getOrCreateKey()
        true
    }.onFailure { Log.w(TAG, "setupKey failed", it) }.getOrDefault(false)

    fun encryptPassword(password: String): String? {
        if (password.isEmpty()) return null
        return try {
            encryptOnce(password)
        } catch (first: Exception) {
            Log.w(TAG, "Biometric encrypt failed, regenerating keystore key once", first)
            runCatching { deleteKey() }
            runCatching { encryptOnce(password) }
                .onFailure { Log.e(TAG, "Biometric encrypt failed after regenerating key", it) }
                .getOrNull()
        }
    }

    fun decryptPassword(encryptedData: String): String? {
        return try {
            val parts = encryptedData.split('.')
            if (parts.size != 2) return null
            val iv = Base64.decode(parts[0], Base64.DEFAULT)
            val ct = Base64.decode(parts[1], Base64.DEFAULT)
            val key = getOrCreateKey()
            val cipher = newCipher()
            cipher.init(Cipher.DECRYPT_MODE, key, IvParameterSpec(iv))
            String(cipher.doFinal(ct), Charsets.UTF_8)
        } catch (ex: Exception) {
            Log.w(TAG, "Biometric decrypt failed", ex)
            null
        }
    }

    fun saveEncryptedPassword(encrypted: String) {
        if (encrypted.isEmpty()) return
        val prefs = appContext.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
        prefs.edit().putString(PREF_ENCRYPTED_PASSWORD, encrypted).commit()
    }

    fun getEncryptedPassword(): String? {
        val prefs = appContext.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
        return prefs.getString(PREF_ENCRYPTED_PASSWORD, null)
    }

    fun clearEncryptedPassword() {
        val prefs = appContext.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE)
        prefs.edit().remove(PREF_ENCRYPTED_PASSWORD).commit()
    }

    fun authenticate(title: String, subtitle: String): Boolean {
        val activity = waitForResumedActivity(5_000L) ?: run {
            Log.w(TAG, "Biometric prompt skipped: no resumed Activity within 5s")
            return false
        }
        val latch = CountDownLatch(1)
        val ok = AtomicBoolean(false)
        showPromptOnActivity(activity, title, subtitle) { verified ->
            ok.set(verified)
            latch.countDown()
        }
        return runCatching {
            latch.await(120, TimeUnit.SECONDS) && ok.get()
        }.getOrDefault(false)
    }

    // ─────────────────── KeyStore 内部实现 ───────────────────

    private fun waitForResumedActivity(timeoutMs: Long): FragmentActivity? {
        val deadline = System.currentTimeMillis() + timeoutMs
        while (System.currentTimeMillis() < deadline) {
            AndroidPlatformState.getResumedActivity()?.let { return it }
            try {
                Thread.sleep(50)
            } catch (_: InterruptedException) {
                return null
            }
        }
        return null
    }

    private fun encryptOnce(password: String): String {
        val key = getOrCreateKey()
        val cipher = newCipher()
        cipher.init(Cipher.ENCRYPT_MODE, key)
        val iv = cipher.iv
        val ct = cipher.doFinal(password.toByteArray(Charsets.UTF_8))
        return Base64.encodeToString(iv, Base64.NO_WRAP) + "." + Base64.encodeToString(ct, Base64.NO_WRAP)
    }

    private fun getOrCreateKey(): Key {
        val ks = KeyStore.getInstance(KEY_STORE_NAME)
        ks.load(null)
        if (!ks.containsAlias(KEY_ALIAS)) {
            val keyGenerator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, KEY_STORE_NAME)
            val spec = KeyGenParameterSpec.Builder(
                KEY_ALIAS,
                KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT
            )
                .setBlockModes(KeyProperties.BLOCK_MODE_CBC)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_PKCS7)
                .setKeySize(256)
                .build()
            keyGenerator.init(spec)
            keyGenerator.generateKey()
            Log.i(TAG, "Biometric AES key created in AndroidKeyStore")
        }
        return ks.getKey(KEY_ALIAS, null)
            ?: throw IllegalStateException("AndroidKeyStore did not yield $KEY_ALIAS")
    }

    private fun deleteKey() {
        val ks = KeyStore.getInstance(KEY_STORE_NAME)
        ks.load(null)
        if (ks.containsAlias(KEY_ALIAS)) ks.deleteEntry(KEY_ALIAS)
    }

    private fun newCipher(): Cipher {
        var firstErr: Exception? = null
        for (transformation in CBC_TRANSFORMATIONS) {
            try {
                return Cipher.getInstance(transformation)
            } catch (ex: Exception) {
                if (firstErr == null) firstErr = ex
            }
        }
        throw IllegalStateException("AES/CBC cipher unavailable", firstErr)
    }
}
