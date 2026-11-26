using System.Security.Cryptography;
using Serilog;

namespace Tama.Services.Auth;

public class DatabaseProtectionService
{
    private static readonly ILogger Log = Serilog.Log.ForContext<DatabaseProtectionService>();

    /// <summary>
    /// 设置敏感文件权限，只允许当前用户与 SYSTEM 访问，并断开多余继承 ACL（仅 Windows）。
    /// 非 Windows 平台依赖文件系统自身的权限模型（如 Unix umask / Android 沙盒）。
    /// </summary>
    public void SetFilePermissions(string dbPath) => RestrictFileToCurrentUser(dbPath);

    /// <summary>收紧单个敏感文件的 NTFS ACL（仅当前用户 + SYSTEM FullControl，移除继承）。</summary>
    public static void RestrictFileToCurrentUser(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
            return;

        try
        {
            var fileInfo = new FileInfo(path);
            var fileSecurity = fileInfo.GetAccessControl();

            var currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            if (currentUser is null) return;

            var localSystem = new System.Security.Principal.SecurityIdentifier(
                System.Security.Principal.WellKnownSidType.LocalSystemSid, null);

            fileSecurity.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (System.Security.AccessControl.FileSystemAccessRule existing in
                     fileSecurity.GetAccessRules(includeExplicit: true, includeInherited: true,
                         typeof(System.Security.Principal.SecurityIdentifier)))
            {
                fileSecurity.RemoveAccessRuleSpecific(existing);
            }

            fileSecurity.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                currentUser,
                System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.AccessControlType.Allow));
            fileSecurity.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                localSystem,
                System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.AccessControlType.Allow));

            fileInfo.SetAccessControl(fileSecurity);
            Log.Debug("Restricted ACL for {Path} to current user and SYSTEM", path);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to restrict file permissions for {Path}", path);
        }
    }

    /// <summary>
    /// 计算文件的SHA256哈希并保存
    /// </summary>
    public void SaveIntegrityHash(string dbPath)
    {
        if (!File.Exists(dbPath))
            return;

        try
        {
            var hash = ComputeHash(dbPath);
            var hashPath = dbPath + ".sha256";
            File.WriteAllBytes(hashPath, hash);
            Log.Information("Saved integrity hash for {Path}", dbPath);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to save integrity hash for {Path}", dbPath);
        }
    }

    /// <summary>
    /// 验证数据库文件完整性
    /// </summary>
    public bool VerifyIntegrity(string dbPath)
    {
        var hashPath = dbPath + ".sha256";

        if (!File.Exists(dbPath) || !File.Exists(hashPath))
            return true; // 没有哈希文件，跳过验证

        try
        {
            var savedHash = File.ReadAllBytes(hashPath);
            var currentHash = ComputeHash(dbPath);

            if (!savedHash.SequenceEqual(currentHash))
            {
                Log.Error("Database integrity check failed for {Path}", dbPath);
                return false;
            }

            Log.Information("Integrity verified for {Path}", dbPath);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Failed to verify integrity for {Path}", dbPath);
            return true; // 验证失败不阻止启动
        }
    }

    /// <summary>
    /// 保护数据库文件（权限 + 完整性校验）
    /// </summary>
    public void ProtectDatabase(string dbPath)
    {
        SetFilePermissions(dbPath);
        SaveIntegrityHash(dbPath);
    }

    /// <summary>
    /// 验证数据库完整性，如果失败返回false
    /// </summary>
    public bool ValidateDatabase(string dbPath)
    {
        return VerifyIntegrity(dbPath);
    }

    private static byte[] ComputeHash(string filePath)
    {
        using var sha256 = SHA256.Create();
        using var stream = File.OpenRead(filePath);
        return sha256.ComputeHash(stream);
    }
}
