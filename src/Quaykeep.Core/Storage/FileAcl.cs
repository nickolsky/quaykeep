using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Quaykeep.Core.Storage;

public static class FileAcl
{
    /// <summary>
    /// Grants access to the current user only — OpenSSH refuses private key files that others can read. Windows: removes
    /// inherited permissions. Linux / macOS: mode 600.
    /// </summary>
    public static void RestrictToCurrentUser(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            return;
        }
        RestrictWindows(path);
    }

    [SupportedOSPlatform("windows")]
    private static void RestrictWindows(string path)
    {
        var me = WindowsIdentity.GetCurrent().User!;
        var security = new FileSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl, AccessControlType.Allow));
        // the access list only: the creator owns the file and may change it, while setting the owner needs "take
        // ownership", which folders granting Modify (D:\..., shares) don't give
        new FileInfo(path).SetAccessControl(security);
    }

    /// <summary>Writes a file that is readable only by the current user from the start; nothing is left when that fails.</summary>
    public static void WritePrivate(string path, string content)
    {
        File.WriteAllText(path, "");
        try
        {
            RestrictToCurrentUser(path);
        }
        catch
        {
            File.Delete(path);
            throw;
        }
        File.WriteAllText(path, content);
    }
}
