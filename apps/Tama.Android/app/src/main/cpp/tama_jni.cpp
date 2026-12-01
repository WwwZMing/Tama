#include <jni.h>
#include <android/log.h>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <string>

#include "tama_core.h"

#define LOG_TAG "TamaJNI"
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, LOG_TAG, __VA_ARGS__)

namespace {

JavaVM* g_jvm = nullptr;
std::mutex g_bio_mutex;
jobject g_bio_bridge = nullptr;

jmethodID g_mid_isAvailable = nullptr;
jmethodID g_mid_isConfigured = nullptr;
jmethodID g_mid_setupKey = nullptr;
jmethodID g_mid_encryptPassword = nullptr;
jmethodID g_mid_decryptPassword = nullptr;
jmethodID g_mid_saveEncryptedPassword = nullptr;
jmethodID g_mid_getEncryptedPassword = nullptr;
jmethodID g_mid_clearEncryptedPassword = nullptr;
jmethodID g_mid_authenticate = nullptr;

class ScopedJniEnv {
public:
    ScopedJniEnv() {
        if (!g_jvm) return;
        jint rc = g_jvm->GetEnv(reinterpret_cast<void**>(&env_), JNI_VERSION_1_6);
        if (rc == JNI_EDETACHED) {
            if (g_jvm->AttachCurrentThread(&env_, nullptr) == JNI_OK) {
                attached_ = true;
            } else {
                env_ = nullptr;
            }
        } else if (rc != JNI_OK) {
            env_ = nullptr;
        }
    }

    ~ScopedJniEnv() {
        if (attached_ && g_jvm) {
            g_jvm->DetachCurrentThread();
        }
    }

    JNIEnv* get() const { return env_; }

private:
    JNIEnv* env_ = nullptr;
    bool attached_ = false;
};

char* jstring_to_cstr(JNIEnv* env, jstring jstr) {
    if (!jstr) return nullptr;
    const char* chars = env->GetStringUTFChars(jstr, nullptr);
    if (!chars) return nullptr;
    char* copy = strdup(chars);
    env->ReleaseStringUTFChars(jstr, chars);
    return copy;
}

jobject acquire_bio_bridge(JNIEnv* env) {
    std::lock_guard<std::mutex> lock(g_bio_mutex);
    if (!g_bio_bridge) return nullptr;
    return env->NewLocalRef(g_bio_bridge);
}

int32_t cb_is_available() {
    ScopedJniEnv scoped;
    JNIEnv* env = scoped.get();
    if (!env) return 0;
    jobject bridge = acquire_bio_bridge(env);
    if (!bridge || !g_mid_isAvailable) return 0;
    jboolean ok = env->CallBooleanMethod(bridge, g_mid_isAvailable);
    if (env->ExceptionCheck()) { env->ExceptionClear(); ok = JNI_FALSE; }
    env->DeleteLocalRef(bridge);
    return ok ? 1 : 0;
}

int32_t cb_is_configured() {
    ScopedJniEnv scoped;
    JNIEnv* env = scoped.get();
    if (!env) return 0;
    jobject bridge = acquire_bio_bridge(env);
    if (!bridge || !g_mid_isConfigured) return 0;
    jboolean ok = env->CallBooleanMethod(bridge, g_mid_isConfigured);
    if (env->ExceptionCheck()) { env->ExceptionClear(); ok = JNI_FALSE; }
    env->DeleteLocalRef(bridge);
    return ok ? 1 : 0;
}

int32_t cb_setup_key() {
    ScopedJniEnv scoped;
    JNIEnv* env = scoped.get();
    if (!env) return 0;
    jobject bridge = acquire_bio_bridge(env);
    if (!bridge || !g_mid_setupKey) return 0;
    jboolean ok = env->CallBooleanMethod(bridge, g_mid_setupKey);
    if (env->ExceptionCheck()) { env->ExceptionClear(); ok = JNI_FALSE; }
    env->DeleteLocalRef(bridge);
    return ok ? 1 : 0;
}

char* cb_encrypt_password(const char* password_utf8) {
    if (!password_utf8) return nullptr;
    ScopedJniEnv scoped;
    JNIEnv* env = scoped.get();
    if (!env) return nullptr;
    jobject bridge = acquire_bio_bridge(env);
    if (!bridge || !g_mid_encryptPassword) return nullptr;

    jstring jpwd = env->NewStringUTF(password_utf8);
    auto jres = static_cast<jstring>(env->CallObjectMethod(bridge, g_mid_encryptPassword, jpwd));
    char* result = nullptr;
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
    } else if (jres) {
        result = jstring_to_cstr(env, jres);
        env->DeleteLocalRef(jres);
    }
    env->DeleteLocalRef(jpwd);
    env->DeleteLocalRef(bridge);
    return result;
}

