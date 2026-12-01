using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Tama.NativeBridge;

/// <summary>
/// C ABI 导出点（严格匹配 <c>include/tama_core.h</c>）。
/// 同一份 NativeAOT 产物同时供：
///   1. Android Kotlin/JNI（通过 CMake 薄 JNI shim <c>libtama_jni.so</c> 调用）；
///   2. 未来 Flutter UI（通过 <c>dart:ffi</c> 直接加载 <c>libtama_core.so</c>）。
/// </summary>
public static unsafe class NativeExports
{
    [UnmanagedCallersOnly(EntryPoint = "tama_init", CallConvs = [typeof(CallConvCdecl)])]
    public static int TamaInit(byte* dataDirUtf8)
    {
        try
        {
            var dataDir = Marshal.PtrToStringUTF8((nint)dataDirUtf8);
            if (string.IsNullOrWhiteSpace(dataDir)) return -1;
            return TamaCoreRuntime.Initialize(dataDir);
        }
        catch
        {
            return -2;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "tama_shutdown", CallConvs = [typeof(CallConvCdecl)])]
    public static void TamaShutdown()
    {
        try
        {
            TamaCoreRuntime.Shutdown();
        }
        catch
        {
            // 绝不让托管异常穿过 C ABI 边界
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "tama_is_unlocked", CallConvs = [typeof(CallConvCdecl)])]
    public static int TamaIsUnlocked()
    {
        try
        {
            return TamaCoreRuntime.IsUnlocked ? 1 : 0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "tama_lock", CallConvs = [typeof(CallConvCdecl)])]
    public static void TamaLock()
    {
        try
        {
            TamaCoreRuntime.Lock();
        }
        catch
        {
            // 忽略异常
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "tama_register_biometric_callbacks", CallConvs = [typeof(CallConvCdecl)])]
    public static void TamaRegisterBiometricCallbacks(NativeBiometricCallbacks* callbacks)
    {
        try
        {
            TamaCoreRuntime.RegisterBiometricCallbacks(callbacks);
        }
        catch
        {
            // 忽略异常
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "tama_invoke", CallConvs = [typeof(CallConvCdecl)])]
    public static byte* TamaInvoke(byte* methodUtf8, byte* paramsJsonUtf8)
    {
        string responseJson;
        try
        {
            var method = Marshal.PtrToStringUTF8((nint)methodUtf8) ?? "";
            var paramsJson = paramsJsonUtf8 is null ? null : Marshal.PtrToStringUTF8((nint)paramsJsonUtf8);
            responseJson = TamaCoreRuntime.InvokeSync(method, paramsJson);
        }
        catch (Exception ex)
        {
            responseJson = NativeJsonEnvelope.Error(ex.Message, "UnhandledException");
        }

        return (byte*)Marshal.StringToCoTaskMemUTF8(responseJson);
    }

    [UnmanagedCallersOnly(EntryPoint = "tama_free_string", CallConvs = [typeof(CallConvCdecl)])]
    public static void TamaFreeString(byte* ptr)
    {
        if (ptr is not null)
            Marshal.FreeCoTaskMem((nint)ptr);
    }
}
