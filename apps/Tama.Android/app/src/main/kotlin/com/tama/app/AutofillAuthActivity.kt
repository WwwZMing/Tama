package com.tama.app

import android.app.Activity
import android.content.Intent
import android.os.Build
import android.service.autofill.Dataset
import android.view.autofill.AutofillId
import android.view.autofill.AutofillManager
import android.view.autofill.AutofillValue
import android.widget.RemoteViews

/**
 * Android Autofill 认证/新建回填专用 Activity（standard 启动模式，不带 FLAG_ACTIVITY_NEW_TASK）：
 * 承接 AutofillService 的 PendingIntent，复用意图完整的 Compose 解锁/保险库/新建界面；
 * 当用户新建保存或点选条目后，通过 EXTRA_AUTHENTICATION_RESULT 直接把凭据 Dataset 回填进原浏览器/App 并关闭自身。
 */
@Suppress("DEPRECATION")
class AutofillAuthActivity : MainActivity() {
    companion object {
        const val EXTRA_USERNAME_ID = "autofill_username_id"
        const val EXTRA_PASSWORD_ID = "autofill_password_id"
    }

    override val isAutofillAuthMode: Boolean = true

    override fun cancelAutofillSession() {
        setResult(Activity.RESULT_CANCELED)
        finish()
    }

    override fun finishWithAutofillResult(label: String, username: String?, password: String?) {
        val usernameId = readAutofillId(EXTRA_USERNAME_ID)
        val passwordId = readAutofillId(EXTRA_PASSWORD_ID)

        if (usernameId == null && passwordId == null) {
            setResult(Activity.RESULT_CANCELED)
            finish()
            return
        }

        val builder = Dataset.Builder()
        var hasValue = false

        if (usernameId != null && !username.isNullOrEmpty()) {
            val views = RemoteViews(packageName, R.layout.autofill_dataset_item).apply {
                setTextViewText(R.id.autofill_label, username.ifBlank { label })
            }
            builder.setValue(usernameId, AutofillValue.forText(username), views)
            hasValue = true
        }
        if (passwordId != null && !password.isNullOrEmpty()) {
            val views = RemoteViews(packageName, R.layout.autofill_dataset_item).apply {
                setTextViewText(R.id.autofill_label, label.ifBlank { username.orEmpty() })
            }
            builder.setValue(passwordId, AutofillValue.forText(password), views)
            hasValue = true
        }

        if (!hasValue) {
            setResult(Activity.RESULT_CANCELED)
            finish()
            return
        }

        val reply = Intent().putExtra(AutofillManager.EXTRA_AUTHENTICATION_RESULT, builder.build())
        setResult(Activity.RESULT_OK, reply)
        finish()
    }

    private fun readAutofillId(key: String): AutofillId? {
        return if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            intent?.getParcelableExtra(key, AutofillId::class.java)
        } else {
            @Suppress("DEPRECATION")
            intent?.getParcelableExtra(key)
        }
    }
}
