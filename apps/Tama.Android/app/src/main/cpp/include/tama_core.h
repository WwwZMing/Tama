#pragma once

#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/**
 * 宿主（Android Kotlin/JNI 或未来 Flutter 平台通道）向 C# NativeAOT 核心注册的生物识别回调表。
 * 所有返回 char* 的回调需由宿主分配并在 C# 拷贝完后通过 free_host_string 释放。
 */
typedef struct TamaBiometricCallbacks {
    int32_t (*is_available)(void);
    int32_t (*is_configured)(void);
    int32_t (*setup_key)(void);
    char*   (*encrypt_password)(const char* password_utf8);
    char*   (*decrypt_password)(const char* encrypted_utf8);
    void    (*save_encrypted_password)(const char* encrypted_utf8);
    char*   (*get_encrypted_password)(void);
    void    (*clear_encrypted_password)(void);
    int32_t (*authenticate)(const char* title_utf8, const char* subtitle_utf8);
    void    (*free_host_string)(char* ptr);
} TamaBiometricCallbacks;

/** 初始化核心运行时与数据目录（如 Android 的 context.filesDir + "/Tama"）。返回 0 表示成功。 */
int32_t tama_init(const char* data_dir_utf8);

/** 锁定保险库、清零内存密钥并释放核心运行时。 */
void tama_shutdown(void);

/** 零分配检查当前保险库是否已解锁（1 = 已解锁，0 = 已锁定）。 */
int32_t tama_is_unlocked(void);

/** 零分配立即锁定保险库并清零内存根密钥（息屏广播可直接调用）。 */
void tama_lock(void);

/** 注册平台生物识别回调（传入 NULL 表示清空并回退到不可用）。 */
void tama_register_biometric_callbacks(const TamaBiometricCallbacks* callbacks);

/**
 * 统一 JSON-RPC 调用入口（同时服务于 Kotlin JNI 与未来 Flutter dart:ffi）。
 * 返回 UTF-8 JSON 字符串（{"ok":true,"data":...} 或 {"ok":false,"error":"...","code":"..."}）。
 * 调用方必须使用 tama_free_string 释放返回值。
 */
char* tama_invoke(const char* method_utf8, const char* params_json_utf8);

/** 释放由 tama_invoke 返回的 UTF-8 字符串内存。 */
void tama_free_string(char* ptr);

#ifdef __cplusplus
}
#endif
