using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Tama.Data.Database;

/// <summary>
/// 内存中的数据库加密密钥管理器（32 字节保险库根密钥，不持久化到磁盘）。
///
/// 保护策略：
///   · 驻留密钥始终放在非托管堆中，避免 .NET 压缩式 GC 搬运/残留副本；
///   · Windows 上用 <c>CryptProtectMemory(CRYPTPROTECTMEMORY_SAME_PROCESS)</c> 原地加密，
///     并尽量调用 <c>VirtualLock</c> 降低换出到页面文件的概率；
///   · 非 Windows 平台（Android/Linux/macOS）回退到进程内随机掩码（两块独立非托管内存 XOR），
///     虽然没有内核级加密强度，但仍可避免托管堆搬运与明文连续驻留；
///   · 读取时只把密文拷到临时缓冲区解开，常驻槽位本身永不以明文出现；
///     调用方优先用 <see cref="UseKey(Action{byte[]})"/> / <see cref="UseKey{T}(Func{byte[], T})"/>，
///     由本服务在 <c>finally</c> 中统一清零临时副本。
/// </summary>
public sealed class DatabaseKeyService : IDisposable
{
    private const int KeyLength = 32;

    private ProtectedKeySlot? _slot;
    private readonly Lock _gate = new();
    private bool _disposed;

    /// <summary>密钥是否已解锁（主密码/生物识别/恢复流程已载入根密钥）</summary>
    public bool IsUnlocked => Volatile.Read(ref _slot) is not null;

    /// <summary>根密钥载入（解锁）后触发，用于唤醒休眠中的后台任务（避免锁定时轮询耗电）。</summary>
    public event Action? Unlocked;

    /// <summary>当前常驻密钥是否受操作系统内存加密保护（Windows 为 CryptProtectMemory）。</summary>
    public bool IsOsMemoryProtectionActive
    {
        get
        {
            lock (_gate)
            {
                return _slot?.UsesOsProtection == true;
            }
        }
    }

    /// <summary>
    /// 设置 32 字节保险库根密钥（由 AuthSessionService 在验证凭据后调用）。
    /// 服务自己保护并持有一份非托管副本，并立即清零销毁旧槽位；调用方仍应清掉传入数组。
    /// </summary>
    public void SetKey(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key.Length != KeyLength) throw new ArgumentException("Database key must be 32 bytes", nameof(key));

        var replacement = ProtectedKeySlot.Create(key);
        ProtectedKeySlot? previous;
        lock (_gate)
        {
            if (_disposed)
            {
                replacement.Dispose();
                throw new ObjectDisposedException(nameof(DatabaseKeyService));
            }
            previous = _slot;
            Volatile.Write(ref _slot, replacement);
        }
        previous?.Dispose();

