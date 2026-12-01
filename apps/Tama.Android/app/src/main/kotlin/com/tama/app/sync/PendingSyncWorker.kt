package com.tama.app.sync

import android.content.Context
import android.util.Log
import androidx.work.BackoffPolicy
import androidx.work.Constraints
import androidx.work.CoroutineWorker
import androidx.work.ExistingWorkPolicy
import androidx.work.NetworkType
import androidx.work.OneTimeWorkRequestBuilder
import androidx.work.WorkManager
import androidx.work.WorkerParameters
import com.tama.app.core.TamaCoreClient
import java.util.concurrent.TimeUnit

/**
 * Android 原生离线写入队列消费者（按需触发，零常驻后台轮询耗电）：
 *   · 由网络连通约束（NetworkType.CONNECTED）驱动，离线修改条目/文件夹后待恢复网络即自动推上 Bitwarden；
 *   · 若唤醒时保险库处于锁定状态，直接安全退出（零空转），待下次解锁进前台时由 HomeShell 立即补推。
 */
class PendingSyncWorker(
    appContext: Context,
    params: WorkerParameters
) : CoroutineWorker(appContext, params) {
    override suspend fun doWork(): Result {
        return runCatching {
            TamaCoreClient.ensureInitialized(applicationContext)
            if (!TamaCoreClient.isUnlocked()) {
                return Result.success()
            }
            val res = TamaCoreClient.flushPendingSync()
            if (res.busy) {
                Result.retry()
            } else {
                if (res.total > 0) {
                    Log.i("TamaPendingSync", "Flushed ${res.ciphers} ciphers and ${res.folders} folders")
                }
                Result.success()
            }
        }.getOrElse { ex ->
            Log.w("TamaPendingSync", "Pending sync worker failed, will retry", ex)
            if (runAttemptCount < 4) Result.retry() else Result.failure()
        }
    }
}

object PendingSyncScheduler {
    private const val UNIQUE_WORK_NAME = "tama_pending_sync_flush"

    fun enqueue(context: Context) {
        runCatching {
            val constraints = Constraints.Builder()
                .setRequiredNetworkType(NetworkType.CONNECTED)
                .build()
            val request = OneTimeWorkRequestBuilder<PendingSyncWorker>()
                .setConstraints(constraints)
                .setBackoffCriteria(BackoffPolicy.EXPONENTIAL, 15, TimeUnit.SECONDS)
                .build()
            WorkManager.getInstance(context.applicationContext)
                .enqueueUniqueWork(UNIQUE_WORK_NAME, ExistingWorkPolicy.REPLACE, request)
        }.onFailure { ex ->
            Log.w("TamaPendingSync", "Failed to schedule pending sync work", ex)
        }
    }
}
