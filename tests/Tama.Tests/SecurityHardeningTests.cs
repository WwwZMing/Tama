using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Tama.Data.Database;
using Tama.Services.Auth;
using Tama.Services.Bitwarden;
using Tama.Services.Logging;
using Xunit;

namespace Tama.Tests;

/// <summary>
/// 硬盘安全加固回归测试：
///   · SQLite 连接打开后启用 temp_store=MEMORY 与 secure_delete=ON；
///   · 日志初始化自动清理历史改名前的 keyguard-*.log（不影响 tama-*.log）；
///   · 日志邮箱脱敏；
///   · Windows 敏感文件 ACL 收紧到当前用户 + SYSTEM 且断开继承。
/// </summary>
public class SecurityHardeningTests
{
    [Fact]
    public async Task VaultDbConnectionInterceptor_AppliesMemoryTempStoreAndSecureDelete()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "tama-sec-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var dbPath = Path.Combine(tempDir, "vault.db");

        using var keyService = new DatabaseKeyService();
        var key = RandomNumberGenerator.GetBytes(32);
        keyService.SetKey(key);
        CryptographicOperations.ZeroMemory(key);

        try
        {
            var options = new DbContextOptionsBuilder<TamaDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .AddInterceptors(new VaultDbConnectionInterceptor(keyService))
                .Options;

            await using var db = new TamaDbContext(options);
            await db.Database.EnsureCreatedAsync();

            var conn = db.Database.GetDbConnection();
            await db.Database.OpenConnectionAsync();
            try
            {
                await using var tempStoreCmd = conn.CreateCommand();
                tempStoreCmd.CommandText = "PRAGMA temp_store;";
                var tempStore = Convert.ToInt64(await tempStoreCmd.ExecuteScalarAsync());

                await using var secureDeleteCmd = conn.CreateCommand();
                secureDeleteCmd.CommandText = "PRAGMA secure_delete;";
                var secureDelete = Convert.ToInt64(await secureDeleteCmd.ExecuteScalarAsync());

                // SQLite: temp_store=2 表示 MEMORY；secure_delete=1 表示 ON
                Assert.Equal(2L, tempStore);
                Assert.Equal(1L, secureDelete);
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void CleanupLegacyLogs_RemovesKeyguardLogsOnly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "tama-log-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var legacy1 = Path.Combine(tempDir, "keyguard-20260906.log");
            var legacy2 = Path.Combine(tempDir, "keyguard-20260911_001.log");
            var current = Path.Combine(tempDir, "tama-20261127.log");
            File.WriteAllText(legacy1, "old");
            File.WriteAllText(legacy2, "old2");
            File.WriteAllText(current, "keep");

            LogSetup.CleanupLegacyLogs(tempDir);

            Assert.False(File.Exists(legacy1));
            Assert.False(File.Exists(legacy2));
            Assert.True(File.Exists(current));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData("alice@example.com", "al***@example.com")]
    [InlineData("a@b.cn", "a***@b.cn")]
    [InlineData("ab@b.cn", "a***@b.cn")]
    [InlineData("not-an-email", "***")]
    [InlineData("", "(empty)")]
    [InlineData(null, "(empty)")]
    public void MaskEmail_MasksLocalPart(string? input, string expected)
    {
        Assert.Equal(expected, BitwardenApiClient.MaskEmail(input));
    }

    [Fact]
    public void RestrictFileToCurrentUser_DisablesInheritanceOnWindows()
    {
        if (!OperatingSystem.IsWindows()) return;

        var tempFile = Path.Combine(Path.GetTempPath(), $"tama-acl-{Guid.NewGuid():N}.dat");
        File.WriteAllText(tempFile, "secret-placeholder");
        try
        {
            DatabaseProtectionService.RestrictFileToCurrentUser(tempFile);

            var security = new FileInfo(tempFile).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);

            var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true,
                typeof(System.Security.Principal.SecurityIdentifier));
            var currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
            var localSystem = new System.Security.Principal.SecurityIdentifier(
                System.Security.Principal.WellKnownSidType.LocalSystemSid, null);

            var sids = new HashSet<System.Security.Principal.IdentityReference>();
            foreach (System.Security.AccessControl.FileSystemAccessRule rule in rules)
                sids.Add(rule.IdentityReference);

            Assert.Contains(currentUser, sids);
            Assert.Contains(localSystem, sids);
            Assert.Equal(2, sids.Count);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }
}
