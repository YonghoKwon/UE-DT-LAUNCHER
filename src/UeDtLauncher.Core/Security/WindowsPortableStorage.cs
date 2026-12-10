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
    private static readonly SecurityIdentifier TrustedInstaller = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    private static readonly SecurityIdentifier CreatorOwner = new(WellKnownSidType.CreatorOwnerSid, null);
    internal const int UpdateWriteMask = (int)(FileSystemRights.Write | FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions |
        FileSystemRights.TakeOwnership) | 0x50000000; // GENERIC_WRITE | GENERIC_ALL

    internal static void ValidateUpdateDirectory(string path, string owner)
    {
        var current = new SecurityIdentifier(owner);
        SecurityIdentifier? actualOwner = null;
        LauncherUpdateWriteGrant[] grants = [];
        var problem = "폴더에 접근할 수 없거나 링크가 있습니다.";
        try
        {
            RuntimeDataPolicy.CheckLinks(path);
            var acl = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            actualOwner = acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            var descriptor = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
            grants = BlockingUpdateGrants(descriptor.DiscretionaryAcl, current)
                .Select(rule => new LauncherUpdateWriteGrant(AccountName(rule.SecurityIdentifier),
                    rule.SecurityIdentifier.Value, rule.AccessMask, rule.IsInherited,
                    (rule.AceFlags & AceFlags.InheritOnly) != 0)).ToArray();
            if (actualOwner is null || !TrustedUpdater(actualOwner, current))
            {
                problem = "폴더 소유자를 확인해 주세요.";
                throw new UnauthorizedAccessException("Untrusted directory owner.");
            }
            if (descriptor.DiscretionaryAcl is null)
            {
                problem = "모든 계정에 접근이 열려 있습니다.";
                throw new UnauthorizedAccessException("Untrusted write access.");
            }
            if (grants.Length > 0)
            {
                problem = "다른 계정에 쓰기 권한이 있습니다.";
                throw new UnauthorizedAccessException("Untrusted write access.");
            }

            const uint addFileAndSubdirectory = 0x6, shareAll = 7, openExisting = 3, openDirectoryWithoutFollowingLinks = 0x02200000;
            using var handle = CreateFile(path, addFileAndSubdirectory, shareAll, IntPtr.Zero, openExisting,
                openDirectoryWithoutFollowingLinks, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                problem = "현재 계정에 파일이나 폴더를 만들 권한이 부족합니다.";
                throw new UnauthorizedAccessException("Current account cannot write to the directory.");
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            var first = grants.FirstOrDefault();
            throw new LauncherUpdateDirectoryAccessException(new(path, AccountName(actualOwner), AccountName(current))
            {
                BlockingWriter = first?.Account,
                BlockingWriterSid = first?.Sid,
                BlockingWriterInherited = first?.Inherited == true
            }, error, new(path, AccountName(actualOwner), AccountName(current), problem, grants));
        }
    }

    internal static IEnumerable<QualifiedAce> BlockingUpdateGrants(RawAcl? acl, SecurityIdentifier current) =>
        (acl?.OfType<QualifiedAce>() ?? []).Where(rule =>
            rule.AceQualifier == AceQualifier.AccessAllowed && (rule.AccessMask & UpdateWriteMask) != 0 &&
            !TrustedUpdater(rule.SecurityIdentifier, current) && !CreatorOwner.Equals(rule.SecurityIdentifier) &&
            // An inherit-only ACE has no effect here. Its grant can still become effective
            // on a file or directory the updater creates before the next validation.
            ((rule.AceFlags & AceFlags.InheritOnly) == 0 ||
                (rule.AceFlags & (AceFlags.ObjectInherit | AceFlags.ContainerInherit)) != 0));

    internal static bool TrustedUpdater(SecurityIdentifier sid, SecurityIdentifier current) =>
        sid.Equals(current) || sid.Equals(Administrators) || sid.Equals(SystemAccount) || sid.Equals(TrustedInstaller);

    internal static FileStream OpenUpdateRegistration(string path)
    {
        if (Path.GetPathRoot(path) is not { Length: 3 } root)
            throw new UnauthorizedAccessException("Update verification requires a local NTFS registration.");
        var drive = new DriveInfo(root);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase) ||
            Path.GetRelativePath(root, path).Contains(':'))
            throw new UnauthorizedAccessException("Update verification requires a local NTFS registration.");

        RuntimeDataPolicy.CheckLinks(path);
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new UnauthorizedAccessException("Update verification requires a regular registration file.");
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException();
        var file = new FileInfo(path);
        var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!GetFileInformationByHandleEx(stream.SafeFileHandle, 1, out var information, Marshal.SizeOf<StandardInfo>()) ||
                information.Directory != 0 || information.DeletePending != 0 || information.NumberOfLinks != 1 ||
                (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new UnauthorizedAccessException("Update verification requires a regular registration with a single name.");

            ValidateUpdateRegistrationAcl(ReadDescriptor(
                file.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access)), user);

            // Child creation elsewhere in an ancestor does not permit replacing this
            // registration. Deleting or changing a containing directory's ACL can.
            const int ancestorMask = (int)(FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles |
                FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | FileSystemRights.WriteAttributes)
                | 0x50000000;
            for (var parent = file.Directory; parent is not null; parent = parent.Parent)
            {
                var parentAcl = ReadDescriptor(parent.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access));
                if (parentAcl.Owner is not { } parentOwner || !TrustedUpdater(parentOwner, user) ||
                    AllowsUntrustedChange(parentAcl, user, ancestorMask))
                    throw new UnauthorizedAccessException("A containing directory permits unauthorized registration replacement.");
            }
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static RawSecurityDescriptor ReadDescriptor(FileSystemSecurity acl) =>
        new(acl.GetSecurityDescriptorBinaryForm(), 0);

    internal static void ValidateUpdateRegistrationAcl(RawSecurityDescriptor acl, SecurityIdentifier user)
    {
        if (acl.Owner is not { } owner || !(owner.Equals(user) || owner.Equals(Administrators)) ||
            AllowsUntrustedChange(acl, user, UpdateWriteMask))
            throw new UnauthorizedAccessException("The registration owner or write permissions are unsafe.");
    }

    private static bool AllowsUntrustedChange(RawSecurityDescriptor descriptor, SecurityIdentifier user, int mask) =>
        descriptor.DiscretionaryAcl is not { } acl || acl.OfType<QualifiedAce>().Any(rule =>
            rule.AceQualifier == AceQualifier.AccessAllowed && (rule.AceFlags & AceFlags.InheritOnly) == 0 &&
            (rule.AccessMask & mask) != 0 && !TrustedUpdater(rule.SecurityIdentifier, user));

    internal static string AccountName(SecurityIdentifier? sid)
    {
        if (sid is null) return "확인할 수 없음";
        try { return sid.Translate(typeof(NTAccount)).Value; }
        catch (IdentityNotMappedException) { return sid.Value; }
    }

    internal static string LocalDataRoot()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new UnauthorizedAccessException("The current Windows account has no usable LocalAppData path.");
        return LauncherSlotPaths.Default(Path.Combine(path, "UE-DT Launcher"));
    }

    internal static void EnsurePrivateDirectory(string path, bool create = true)
    {
        if (create) LauncherSlotPaths.CheckWrite(path);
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
        LauncherSlotPaths.CheckWrite(path);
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

    internal static FileStream CreatePrivateLog(string path)
    {
        LauncherSlotPaths.CheckWrite(path);
        EnsurePrivateDirectory(Path.GetDirectoryName(path)!);
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new UnauthorizedAccessException();
        var acl = new FileSecurity();
        acl.SetOwner(user);
        acl.SetAccessRuleProtection(true, preserveInheritance: false);
        foreach (var sid in new[] { user, SystemAccount, Administrators })
            acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.Read,
            4096, FileOptions.None, acl);
    }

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
