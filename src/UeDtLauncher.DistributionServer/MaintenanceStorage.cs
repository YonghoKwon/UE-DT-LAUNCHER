using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher.Distribution;

internal static class MaintenanceStorage
{
    private const long LinuxX64Fstat = 5;

    internal static void PrivateDirectory(string path)
    {
        var existed=Directory.Exists(path);Directory.CreateDirectory(path);
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked maintenance directory.");
        if(OperatingSystem.IsWindows())
        {
            var directory=new DirectoryInfo(path);var me=WindowsIdentity.GetCurrent().User!;
            if(!existed)
            {
                var acl=new DirectorySecurity();acl.SetOwner(me);acl.SetAccessRuleProtection(true,false);
                foreach(var sid in new[]{me,new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null)})
                    acl.AddAccessRule(new FileSystemAccessRule(sid,FileSystemRights.FullControl,InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
                directory.SetAccessControl(acl);
            }
            var current=directory.GetAccessControl();
            if(!current.AreAccessRulesProtected || current.GetOwner(typeof(SecurityIdentifier))?.Value!=me.Value)throw new UnauthorizedAccessException("Unsafe maintenance owner/inheritance.");
            foreach(FileSystemAccessRule rule in current.GetAccessRules(true,true,typeof(SecurityIdentifier)))
                if(rule.AccessControlType!=AccessControlType.Allow || ((SecurityIdentifier)rule.IdentityReference).Value is var id && id!=me.Value && id!="S-1-5-18" && id!="S-1-5-32-544")
                    throw new UnauthorizedAccessException("Unsafe maintenance ACL.");
        }
        else if(OperatingSystem.IsLinux())
        {
            if(!existed)File.SetUnixFileMode(path,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            if(RuntimeIdentities.DirectoryOwner(path)!=RuntimeIdentities.Current().Owner || (File.GetUnixFileMode(path)&(UnixFileMode.GroupWrite|UnixFileMode.OtherWrite|UnixFileMode.GroupRead|UnixFileMode.OtherRead|UnixFileMode.GroupExecute|UnixFileMode.OtherExecute))!=0)
                throw new UnauthorizedAccessException("Unsafe maintenance mode/owner.");
        }
        else throw new PlatformNotSupportedException();
    }
    internal static string DirectoryIdentity(string path)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked directory identity.");
        if(OperatingSystem.IsWindows())
        {
            using var handle=CreateFile(path,0x80,7,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
            if(handle.IsInvalid || !GetFileInformationByHandle(handle,out var info))throw new IOException("Directory identity unavailable.");
            return "win:"+info.Volume+":"+info.IndexHigh+":"+info.IndexLow;
        }
        if(!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture!=Architecture.X64)throw new PlatformNotSupportedException();
        var fd=open(path,0x200000|0x20000|0x80000);if(fd<0)throw new IOException("Directory identity unavailable.");
        var stat=Marshal.AllocHGlobal(256);
        // SYS_fstat uses the same Linux x64 stat layout without glibc's public fstat symbol.
        try{if(FstatSyscall(LinuxX64Fstat,fd,stat)!=0)throw new IOException("Directory identity unavailable.");return "linux:"+Marshal.ReadInt64(stat,0)+":"+Marshal.ReadInt64(stat,8);}
        finally{Marshal.FreeHGlobal(stat);close(fd);}
    }
    internal static long UnlinkedFileLength(string path)
    {
        using var handle = CreateFile(path, 0x80, 7, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero); // OPEN_REPARSE_POINT
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
        {
            if (Marshal.GetLastPInvokeError() is 2 or 3) return 0;
            throw new IOException("Storage usage file metadata is unavailable.");
        }
        return info.Links == 1 && (info.Attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0
            ? checked((long)((ulong)info.SizeHigh << 32 | info.SizeLow)) : 0;
    }

    internal static SafeFileHandle? OpenUsageDirectory(string path)
    {
        // Keep the directory name stable across enumeration and descendant opens.
        var handle = CreateFile(path, 0x80, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info))
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            if (error is 2 or 3 or 267) return null;
            throw new IOException("Storage usage directory metadata is unavailable.");
        }
        if ((info.Attributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) == (uint)FileAttributes.Directory)
            return handle;
        handle.Dispose();
        return null;
    }

    internal static string RegularFileIdentity(FileStream stream)
    {
        if (OperatingSystem.IsLinux())
        {
            var identity = LinuxFileAccess.Inspect(stream.SafeFileHandle);
            if ((identity.Mode & 0xf000) != 0x8000) throw new IOException("Expected a regular file.");
            return $"linux:{identity.Device}:{identity.Inode}";
        }
        if (OperatingSystem.IsWindows() && GetFileInformationByHandle(stream.SafeFileHandle, out var info) &&
            ((FileAttributes)info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0)
            return $"win:{info.Volume}:{info.IndexHigh}:{info.IndexLow}";
        throw new IOException("Regular file identity is unavailable.");
    }
    [StructLayout(LayoutKind.Sequential)]private struct FileInfoNative{public uint Attributes,CreationLow,CreationHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;}
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoNative info);
    [DllImport("libc",SetLastError=true)]private static extern int open(string path,int flags);
    [DllImport("libc", EntryPoint = "syscall", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern long FstatSyscall(long number, long fd, IntPtr buffer);
    [DllImport("libc")]private static extern int close(int fd);
}
