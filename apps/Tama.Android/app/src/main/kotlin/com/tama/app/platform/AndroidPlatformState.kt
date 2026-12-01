package com.tama.app.platform

import androidx.fragment.app.FragmentActivity
import java.lang.ref.WeakReference
import java.util.concurrent.atomic.AtomicReference

data class AutofillLaunchRequest(
    val query: String,
    val autoCreateIfEmpty: Boolean = true,
    val suggestedUsername: String? = null
)

/**
 * 进程内轻量平台状态：当前前台 FragmentActivity（供 BiometricPrompt 使用）、
 * Autofill 待预填搜索/新建请求与 DeepLink（tama://pair / tama://login）。
 */
object AndroidPlatformState {
    private val currentActivityRef = AtomicReference<WeakReference<FragmentActivity>?>(null)
    private val resumedActivityRef = AtomicReference<WeakReference<FragmentActivity>?>(null)
    private val pendingAutofillRequest = AtomicReference<AutofillLaunchRequest?>(null)
    private val pendingDeepLink = AtomicReference<String?>(null)

    fun setCurrentActivity(activity: FragmentActivity) {
        currentActivityRef.set(WeakReference(activity))
    }

    fun clearCurrentActivity(activity: FragmentActivity) {
        val current = currentActivityRef.get()?.get()
        if (current === activity) currentActivityRef.set(null)
    }

    fun markResumed(activity: FragmentActivity) {
        currentActivityRef.set(WeakReference(activity))
        resumedActivityRef.set(WeakReference(activity))
    }

    fun markPaused(activity: FragmentActivity) {
        val resumed = resumedActivityRef.get()?.get()
        if (resumed === activity) resumedActivityRef.set(null)
    }

    fun getResumedActivity(): FragmentActivity? {
        val act = resumedActivityRef.get()?.get() ?: return null
        return if (!act.isFinishing && !act.isDestroyed) act else null
    }

    fun pushAutofillRequest(request: AutofillLaunchRequest) {
        if (request.query.isNotBlank()) pendingAutofillRequest.set(request)
    }

    fun consumeAutofillRequest(): AutofillLaunchRequest? = pendingAutofillRequest.getAndSet(null)

    fun pushAutofillQuery(query: String?) {
        if (!query.isNullOrBlank()) {
            pendingAutofillRequest.set(AutofillLaunchRequest(query = query, autoCreateIfEmpty = true))
        }
    }

    fun consumeAutofillQuery(): String? = pendingAutofillRequest.getAndSet(null)?.query

    fun pushDeepLink(uri: String?) {
        if (!uri.isNullOrBlank()) pendingDeepLink.set(uri)
    }

    fun consumeDeepLink(): String? = pendingDeepLink.getAndSet(null)
}
