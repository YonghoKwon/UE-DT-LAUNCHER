using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher
{
    // Shared by both Windows PowerShell 5.1 admin entry points.
    public static class WindowsLauncherFolderAcl
    {
        private const uint ReadControlAndWriteDac = 0x60000;
        private const uint ReadAttributes = 0x80;
        private const uint Traverse = 0x20;
        private const uint DaclInformation = 4;
        private const uint OwnerInformation = 1;
        private const ControlFlags DaclFlags = ControlFlags.DiscretionaryAclProtected |
            ControlFlags.DiscretionaryAclAutoInherited | ControlFlags.DiscretionaryAclAutoInheritRequired |
            ControlFlags.DiscretionaryAclDefaulted;
        private const int Modify = (int)(FileSystemRights.Modify | FileSystemRights.Synchronize);
        private const int Write = (int)(FileSystemRights.Write | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions |
            FileSystemRights.TakeOwnership) | 0x50000000;
        private static readonly SecurityIdentifier Administrators = new SecurityIdentifier("S-1-5-32-544");
        private static readonly SecurityIdentifier SystemAccount = new SecurityIdentifier("S-1-5-18");
        private static readonly SecurityIdentifier Users = new SecurityIdentifier("S-1-5-32-545");
        private static readonly SecurityIdentifier CreatorOwner = new SecurityIdentifier("S-1-3-0");
        private static readonly SecurityIdentifier TrustedInstaller =
            new SecurityIdentifier("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
        private static readonly string[] Executables = { "UeDtLauncher.exe", "UeDtLauncher.Developer.exe" };

        public static bool IsTrusted(SecurityIdentifier sid, SecurityIdentifier account)
        {
            return sid == account || sid == Administrators || sid == SystemAccount || sid == TrustedInstaller;
        }

        public static bool Apply(string folder, string runAsSid, bool prepare, bool confirm = false, long expiry = 0)
        {
            using (var identity = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new UnauthorizedAccessException("관리자 PowerShell이나 관리자 권한이 필요합니다.");

            CheckExpiry(expiry);
            var account = new SecurityIdentifier(runAsSid);
            var accountName = ResolveUser(account);
            var path = LocalFolder(folder);
            var parent = Path.GetDirectoryName(path);
            var handles = new List<SafeFileHandle>();
            var plans = new List<Plan>();
            try
            {
                PinAncestors(parent, handles);
                if (prepare && Missing(path))
                {
                    var acl = new DirectorySecurity();
                    acl.SetOwner(Administrators);
                    acl.SetAccessRuleProtection(true, false);
                    foreach (var sid in new[] { account, Administrators, SystemAccount, Users })
                    {
                        var rights = sid == account ? FileSystemRights.Modify :
                            sid == Users ? FileSystemRights.ReadAndExecute : FileSystemRights.FullControl;
                        acl.AddAccessRule(new FileSystemAccessRule(sid, rights,
                            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                            PropagationFlags.None, AccessControlType.Allow));
                    }
                    CreateNewDirectory(path, acl);
                    return true;
                }

                Add(path, true, account, handles, plans);
                var hasLauncher = false;
                foreach (var exe in Executables)
                {
                    var candidate = Path.Combine(path, exe);
                    if (Missing(candidate)) continue;
                    Add(candidate, false, account, handles, plans);
                    var version = FileVersionInfo.GetVersionInfo(candidate);
                    hasLauncher |= version.ProductName == "UE-DT Launcher" && version.CompanyName == "UE-DT" &&
                        version.OriginalFilename == Path.ChangeExtension(exe, ".dll");
                }
                if (!prepare && !hasLauncher) throw new IOException("런처 실행 파일이 있는 설치 폴더가 필요합니다.");
                if (confirm && !HasActiveLauncher(path, account))
                    throw new UnauthorizedAccessException("이 폴더를 사용하는 실행 계정을 확인할 수 없습니다.");
                AddTree(Path.Combine(path, "launcher-versions"), account, handles, plans);
                AddTree(Path.Combine(path, "launcher-update-state"), account, handles, plans);
                var staging = Path.Combine(path, "staging");
                if (!Missing(staging))
                {
                    Add(staging, true, account, handles, plans);
                    AddTree(Path.Combine(staging, "launcher"), account, handles, plans);
                }

                CheckExpiry(expiry);
                if (confirm && MessageBox(IntPtr.Zero, "다음 런처의 업데이트 폴더 권한을 수정하시겠습니까?\n\n" +
                    path + "\n" + accountName + "\n" + account.Value,
                    "런처 업데이트 폴더 권한", 0x10124) != 6) return false;
                if (confirm && !HasActiveLauncher(path, account))
                    throw new UnauthorizedAccessException("런처 실행이 끝났습니다. 런처를 다시 열어 주세요.");
                ApplyPlans(plans, expiry);
                return true;
            }
            finally
            {
                for (var i = handles.Count - 1; i >= 0; i--) handles[i].Dispose();
            }
        }

        private static void CheckExpiry(long expiry)
        {
            if (expiry != 0 && DateTime.UtcNow.Ticks >= expiry)
                throw new TimeoutException("관리자 확인 시간이 지났습니다.");
        }

        private static string ResolveUser(SecurityIdentifier account)
        {
            var sid = new byte[account.BinaryLength];
            account.GetBinaryForm(sid, 0);
            uint nameLength = 0, domainLength = 0, kind;
            if (LookupAccountSid(null, sid, null, ref nameLength, null, ref domainLength, out kind) ||
                Marshal.GetLastWin32Error() != 122 || nameLength == 0)
                throw new ArgumentException("실행할 사용자 계정을 확인할 수 없습니다.");
            var name = new StringBuilder((int)nameLength);
            var domain = new StringBuilder((int)domainLength);
            if (!LookupAccountSid(null, sid, name, ref nameLength, domain, ref domainLength, out kind) || kind != 1)
                throw new ArgumentException("실행할 사용자 계정을 확인할 수 없습니다.");
            return domain.Length == 0 ? name.ToString() : domain + "\\" + name;
        }

        private static bool HasActiveLauncher(string root, SecurityIdentifier account)
        {
            int session;
            using (var current = Process.GetCurrentProcess()) session = current.SessionId;
            foreach (var exe in Executables)
            {
                var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
                try
                {
                    foreach (var process in processes)
                    {
                        int candidateSession;
                        if (!ProcessIdToSessionId(process.Id, out candidateSession) || candidateSession != session) continue;
                        using (var handle = OpenProcess(0x1000, false, process.Id))
                        {
                            if (handle.IsInvalid) continue;
                            var image = new StringBuilder(32768);
                            var length = image.Capacity;
                            if (!QueryFullProcessImageName(handle, 0, image, ref length)) continue;
                            var folder = Path.GetDirectoryName(image.ToString());
                            var versions = Path.GetDirectoryName(folder);
                            var inRoot = string.Equals(folder, root, StringComparison.OrdinalIgnoreCase);
                            var inSlot = string.Equals(versions, Path.Combine(root, "launcher-versions"), StringComparison.OrdinalIgnoreCase) &&
                                Regex.IsMatch(Path.GetFileName(folder), @"\A[0-9]+\.[0-9]+\.[0-9]+-[0-9a-f]{64}\z");
                            SafeFileHandle token;
                            if (!(inRoot || inSlot) || !OpenProcessToken(handle, 8, out token)) continue;
                            using (token)
                            using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
                                if (identity.User == account) return true;
                        }
                    }
                }
                finally { foreach (var process in processes) process.Dispose(); }
            }
            return false;
        }

        private static string LocalFolder(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length < 4 || value[1] != ':' ||
                value[2] != '\\' || value.IndexOf(':', 2) >= 0 || value.IndexOf('/') >= 0)
                throw new ArgumentException("드라이브 문자가 있는 로컬 폴더의 전체 경로를 지정해 주세요.");
            var path = Path.GetFullPath(value).TrimEnd('\\');
            if (!string.Equals(path, value.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) || path.Length < 4)
                throw new ArgumentException("드라이브 바로 아래 또는 그 하위의 폴더를 지정해 주세요.");
            var drive = new DriveInfo(Path.GetPathRoot(path));
            if (drive.DriveType != DriveType.Fixed || !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                throw new IOException("로컬 NTFS 드라이브가 필요합니다.");
            return path;
        }

        private static bool Missing(string path)
        {
            try { File.GetAttributes(path); }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            return false;
        }

        private static void CreateNewDirectory(string path, DirectorySecurity acl)
        {
            // CreateDirectoryW fails if the path already exists. The DACL is applied
            // by the kernel at creation, before another process can open the folder.
            var bytes = acl.GetSecurityDescriptorBinaryForm();
            var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var attributes = new SecurityAttributes
                {
                    Length = Marshal.SizeOf(typeof(SecurityAttributes)),
                    Descriptor = pin.AddrOfPinnedObject()
                };
                if (!CreateDirectory(path, ref attributes)) throw LastError();
            }
            finally { pin.Free(); }
        }

        private static void PinAncestors(string path, List<SafeFileHandle> handles)
        {
            var ancestors = new Stack<string>();
            for (var ancestor = path; ancestor != null; ancestor = Path.GetDirectoryName(ancestor))
                ancestors.Push(ancestor);
            foreach (var ancestor in ancestors)
                handles.Add(Open(ancestor, true, ReadAttributes | Traverse));
        }

        private static void AddTree(string path, SecurityIdentifier account, List<SafeFileHandle> handles, List<Plan> plans)
        {
            if (Missing(path)) return;
            Add(path, true, account, handles, plans);
            var pending = new Stack<string>();
            pending.Push(path);
            while (pending.Count != 0)
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    var directory = (File.GetAttributes(child) & FileAttributes.Directory) != 0;
                    Add(child, directory, account, handles, plans);
                    if (directory) pending.Push(child);
                }
            }
        }

        private static void Add(string path, bool directory, SecurityIdentifier account,
            List<SafeFileHandle> handles, List<Plan> plans)
        {
            if (plans.Count >= 8192) throw new IOException("업데이트 폴더에 항목이 너무 많습니다.");
            // A running launcher can hold its working directory without delete sharing.
            // File ACLs require no data access, even while an update lock is held.
            var handle = Open(path, directory, ReadControlAndWriteDac | ReadAttributes |
                (directory ? Traverse : 0));
            handles.Add(handle);
            var old = Descriptor(handle);
            if (!IsTrusted(old.Owner, account) || old.DiscretionaryAcl == null)
                throw new UnauthorizedAccessException("신뢰할 수 있는 소유자와 기존 권한이 필요합니다. " + path);

            var acl = new RawAcl(old.DiscretionaryAcl.Revision, old.DiscretionaryAcl.Count + 3);
            var distinct = new HashSet<GenericAce>();
            foreach (GenericAce entry in old.DiscretionaryAcl)
            {
                var rule = entry.Copy() as CommonAce;
                if (rule == null || rule.IsCallback ||
                    (rule.AceQualifier != AceQualifier.AccessAllowed && rule.AceQualifier != AceQualifier.AccessDenied))
                    throw new IOException("자동으로 수정할 수 없는 권한 항목이 있습니다. " + path);

                rule.AceFlags &= ~AceFlags.Inherited;
                if (rule.AceQualifier == AceQualifier.AccessDenied &&
                    (SpecificMask(rule.AccessMask) & (Modify | (int)FileSystemRights.ChangePermissions)) != 0)
                    throw new UnauthorizedAccessException("별도의 거부 권한을 관리자에게 확인해 주세요. " + path);
                if (rule.AceQualifier == AceQualifier.AccessAllowed &&
                    (!IsTrusted(rule.SecurityIdentifier, account) || rule.SecurityIdentifier == CreatorOwner))
                    rule.AccessMask = SpecificMask(rule.AccessMask) & ~Write;
                // Explicit and inherited copies can become identical when inheritance
                // is disabled. NTFS can coalesce them, so plan a single copy.
                if (rule.AccessMask != 0 && distinct.Add(rule)) acl.InsertAce(acl.Count, rule);
            }
            var inheritance = directory ? AceFlags.ContainerInherit | AceFlags.ObjectInherit : AceFlags.None;
            foreach (var sid in new[] { account, Administrators, SystemAccount })
            {
                var grant = new CommonAce(inheritance, AceQualifier.AccessAllowed,
                    sid == account ? Modify : (int)FileSystemRights.FullControl, sid, false, null);
                if (distinct.Add(grant)) acl.InsertAce(acl.Count, grant);
            }
            plans.Add(new Plan { Handle = handle, Original = old, Replacement = acl });
        }

        private static int SpecificMask(int mask)
        {
            const int genericRead = unchecked((int)0x80000000), genericWrite = 0x40000000,
                genericExecute = 0x20000000, genericAll = 0x10000000;
            if ((mask & genericRead) != 0) mask |= (int)(FileSystemRights.Read | FileSystemRights.Synchronize);
            if ((mask & genericWrite) != 0) mask |= (int)(FileSystemRights.Write | FileSystemRights.ReadPermissions | FileSystemRights.Synchronize);
            if ((mask & genericExecute) != 0) mask |= (int)(FileSystemRights.ReadPermissions | FileSystemRights.ReadAttributes |
                FileSystemRights.ExecuteFile | FileSystemRights.Synchronize);
            if ((mask & genericAll) != 0) mask |= (int)FileSystemRights.FullControl;
            return mask & 0x0FFFFFFF;
        }

        private static void ApplyPlans(List<Plan> plans, long expiry)
        {
            var written = 0;
            try
            {
                foreach (var plan in plans)
                {
                    CheckExpiry(expiry);
                    SetDacl(plan.Handle, plan.Replacement, plan.Original.ControlFlags | ControlFlags.DiscretionaryAclProtected);
                    written++;
                    var actual = Descriptor(plan.Handle);
                    if (actual.Owner != plan.Original.Owner ||
                        (actual.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0 ||
                        !EqualAcl(actual.DiscretionaryAcl, plan.Replacement))
                        throw new IOException("수정 후 권한을 확인할 수 없습니다.");
                }
                CheckExpiry(expiry);
            }
            catch
            {
                var restored = true;
                for (var i = written - 1; i >= 0; i--)
                {
                    var plan = plans[i];
                    try
                    {
                        SetDacl(plan.Handle, plan.Original.DiscretionaryAcl, plan.Original.ControlFlags);
                        var actual = Descriptor(plan.Handle);
                        restored &= (actual.ControlFlags & DaclFlags) == (plan.Original.ControlFlags & DaclFlags)
                            && EqualAcl(actual.DiscretionaryAcl, plan.Original.DiscretionaryAcl);
                    }
                    catch (Win32Exception) { restored = false; }
                }
                if (!restored) throw new IOException("일부 권한을 되돌리지 못했습니다. 관리자가 권한을 확인해 주세요.");
                throw;
            }
        }

        private static bool EqualAcl(RawAcl first, RawAcl second)
        {
            if (first == null || first.Count != second.Count) return false;
            for (var i = 0; i < first.Count; i++)
                if (!first[i].Equals(second[i])) return false;
            return true;
        }

        private static SafeFileHandle Open(string path, bool directory, uint access)
        {
            const uint backupAndOpenReparsePoint = 0x02200000;
            var handle = CreateFile(path, access, 3, IntPtr.Zero, 3, backupAndOpenReparsePoint, IntPtr.Zero);
            try
            {
                if (handle.IsInvalid) throw LastError();
                FileInformation info;
                if (!GetFileInformationByHandle(handle, out info)) throw LastError();
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    ((info.Attributes & FileAttributes.Directory) != 0) != directory ||
                    (!directory && info.NumberOfLinks != 1))
                    throw new IOException("링크 또는 예상과 다른 항목이 있습니다. " + path);
                var physical = new StringBuilder(32768);
                var length = GetFinalPathNameByHandle(handle, physical, (uint)physical.Capacity, 0);
                if (length == 0 || length >= physical.Capacity ||
                    !string.Equals(physical.ToString().TrimEnd('\\'), @"\\?\" + path.TrimEnd('\\'),
                        StringComparison.OrdinalIgnoreCase))
                    throw new IOException("실제 경로가 다릅니다. " + path);
                return handle;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        private static RawSecurityDescriptor Descriptor(SafeFileHandle handle)
        {
            IntPtr owner, acl, group, sacl, descriptor;
            var result = GetSecurityInfo(handle, 1, OwnerInformation | DaclInformation,
                out owner, out group, out acl, out sacl, out descriptor);
            if (result != 0) throw new Win32Exception((int)result);
            try
            {
                var bytes = new byte[GetSecurityDescriptorLength(descriptor)];
                Marshal.Copy(descriptor, bytes, 0, bytes.Length);
                return new RawSecurityDescriptor(bytes, 0);
            }
            finally { LocalFree(descriptor); }
        }

        private static void SetDacl(SafeFileHandle handle, RawAcl acl, ControlFlags control)
        {
            var flags = ControlFlags.DiscretionaryAclPresent | (control & DaclFlags);
            if ((control & ControlFlags.DiscretionaryAclAutoInherited) != 0)
                flags |= ControlFlags.DiscretionaryAclAutoInheritRequired;
            var descriptor = new RawSecurityDescriptor(flags, null, null, null, acl);
            var bytes = new byte[descriptor.BinaryLength];
            descriptor.GetBinaryForm(bytes, 0);
            const uint protectedDacl = 0x80000000, unprotectedDacl = 0x20000000;
            // Set only this bound filesystem object's DACL. The Win32 ACL helper
            // can propagate inheritable entries to unapproved children.
            var protection = (flags & ControlFlags.DiscretionaryAclProtected) != 0 ? protectedDacl : unprotectedDacl;
            var result = NtSetSecurityObject(handle, DaclInformation | protection, bytes);
            if (result != 0) throw new Win32Exception((int)RtlNtStatusToDosError(result));
        }

        private static Win32Exception LastError() { return new Win32Exception(Marshal.GetLastWin32Error()); }

        private sealed class Plan
        {
            internal SafeFileHandle Handle;
            internal RawSecurityDescriptor Original;
            internal RawAcl Replacement;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SecurityAttributes
        {
            internal int Length;
            internal IntPtr Descriptor;
            internal int InheritHandle;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FileInformation
        {
            internal FileAttributes Attributes;
            internal System.Runtime.InteropServices.ComTypes.FILETIME Creation, LastAccess, LastWrite;
            internal uint Volume, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
        }

        [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CreateDirectory(string path, ref SecurityAttributes attributes);
        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
            uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
        [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);
        [DllImport("advapi32.dll")]
        private static extern uint GetSecurityInfo(SafeFileHandle file, int type, uint information, out IntPtr owner,
            out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr descriptor);
        [DllImport("ntdll.dll")]
        private static extern int NtSetSecurityObject(SafeFileHandle file, uint information, byte[] descriptor);
        [DllImport("ntdll.dll")]
        private static extern uint RtlNtStatusToDosError(int status);
        [DllImport("advapi32.dll")]
        private static extern int GetSecurityDescriptorLength(IntPtr descriptor);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);
        [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
        private static extern int MessageBox(IntPtr window, string text, string title, uint flags);
        [DllImport("kernel32.dll")]
        private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int process);
        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ProcessIdToSessionId(int processId, out int sessionId);
        [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryFullProcessImageName(SafeFileHandle process, uint flags, StringBuilder path, ref int size);
        [DllImport("advapi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool OpenProcessToken(SafeFileHandle process, uint access, out SafeFileHandle token);
        [DllImport("advapi32.dll", EntryPoint = "LookupAccountSidW", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool LookupAccountSid(string system, byte[] sid, StringBuilder name, ref uint nameLength,
            StringBuilder domain, ref uint domainLength, out uint kind);
    }
}
