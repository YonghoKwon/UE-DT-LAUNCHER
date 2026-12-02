using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

[SupportedOSPlatform("windows")]
internal static class WindowsPortableStorage
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier SystemAccount = new(WellKnownSidType.LocalSystemSid, null);

    internal static string LocalDataRoot()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new UnauthorizedAccessException("The current Windows account has no usable LocalAppData path.");
        return Path.Combine(path, "UE-DT Launcher");
    }

    internal static void EnsurePrivateDirectory(string path, bool create = true)
    {
        ProtectedCredentialFile.CheckAncestors(path);
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        var directory = new DirectoryInfo(path);
        if (create && !directory.Exists)
        {
            var acl = new DirectorySecurity();
            acl.SetOwner(user);
            acl.SetAccessRuleProtection(true, preserveInheritance: false);
            foreach (var sid in new[] { user, Administrators, SystemAccount })
                acl.AddAccessRule(DirectoryRule(sid));
            directory.Create(acl);
        }
        var current = directory.GetAccessControl();
        RequirePrivateOwner(current, user, requireProtectedAcl: true);
        // Also supplies the inheritable access needed by new settings and state files.
        if (HasFullControl(current, user, inheritable: true)) return;
        current.AddAccessRule(DirectoryRule(user));
        directory.SetAccessControl(current);
    }

    internal static void RepairOwnedFile(string path, bool requireProtectedAcl)
    {
        var directory = Path.GetDirectoryName(path)!;
        // Validate the enclosing namespace and repair the directory even when a file
        // inside it is missing. The caller still verifies the file on the normal path.
        EnsurePrivateDirectory(directory, create: false);
        var attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new UnauthorizedAccessException("A private launcher file must be a regular file.");
        // Hold the file without delete sharing while validating and adjusting the ACL.
        // Opening with security rights also works if the owner lacks data-read access.
        const uint readControlAndWriteDac = 0x00060000;
        const uint shareReadAndWrite = 3, openExisting = 3, openReparsePoint = 0x00200000;
        using var handle = CreateFile(path, readControlAndWriteDac, shareReadAndWrite, IntPtr.Zero, openExisting,
            openReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new UnauthorizedAccessException("The private launcher file ACL cannot be opened.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
        const int fileStandardInfo = 1;
        if (!GetFileInformationByHandleEx(handle, fileStandardInfo, out var information, Marshal.SizeOf<StandardInfo>()) ||
            information.NumberOfLinks != 1 || information.DeletePending != 0 || information.Directory != 0 ||
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException("The private launcher file must have a single unlinked name.");
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        var file = new FileInfo(path);
        var acl = file.GetAccessControl();
        RequirePrivateOwner(acl, user, requireProtectedAcl);
        if (HasFullControl(acl, user, inheritable: false)) return;
        acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        file.SetAccessControl(acl);
    }

    private static void RequirePrivateOwner(FileSystemSecurity acl, SecurityIdentifier user, bool requireProtectedAcl)
    {
        if (!user.Equals(acl.GetOwner(typeof(SecurityIdentifier))) || requireProtectedAcl && !acl.AreAccessRulesProtected)
            throw new UnauthorizedAccessException("The launcher storage is not private to the current Windows account.");
        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow ||
                !(rule.IdentityReference.Equals(user) || rule.IdentityReference.Equals(Administrators) ||
                  rule.IdentityReference.Equals(SystemAccount)))
                throw new UnauthorizedAccessException("The launcher storage has a policy or unrelated access rule.");
        }
    }

    private static FileSystemAccessRule DirectoryRule(SecurityIdentifier sid) =>
        new(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow);

    private static bool HasFullControl(FileSystemSecurity acl, SecurityIdentifier user, bool inheritable) =>
        acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<FileSystemAccessRule>().Any(rule =>
            rule.IdentityReference.Equals(user) && (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl &&
            rule.PropagationFlags == PropagationFlags.None &&
            (!inheritable || rule.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit)));

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        internal long AllocationSize;
        internal long EndOfFile;
        internal uint NumberOfLinks;
        internal byte DeletePending;
        internal byte Directory;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass,
        out StandardInfo information, int bufferSize);
}
