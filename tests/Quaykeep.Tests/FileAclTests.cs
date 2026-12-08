using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Quaykeep.Core.Storage;

namespace Quaykeep.Tests;

/// <remarks>Windows access lists: the test returns early elsewhere.</remarks>
[SupportedOSPlatform("windows")]
public class FileAclTests
{
    /// <summary>
    /// An exported private key in a folder where the user has Modify but not Full Control (D:\..., shares): no
    /// "take ownership" right there, so the file must be restricted without changing its owner.
    /// </summary>
    [Fact]
    public void Private_File_Is_Written_And_Restricted_In_A_Modify_Only_Folder()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var tmp = new TempDir();
        var dir = Path.Combine(tmp.Path, "modify-only");
        Directory.CreateDirectory(dir);
        ModifyOnly(dir);
        var file = Path.Combine(dir, "id_test");

        FileAcl.WritePrivate(file, "PRIVATE");

        Assert.Equal("PRIVATE", File.ReadAllText(file));
        var rules = new FileInfo(file).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>().ToList();
        var me = WindowsIdentity.GetCurrent().User!;
        Assert.All(rules, r => Assert.Equal(me, r.IdentityReference));
        Assert.True(new FileInfo(file).GetAccessControl().AreAccessRulesProtected);
    }

    /// <summary>The folder grants only Modify (inheritable) to the current user: no WRITE_OWNER, no WRITE_DAC on it.</summary>
    [SupportedOSPlatform("windows")]
    private static void ModifyOnly(string dir)
    {
        var me = WindowsIdentity.GetCurrent().User!;
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(dir).SetAccessControl(security);
    }
}