char* cb_decrypt_password(const char* encrypted_utf8) {
    if (!encrypted_utf8) return nullptr;
    ScopedJniEnv scoped;
    JNIEnv* env = scoped.get();
    if (!env) return nullptr;
    jobject bridge = acquire_bio_bridge(env);
    if (!bridge || !g_mid_decryptPassword) return nullptr;

    jstring jenc = env->NewStringUTF(encrypted_utf8);
    auto jres = static_cast<jstring>(env->CallObjectMethod(bridge, g_mid_decryptPassword, jenc));
    char* result = nullptr;
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
    } else if (jres) {
        result = jstring_to_cstr(env, jres);
        env->DeleteLocalRef(jres);
    }
    env->DeleteLocalRef(jenc);
    env->DeleteLocalRef(bridge);
    return result;
}

void cb_save_encrypted_password(const char* encrypted_utf8) {
    if (!encrypted_utf8) return;
    ScopedJniEnv scoped;
    JNIEnv* env = scoped.get();
    if (!env) return;
    jobject bridge = acquire_bio_bridge(env);
    if (!bridge || !g_mid_saveEncryptedPassword) return;

    jstring jenc = env->NewStringUTF(encrypted_utf8);
    env->CallVoidMethod(bridge, g_mid_saveEncryptedPassword, jenc);
    if (env->ExceptionCheck()) env->ExceptionClear();
    env->DeleteLocalRef(jenc);
    env->DeleteLocalRef(bridge);
}

char* cb_get_encrypted_password() {
    ScopedJniEnv scoped;
    JNIEnv* env = scoped.get();
    if (!env) return nullptr;
    jobject bridge = acquire_bio_bridge(env);
    if (!bridge || !g_mid_getEncryptedPassword) return nullptr;

    auto jres = static_cast<jstring>(env->CallObjectMethod(bridge, g_mid_getEncryptedPassword));
    char* result = nullptr;
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
    } else if (jres) {
        result = jstring_to_cstr(env, jres);
        env->DeleteLocalRef(jres);
    }
    env->DeleteLocalRef(bridge);
    return result;
}

void cb_clear_encrypted_password() {
    ScopedJniEnv scoped;
    JNIEnv* env = scoped.get();
    if (!env) return;
    jobject bridge = acquire_bio_bridge(env);
    if (!bridge || !g_mid_clearEncryptedPassword) return;

    env->CallVoidMethod(bridge, g_mid_clearEncryptedPassword);
    if (env->ExceptionCheck()) env->ExceptionClear();
    env->DeleteLocalRef(bridge);
}

int32_t cb_authenticate(const char* title_utf8, const char* subtitle_utf8) {
    ScopedJniEnv scoped;
    JNIEnv* env = scoped.get();
    if (!env) return 0;
    jobject bridge = acquire_bio_bridge(env);
    if (!bridge || !g_mid_authenticate) return 0;

    jstring jtitle = env->NewStringUTF(title_utf8 ? title_utf8 : "");
    jstring jsub = env->NewStringUTF(subtitle_utf8 ? subtitle_utf8 : "");
    jboolean ok = env->CallBooleanMethod(bridge, g_mid_authenticate, jtitle, jsub);
    if (env->ExceptionCheck()) { env->ExceptionClear(); ok = JNI_FALSE; }
    env->DeleteLocalRef(jtitle);
    env->DeleteLocalRef(jsub);
    env->DeleteLocalRef(bridge);
    return ok ? 1 : 0;
}

void cb_free_host_string(char* ptr) {
    if (ptr) free(ptr);
}

} // namespace

JNIEXPORT jint JNICALL JNI_OnLoad(JavaVM* vm, void* /*reserved*/) {
    g_jvm = vm;
    return JNI_VERSION_1_6;
}

extern "C" JNIEXPORT jint JNICALL
Java_com_tama_app_core_TamaCoreNative_nativeInit(JNIEnv* env, jobject /*thiz*/, jstring dataDir) {
    if (!dataDir) return -1;
    const char* dirChars = env->GetStringUTFChars(dataDir, nullptr);
    if (!dirChars) return -1;
    int32_t rc = tama_init(dirChars);
    env->ReleaseStringUTFChars(dataDir, dirChars);
    return rc;
}

