using System.Security.Cryptography;
using Tama.Data.Database;
using Xunit;

namespace Tama.Tests;

/// <summary>
/// DatabaseKeyService 内存保护行为验证：
///   · 常驻槽位不保存明文（Windows 下应启用 CryptProtectMemory）；
///   · UseKey 的临时缓冲区用完（含异常路径）立即清零；
///   · 并发读取安全、Lock/Dispose 后立即失效。
/// </summary>
public class DatabaseKeyServiceTests
{
    [Fact]
    public void ResidentBuffer_DoesNotStorePlaintextKey_AndRoundTrips()
    {
        var original = RandomNumberGenerator.GetBytes(32);
        var callerCopy = (byte[])original.Clone();

        using var svc = new DatabaseKeyService();
        svc.SetKey(callerCopy);
        CryptographicOperations.ZeroMemory(callerCopy);

        Assert.True(svc.IsUnlocked);
        if (OperatingSystem.IsWindows())
            Assert.True(svc.IsOsMemoryProtectionActive);

        var stored = svc.ReadProtectedSnapshotForTest();
        Assert.NotNull(stored);
        Assert.Equal(32, stored!.Length);
        Assert.NotEqual(original, stored);

        var recovered = svc.CopyKey();
        try
        {
            Assert.Equal(original, recovered);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recovered);
        }

        Assert.Equal(Convert.ToHexString(original), svc.GetDbPassword());
        Assert.True(svc.UseKey(k => k.SequenceEqual(original)));
    }

    [Fact]
    public void UseKey_ZerosTemporaryBuffer_EvenWhenActionThrows()
    {
        var original = RandomNumberGenerator.GetBytes(32);
        using var svc = new DatabaseKeyService();
        svc.SetKey(original);

        byte[]? leaked = null;
        Assert.Throws<InvalidOperationException>(() =>
        {
            svc.UseKey(k =>
            {
                leaked = k;
                Assert.Equal(original, k);
                throw new InvalidOperationException("boom");
            });
        });

        Assert.NotNull(leaked);
        Assert.All(leaked!, b => Assert.Equal(0, b));
    }

    [Fact]
    public void ConcurrentReads_DoNotCorruptProtectedSlot()
    {
        var original = RandomNumberGenerator.GetBytes(32);
        var expectedHex = Convert.ToHexString(original);

        using var svc = new DatabaseKeyService();
        svc.SetKey(original);

        Parallel.For(0, 64, _ =>
        {
            Assert.Equal(expectedHex, svc.GetDbPassword());
            Assert.True(svc.UseKey(k => k.SequenceEqual(original)));
        });
    }

    [Fact]
    public void Lock_And_Dispose_ClearKeyAndRejectAccess()
    {
        var key1 = RandomNumberGenerator.GetBytes(32);
        var key2 = RandomNumberGenerator.GetBytes(32);

        var svc = new DatabaseKeyService();
        svc.SetKey(key1);
        svc.SetKey(key2);
        Assert.True(svc.UseKey(k => k.SequenceEqual(key2)));

        svc.Lock();
        Assert.False(svc.IsUnlocked);
        Assert.False(svc.IsOsMemoryProtectionActive);
        Assert.Null(svc.ReadProtectedSnapshotForTest());
        Assert.Throws<InvalidOperationException>(() => svc.CopyKey());
        Assert.Throws<InvalidOperationException>(() => svc.GetDbPassword());
        Assert.Throws<InvalidOperationException>(() => svc.UseKey(_ => { }));

        // Lock 后仍可再次解锁
        svc.SetKey(key1);
        Assert.True(svc.IsUnlocked);

        svc.Dispose();
        Assert.False(svc.IsUnlocked);
        Assert.Throws<ObjectDisposedException>(() => svc.SetKey(key1));
    }
}
