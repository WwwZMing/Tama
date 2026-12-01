using System.Runtime.InteropServices;
using Tama.Core.Interfaces;

namespace Tama.NativeBridge;

/// <summary>
/// 与 <c>include/tama_core.h</c> 中 <c>TamaBiometricCallbacks</c> 二进制布局严格一致的 C 回调表。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct NativeBiometricCallbacks
{
    public delegate* unmanaged[Cdecl]<int> IsAvailable;
    public delegate* unmanaged[Cdecl]<int> IsConfigured;
    public delegate* unmanaged[Cdecl]<int> SetupKey;
    public delegate* unmanaged[Cdecl]<byte*, byte*> EncryptPassword;
    public delegate* unmanaged[Cdecl]<byte*, byte*> DecryptPassword;
    public delegate* unmanaged[Cdecl]<byte*, void> SaveEncryptedPassword;
    public delegate* unmanaged[Cdecl]<byte*> GetEncryptedPassword;
    public delegate* unmanaged[Cdecl]<void> ClearEncryptedPassword;
    public delegate* unmanaged[Cdecl]<byte*, byte*, int> Authenticate;
    public delegate* unmanaged[Cdecl]<byte*, void> FreeHostString;
}

/// <summary>
/// 把 C# 领域层的 <see cref="IBiometricService"/> 与 <see cref="IPasskeyPlatformService"/>
/// 转发到原生宿主（Android Kotlin AndroidKeyStore + BiometricPrompt）注册的 C 函数指针。
/// 彻底摆脱 Xamarin / Java.Interop。
/// </summary>
internal sealed unsafe class NativeBiometricBridge : IBiometricService, IPasskeyPlatformService
{
    private readonly Lock _gate = new();
    private NativeBiometricCallbacks _callbacks;
    private bool _hasCallbacks;

    public void Register(NativeBiometricCallbacks* callbacks)
    {
        lock (_gate)
        {
            if (callbacks is null)
            {
                _callbacks = default;
                _hasCallbacks = false;
            }
            else
            {
                _callbacks = *callbacks;
                _hasCallbacks = true;
            }
        }
    }

    private bool TryGetCallbacks(out NativeBiometricCallbacks cb)
    {
        lock (_gate)
        {
            cb = _callbacks;
            return _hasCallbacks;
        }
    }

    public bool IsAvailable()
    {
        if (!TryGetCallbacks(out var cb) || cb.IsAvailable is null) return false;
        return cb.IsAvailable() != 0;
    }

    public bool IsConfigured()
    {
        if (!TryGetCallbacks(out var cb) || cb.IsConfigured is null) return false;
        return cb.IsConfigured() != 0;
    }

    public void SetupKey()
    {
        if (!TryGetCallbacks(out var cb) || cb.SetupKey is null) return;
        cb.SetupKey();
    }

    public string? EncryptPassword(string password)
    {
        if (string.IsNullOrEmpty(password)) return null;
        if (!TryGetCallbacks(out var cb) || cb.EncryptPassword is null) return null;

        var inputPtr = (byte*)Marshal.StringToCoTaskMemUTF8(password);
        try
        {
            var resultPtr = cb.EncryptPassword(inputPtr);
            return ReadAndFreeHostString(resultPtr, cb.FreeHostString);
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUTF8((nint)inputPtr);
        }
    }

    public string? DecryptPassword(string encrypted)
    {
        if (string.IsNullOrEmpty(encrypted)) return null;
        if (!TryGetCallbacks(out var cb) || cb.DecryptPassword is null) return null;

        var inputPtr = (byte*)Marshal.StringToCoTaskMemUTF8(encrypted);
        try
        {
            var resultPtr = cb.DecryptPassword(inputPtr);
            return ReadAndFreeHostString(resultPtr, cb.FreeHostString);
        }
        finally
        {
            Marshal.FreeCoTaskMem((nint)inputPtr);
        }
    }

    public void SaveEncryptedPassword(string encrypted)
    {
        if (string.IsNullOrEmpty(encrypted)) return;
        if (!TryGetCallbacks(out var cb) || cb.SaveEncryptedPassword is null) return;

        var inputPtr = (byte*)Marshal.StringToCoTaskMemUTF8(encrypted);
        try
        {
            cb.SaveEncryptedPassword(inputPtr);
        }
        finally
        {
            Marshal.FreeCoTaskMem((nint)inputPtr);
        }
    }

    public string? GetEncryptedPassword()
    {
        if (!TryGetCallbacks(out var cb) || cb.GetEncryptedPassword is null) return null;
        var resultPtr = cb.GetEncryptedPassword();
        return ReadAndFreeHostString(resultPtr, cb.FreeHostString);
    }

    public void ClearEncryptedPassword()
    {
        if (!TryGetCallbacks(out var cb) || cb.ClearEncryptedPassword is null) return;
        cb.ClearEncryptedPassword();
    }

    public Task<bool> AuthenticateAsync(string title, string subtitle)
    {
        if (!TryGetCallbacks(out var cb) || cb.Authenticate is null)
            return Task.FromResult(false);

        // 宿主弹窗会阻塞等待用户按指纹，放到线程池避免卡死当前同步上下文
        return Task.Run(() =>
        {
            var titlePtr = (byte*)Marshal.StringToCoTaskMemUTF8(title ?? string.Empty);
            var subtitlePtr = (byte*)Marshal.StringToCoTaskMemUTF8(subtitle ?? string.Empty);
            try
            {
                return cb.Authenticate(titlePtr, subtitlePtr) != 0;
            }
            finally
            {
                Marshal.FreeCoTaskMem((nint)titlePtr);
                Marshal.FreeCoTaskMem((nint)subtitlePtr);
            }
        });
    }

    private static string? ReadAndFreeHostString(byte* ptr, delegate* unmanaged[Cdecl]<byte*, void> freeFn)
    {
        if (ptr is null) return null;
        try
        {
            return Marshal.PtrToStringUTF8((nint)ptr);
        }
        finally
        {
            if (freeFn is not null)
                freeFn(ptr);
        }
    }
}