        var handlers = Unlocked;
        if (handlers is not null)
        {
            foreach (Action handler in handlers.GetInvocationList())
            {
                try { handler(); }
                catch { /* 订阅方异常不能破坏解锁流程 */ }
            }
        }
    }

    /// <summary>
    /// 在受控作用域内使用明文密钥副本，回调返回（或抛异常）后立即清零临时数组。
    /// 这是推荐的密钥使用方式。
    /// </summary>
    public void UseKey(Action<byte[]> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var key = CopyKey();
        try
        {
            action(key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// 在受控作用域内使用明文密钥副本并返回结果，结束后立即清零临时数组。
    /// </summary>
    public T UseKey<T>(Func<byte[], T> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var key = CopyKey();
        try
        {
            return action(key);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// 获取当前密钥的一份临时副本，未解锁时抛出异常。
    /// 调用方优先使用 <see cref="UseKey(Action{byte[]})"/>；直接调用本方法后应自行清零返回数组。
    /// </summary>
    public byte[] GetKey() => CopyKey();

    /// <summary>
    /// 取一份可安全交给密钥包装逻辑的明文副本。调用方负责在完成后清零。
    /// </summary>
    public byte[] CopyKey()
    {
        var copy = new byte[KeyLength];
        try
        {
            lock (_gate)
            {
                if (_slot is null)
                    throw new InvalidOperationException("Vault is locked. Unlock first.");
                _slot.UnprotectTo(copy);
            }
            return copy;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(copy);
            throw;
        }
    }

    /// <summary>获取密钥的 hex 字符串（用于 SQLite3MC 密码注入），临时字节数组立刻清零。</summary>
    public string GetDbPassword() => UseKey(Convert.ToHexString);

    /// <summary>清除并释放内存中的受保护密钥槽位。</summary>
    public void Lock()
    {
        ProtectedKeySlot? previous;
        lock (_gate)
        {
            previous = _slot;
            Volatile.Write(ref _slot, null);
        }
        previous?.Dispose();
    }

    public void Dispose()
    {
        ProtectedKeySlot? previous;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            previous = _slot;
            Volatile.Write(ref _slot, null);
        }
        previous?.Dispose();
    }

    /// <summary>仅供单测验证驻留槽位确实不是明文存储。</summary>
    internal byte[]? ReadProtectedSnapshotForTest()
    {
        lock (_gate)
        {
            return _slot?.ReadRawBytesForTest();
        }
    }

    private sealed class ProtectedKeySlot : IDisposable
    {
        private const uint CryptProtectMemorySameProcess = 0x00;
        private static readonly byte[] ZeroBlock = new byte[KeyLength];

        private IntPtr _buffer;
        private IntPtr _maskBuffer;
        private bool _lockedInRam;
        private bool _disposed;

        public bool UsesOsProtection { get; }

        private ProtectedKeySlot(IntPtr buffer, IntPtr maskBuffer, bool usesOsProtection, bool lockedInRam)
        {
            _buffer = buffer;
            _maskBuffer = maskBuffer;
            UsesOsProtection = usesOsProtection;
            _lockedInRam = lockedInRam;
        }

        public static ProtectedKeySlot Create(byte[] key)
        {
            var buffer = Marshal.AllocHGlobal(KeyLength);
            var lockedInRam = false;
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    lockedInRam = TryVirtualLock(buffer, KeyLength);
                    Marshal.Copy(key, 0, buffer, KeyLength);
                    if (CryptProtectMemory(buffer, KeyLength, CryptProtectMemorySameProcess))
                        return new ProtectedKeySlot(buffer, IntPtr.Zero, usesOsProtection: true, lockedInRam: lockedInRam);
                }

                // 非 Windows（或 Windows 精简环境 CryptProtectMemory 不可用）：
                // 回退为两块独立非托管内存 XOR 掩码，避免明文留在托管堆或连续内存块里。
                var maskBuffer = Marshal.AllocHGlobal(KeyLength);
                var pad = new byte[KeyLength];
                var masked = new byte[KeyLength];
                try
                {
                    RandomNumberGenerator.Fill(pad);
                    for (var i = 0; i < KeyLength; i++)
                        masked[i] = (byte)(key[i] ^ pad[i]);

                    Marshal.Copy(pad, 0, maskBuffer, KeyLength);
                    Marshal.Copy(masked, 0, buffer, KeyLength);
                    return new ProtectedKeySlot(buffer, maskBuffer, usesOsProtection: false, lockedInRam: lockedInRam);
                }
                catch
                {
                    ZeroAndFree(maskBuffer, locked: false);
                    throw;
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(pad);
                    CryptographicOperations.ZeroMemory(masked);
                }
            }
            catch
            {
                ZeroAndFree(buffer, lockedInRam);
                throw;
            }
        }

        public void UnprotectTo(byte[] destination)
        {
            if (_disposed)
                throw new InvalidOperationException("Vault is locked. Unlock first.");

            Marshal.Copy(_buffer, destination, 0, KeyLength);
            if (UsesOsProtection)
            {
                var handle = GCHandle.Alloc(destination, GCHandleType.Pinned);
                try
                {
                    if (!CryptUnprotectMemory(handle.AddrOfPinnedObject(), KeyLength, CryptProtectMemorySameProcess))
                        throw new CryptographicException(Marshal.GetLastWin32Error());
                }
                finally
                {
                    handle.Free();
                }
                return;
            }

            var pad = new byte[KeyLength];
            try
            {
                Marshal.Copy(_maskBuffer, pad, 0, KeyLength);
                for (var i = 0; i < KeyLength; i++)
                    destination[i] ^= pad[i];
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pad);
            }
        }

        public byte[] ReadRawBytesForTest()
        {
            if (_disposed) return [];
            var raw = new byte[KeyLength];
            Marshal.Copy(_buffer, raw, 0, KeyLength);
            return raw;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            var buf = _buffer;
            var mask = _maskBuffer;
            var locked = _lockedInRam;
            _buffer = IntPtr.Zero;
            _maskBuffer = IntPtr.Zero;
            _lockedInRam = false;

            if (buf != IntPtr.Zero) ZeroAndFree(buf, locked);
            if (mask != IntPtr.Zero) ZeroAndFree(mask, locked: false);
            GC.SuppressFinalize(this);
        }

        ~ProtectedKeySlot() => Dispose();

        private static void ZeroAndFree(IntPtr ptr, bool locked)
        {
            Marshal.Copy(ZeroBlock, 0, ptr, KeyLength);
            Thread.MemoryBarrier();
            if (locked && OperatingSystem.IsWindows())
                TryVirtualUnlock(ptr, KeyLength);
            Marshal.FreeHGlobal(ptr);
        }

        private static bool TryVirtualLock(IntPtr addr, nuint size)
        {
            try { return VirtualLock(addr, size); }
            catch { return false; }
        }

        private static void TryVirtualUnlock(IntPtr addr, nuint size)
        {
            try { VirtualUnlock(addr, size); }
            catch { /* 忽略解锁失败 */ }
        }

        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern bool CryptProtectMemory(IntPtr pDataIn, uint cbDataIn, uint dwFlags);

        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern bool CryptUnprotectMemory(IntPtr pDataIn, uint cbDataIn, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualLock(IntPtr lpAddress, nuint dwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualUnlock(IntPtr lpAddress, nuint dwSize);
    }
}
