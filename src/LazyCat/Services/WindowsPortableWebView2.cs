using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LazyCat.Services;

internal static class WindowsPortableWebView2
{
    internal static string RuntimeDirectory { get; } = Path.Combine(AppContext.BaseDirectory, "WebView2Runtime");
    [SupportedOSPlatform("windows")]
    private const FileSystemRights SandboxRights = FileSystemRights.ReadAndExecute;
    [SupportedOSPlatform("windows")]
    private const InheritanceFlags Descendants = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    [SupportedOSPlatform("windows")]
    internal static void EnsureRuntimeAccess()
    {
        var directory = new DirectoryInfo(RuntimeDirectory);
        var executable = new FileInfo(Path.Combine(directory.FullName, "msedgewebview2.exe"));
        if (!directory.Exists || !executable.Exists)
            throw new FileNotFoundException("便携包缺少 WebView2 运行文件。");
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0 ||
            (executable.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("WebView2 运行目录须使用解压后的原始文件。");

        // Required by the fixed runtime's renderer sandbox. Limit the grants to its own files.
        SecurityIdentifier[] groups = [new("S-1-15-2-1"), new("S-1-15-2-2")];
        var directoryAccess = directory.GetAccessControl(AccessControlSections.Access);
        var changed = false;
        foreach (var group in groups)
        {
            if (HasSandboxAccess(directoryAccess, group, Descendants)) continue;
            directoryAccess.AddAccessRule(new FileSystemAccessRule(group, SandboxRights, Descendants,
                PropagationFlags.None, AccessControlType.Allow));
            if (!HasSandboxAccess(directoryAccess, group, Descendants))
                throw new UnauthorizedAccessException("现有 Windows 权限阻止 WebView2 沙箱读取运行目录。");
            changed = true;
        }
        if (changed) directory.SetAccessControl(directoryAccess);

        var executableAccess = executable.GetAccessControl(AccessControlSections.Access);
        if (groups.Any(group => !HasSandboxAccess(executableAccess, group, InheritanceFlags.None)))
            throw new UnauthorizedAccessException("WebView2 运行文件没有继承读取和执行权限。");
    }

    [SupportedOSPlatform("windows")]
    private static bool HasSandboxAccess(FileSystemSecurity access, SecurityIdentifier group, InheritanceFlags inheritance)
    {
        var rules = access.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(rule => rule.IdentityReference.Equals(group) && (rule.PropagationFlags & PropagationFlags.InheritOnly) == 0)
            .ToArray();
        return !rules.Any(rule => rule.AccessControlType == AccessControlType.Deny && (rule.FileSystemRights & SandboxRights) != 0)
            && rules.Any(rule => rule.AccessControlType == AccessControlType.Allow
                && (rule.FileSystemRights & SandboxRights) == SandboxRights
                && (rule.InheritanceFlags & inheritance) == inheritance
                && (rule.PropagationFlags & PropagationFlags.NoPropagateInherit) == 0);
    }
}