extern "C" JNIEXPORT void JNICALL
Java_com_tama_app_core_TamaCoreNative_nativeShutdown(JNIEnv* /*env*/, jobject /*thiz*/) {
    tama_shutdown();
}

extern "C" JNIEXPORT jboolean JNICALL
Java_com_tama_app_core_TamaCoreNative_nativeIsUnlocked(JNIEnv* /*env*/, jobject /*thiz*/) {
    return tama_is_unlocked() != 0 ? JNI_TRUE : JNI_FALSE;
}

extern "C" JNIEXPORT void JNICALL
Java_com_tama_app_core_TamaCoreNative_nativeLock(JNIEnv* /*env*/, jobject /*thiz*/) {
    tama_lock();
}

extern "C" JNIEXPORT jstring JNICALL
Java_com_tama_app_core_TamaCoreNative_nativeInvoke(
    JNIEnv* env,
    jobject /*thiz*/,
    jstring method,
    jstring paramsJson
) {
    if (!method) return env->NewStringUTF("{\"ok\":false,\"error\":\"method is null\"}");
    const char* methodChars = env->GetStringUTFChars(method, nullptr);
    const char* paramsChars = paramsJson ? env->GetStringUTFChars(paramsJson, nullptr) : nullptr;

    char* response = tama_invoke(methodChars, paramsChars);

    if (paramsChars) env->ReleaseStringUTFChars(paramsJson, paramsChars);
    env->ReleaseStringUTFChars(method, methodChars);

    if (!response) {
        return env->NewStringUTF("{\"ok\":false,\"error\":\"null native response\"}");
    }

    jstring jres = env->NewStringUTF(response);
    tama_free_string(response);
    return jres;
}

extern "C" JNIEXPORT void JNICALL
Java_com_tama_app_core_TamaCoreNative_nativeRegisterBiometricBridge(
    JNIEnv* env,
    jobject /*thiz*/,
    jobject bridge
) {
    std::lock_guard<std::mutex> lock(g_bio_mutex);

    if (g_bio_bridge) {
        env->DeleteGlobalRef(g_bio_bridge);
        g_bio_bridge = nullptr;
    }

    if (!bridge) {
        tama_register_biometric_callbacks(nullptr);
        return;
    }

    jclass cls = env->GetObjectClass(bridge);
    g_mid_isAvailable = env->GetMethodID(cls, "isAvailable", "()Z");
    g_mid_isConfigured = env->GetMethodID(cls, "isConfigured", "()Z");
    g_mid_setupKey = env->GetMethodID(cls, "setupKey", "()Z");
    g_mid_encryptPassword = env->GetMethodID(cls, "encryptPassword", "(Ljava/lang/String;)Ljava/lang/String;");
    g_mid_decryptPassword = env->GetMethodID(cls, "decryptPassword", "(Ljava/lang/String;)Ljava/lang/String;");
    g_mid_saveEncryptedPassword = env->GetMethodID(cls, "saveEncryptedPassword", "(Ljava/lang/String;)V");
    g_mid_getEncryptedPassword = env->GetMethodID(cls, "getEncryptedPassword", "()Ljava/lang/String;");
    g_mid_clearEncryptedPassword = env->GetMethodID(cls, "clearEncryptedPassword", "()V");
    g_mid_authenticate = env->GetMethodID(cls, "authenticate", "(Ljava/lang/String;Ljava/lang/String;)Z");
    env->DeleteLocalRef(cls);

    if (env->ExceptionCheck()) {
        LOGE("Failed to resolve biometric bridge method IDs");
        env->ExceptionClear();
        tama_register_biometric_callbacks(nullptr);
        return;
    }

    g_bio_bridge = env->NewGlobalRef(bridge);

    TamaBiometricCallbacks cbs{};
    cbs.is_available = &cb_is_available;
    cbs.is_configured = &cb_is_configured;
    cbs.setup_key = &cb_setup_key;
    cbs.encrypt_password = &cb_encrypt_password;
    cbs.decrypt_password = &cb_decrypt_password;
    cbs.save_encrypted_password = &cb_save_encrypted_password;
    cbs.get_encrypted_password = &cb_get_encrypted_password;
    cbs.clear_encrypted_password = &cb_clear_encrypted_password;
    cbs.authenticate = &cb_authenticate;
    cbs.free_host_string = &cb_free_host_string;

    tama_register_biometric_callbacks(&cbs);
}
