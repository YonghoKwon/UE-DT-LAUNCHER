using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Security.AccessControl;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

public sealed record RuntimeIdentity(int Pid, string CreationId, string Executable, string Owner, string Session, bool Administrator);
public sealed record RuntimePayloadStart(int Pid, string? CreationId);

public static class RuntimeIdentities
{
    private const long LinuxX64Fstat = 5;

    public static RuntimeIdentity Current() => Read(Environment.ProcessId);

    internal static bool MatchesExecutable(string expected, string actual)
    {
        expected = Path.GetFullPath(expected);
        if (SafePath.FileSystemComparer.Equals(expected, actual)) return true;
        if (!OperatingSystem.IsWindows()) return false;

        // Windows may report the physical image path for a process started through SUBST.
        try
        {
            return WindowsPathLease.SameLocalFile(expected, actual);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public static string DirectoryOwner(string path)
    {
        var directory = new DirectoryInfo(Path.GetFullPath(path));
        while (!directory.Exists) directory = directory.Parent ?? throw new IOException("Installation owner unavailable.");
        if (directory.LinkTarget is not null) throw new UnauthorizedAccessException("Linked installation ownership is ambiguous.");
        if (OperatingSystem.IsWindows()) return directory.GetAccessControl().GetOwner(typeof(SecurityIdentifier))?.Value ?? throw new UnauthorizedAccessException("Installation owner unavailable.");
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) throw new PlatformNotSupportedException();
        var fd = open(directory.FullName, 0x10000 | 0x20000 | 0x80000);
        if (fd < 0) throw new UnauthorizedAccessException("Installation owner unavailable.");
        var buffer = Marshal.AllocHGlobal(256);
        // SYS_fstat keeps the Linux x64 stat layout without glibc's public fstat symbol.
        try { if (FstatSyscall(LinuxX64Fstat, fd, buffer) != 0) throw new IOException("Installation owner unavailable."); return unchecked((uint)Marshal.ReadInt32(buffer,28)).ToString(); }
        finally { Marshal.FreeHGlobal(buffer); _ = close(fd); }
    }
    public static RuntimeIdentity Read(int pid)
    {
        if (pid <= 0) throw new InvalidDataException("Invalid process identity.");
        if (OperatingSystem.IsWindows()) return ReadWindows(pid);
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var root = "/proc/" + pid;
        var fields = ReadLinuxStat(root);
        var uid = File.ReadLines(root + "/status").Single(line => line.StartsWith("Uid:", StringComparison.Ordinal)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[2];
        var image = File.ResolveLinkTarget(root + "/exe", true)?.FullName ?? throw new IOException("Process image unavailable.");
        return new(pid, LinuxCreationId(fields), Path.GetFullPath(image), uid, fields[3], uid == "0");
    }

    internal static RuntimePayloadStart CapturePayloadStart(int pid)
    {
        string? creationId = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var process = OpenProcess(0x1000, false, pid);
                if (!process.IsInvalid && GetProcessTimes(process, out var created, out _, out _, out _))
                    creationId = WindowsCreationId(created);
            }
            else if (OperatingSystem.IsLinux())
                creationId = LinuxCreationId(ReadLinuxStat("/proc/" + pid));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
        return new(pid, creationId);
    }

    private static string[] ReadLinuxStat(string root)
    {
        var stat = File.ReadAllText(root + "/stat");
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < 20) throw new InvalidDataException("Process identity unavailable.");
        return fields;
    }

    private static string LinuxCreationId(string[] fields) =>
        File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim() + ":" + fields[19];

    private static string WindowsCreationId(long created) => created.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public static bool StillMatches(RuntimeIdentity identity)
    {
        try { return Read(identity.Pid) == identity; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception) { return false; }
    }

    // A payload can replace its executable with exec() without changing its process lifetime.
    internal static bool HasSamePayloadStart(RuntimeIdentity identity) =>
        CapturePayloadStart(identity.Pid).CreationId is { } creationId && creationId == identity.CreationId;

    [SupportedOSPlatform("windows")]
    private static RuntimeIdentity ReadWindows(int pid)
    {
        using var process = OpenProcess(0x1000, false, pid);
        if (process.IsInvalid) throw new UnauthorizedAccessException("Cannot inspect process identity.");
        if (!GetProcessTimes(process, out var created, out _, out _, out _)) throw new IOException("Process creation identity unavailable.");
        var image = ReadWindowsImage(process);
        if (!ProcessIdToSessionId(pid, out var session)) throw new IOException("Process session unavailable.");
        if (!OpenProcessToken(process, 8, out var token)) throw new UnauthorizedAccessException("Cannot inspect process owner.");
        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            return new(pid, WindowsCreationId(created), image, identity.User!.Value, session.ToString(), IsEnabledAdministrator(token));
    }

    [SupportedOSPlatform("windows")]
    internal static string ReadWindowsImage(int pid)
    {
        using var process = OpenProcess(0x1000, false, pid);
        if (process.IsInvalid)
            throw new IOException("Process image unavailable.", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
        return ReadWindowsImage(process);
    }

    [SupportedOSPlatform("windows")]
    private static string ReadWindowsImage(SafeFileHandle process)
    {
        var image = new StringBuilder(32768);
        var size = image.Capacity;
        if (!QueryFullProcessImageName(process, 0, image, ref size))
            throw new IOException("Process image unavailable.", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
        return Path.GetFullPath(image.ToString());
    }
    [SupportedOSPlatform("windows")]
    private static bool IsEnabledAdministrator(SafeAccessTokenHandle token)
    {
        _ = GetTokenInformation(token, 2, IntPtr.Zero, 0, out var length);
        if (length is <= 0 or > 65536) throw new UnauthorizedAccessException("Token groups unavailable.");
        var buffer = Marshal.AllocHGlobal(length);
        try
        {
            if (!GetTokenInformation(token, 2, buffer, length, out _)) throw new UnauthorizedAccessException("Token groups unavailable.");
            var count = Marshal.ReadInt32(buffer);
            var offset = IntPtr.Size == 8 ? 8 : 4; var stride = IntPtr.Size == 8 ? 16 : 8;
            if (count < 0 || offset + count * stride > length) throw new InvalidDataException("Invalid token groups.");
            for (var i = 0; i < count; i++)
            {
                var entry = IntPtr.Add(buffer, offset + i * stride);
                var flags = Marshal.ReadInt32(entry, IntPtr.Size);
                if ((flags & 4) != 0 && (flags & 16) == 0 && new SecurityIdentifier(Marshal.ReadIntPtr(entry)).IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)) return true;
            }
            return false;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    [DllImport("kernel32.dll", SetLastError=true)] private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetProcessTimes(SafeFileHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageName(SafeFileHandle process, uint flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool ProcessIdToSessionId(int pid, out uint session);
    [DllImport("advapi32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool OpenProcessToken(SafeFileHandle process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int info, IntPtr buffer, int length, out int returned);
    [DllImport("libc", SetLastError=true)] private static extern int open(string path, int flags);
    [DllImport("libc", EntryPoint = "syscall", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern long FstatSyscall(long number, long fd, IntPtr buffer);
    [DllImport("libc")] private static extern int close(int fd);
}
