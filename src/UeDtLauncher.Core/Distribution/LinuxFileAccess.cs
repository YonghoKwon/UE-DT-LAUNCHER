using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

[SupportedOSPlatform("linux")]
public static class LinuxFileAccess
{
    public readonly record struct Identity(ulong Device, ulong Inode, uint Uid, uint Gid, uint Mode);
    internal readonly record struct Snapshot(Identity Identity, ulong Links, long Size, long ModifiedSeconds,
        long ModifiedNanoseconds, long ChangedSeconds, long ChangedNanoseconds);
    public sealed record Metadata(Identity File, byte[]? PosixAcl, byte[]? SecurityLabel)
    {
        public bool HasSameAccess(Metadata other) => File.Uid == other.File.Uid && File.Gid == other.File.Gid &&
            File.Mode == other.File.Mode && SameAttribute(PosixAcl, other.PosixAcl) && SameAttribute(SecurityLabel, other.SecurityLabel);
    }

    private const uint TypeMask = 0xf000, RegularFile = 0x8000;
    private const long LinuxX64Fstat = 5;
    private const string AccessAcl = "system.posix_acl_access", DefaultAcl = "system.posix_acl_default",
        SelinuxLabel = "security.selinux";

    public static FileStream OpenRegularRead(string path) => OpenRegular(path, write: false);

    internal static FileStream OpenRegular(string path, bool write, bool singleLink = false)
    {
        // O_NOFOLLOW | O_CLOEXEC | O_NONBLOCK keeps links and FIFOs out of the validation path.
        var handle = new SafeFileHandle((IntPtr)open(path, 0x20000 | 0x80000 | 0x800 | (write ? 2 : 0)), ownsHandle: true);
        try
        {
            if (handle.IsInvalid) throw NativeError();
            var (file, links) = InspectWithLinks(handle);
            if ((file.Mode & TypeMask) != RegularFile || singleLink && links != 1)
                throw new IOException("Expected a regular file with no writable hard links.");
            return new FileStream(handle, write ? FileAccess.ReadWrite : FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    public static Identity Inspect(SafeFileHandle handle) => InspectSnapshot(handle).Identity;

    internal static (Identity File, ulong Links) InspectWithLinks(SafeFileHandle handle)
    {
        var stamp = InspectSnapshot(handle);
        return (stamp.Identity, stamp.Links);
    }

    internal static Snapshot InspectSnapshot(SafeFileHandle handle)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64) throw new PlatformNotSupportedException("Linux file metadata requires x64.");
        // Linux x86-64 struct stat. Use an oversized buffer, as in the credential reader.
        var data = Marshal.AllocHGlobal(256);
        try
        {
            // SYS_fstat keeps the Linux x64 stat layout on glibc 2.28, which has no public fstat symbol.
            if (FstatSyscall(LinuxX64Fstat, handle, data) != 0) throw NativeError();
            var identity = new Identity(unchecked((ulong)Marshal.ReadInt64(data, 0)), unchecked((ulong)Marshal.ReadInt64(data, 8)),
                unchecked((uint)Marshal.ReadInt32(data, 28)), unchecked((uint)Marshal.ReadInt32(data, 32)), unchecked((uint)Marshal.ReadInt32(data, 24)));
            return new(identity, unchecked((ulong)Marshal.ReadInt64(data, 16)), Marshal.ReadInt64(data, 48),
                Marshal.ReadInt64(data, 88), Marshal.ReadInt64(data, 96), Marshal.ReadInt64(data, 104), Marshal.ReadInt64(data, 112));
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    internal static ulong DirectoryDevice(string path)
        => InspectDirectory(path).Device;

    internal static Identity InspectDirectory(string path)
    {
        using var handle = OpenDirectory(path);
        return Inspect(handle);
    }

    internal static SafeFileHandle OpenDirectory(string path)
        => OpenDirectoryHandle((IntPtr)open(path, DirectoryOpenFlags));

    internal static SafeFileHandle OpenDirectory(SafeFileHandle parent, string name)
        => OpenDirectoryHandle((IntPtr)openat(parent, name, DirectoryOpenFlags));

    // O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC
    private const int DirectoryOpenFlags = 0x10000 | 0x20000 | 0x80000;

    private static SafeFileHandle OpenDirectoryHandle(IntPtr descriptor)
    {
        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        if (!handle.IsInvalid) return handle;
        handle.Dispose();
        throw NativeError();
    }

    internal static bool CanWriteDirectory(string path) => access(path, 3) == 0; // W_OK | X_OK
    internal static uint EffectiveUserId => geteuid();

    internal static void CreatePrivateDirectory(string path, bool exactMode = false)
    {
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var missing = new Stack<string>();
        for (var directory = Path.GetFullPath(path); !Directory.Exists(directory);
             directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException(path))
            missing.Push(directory);
        while (missing.TryPop(out var directory))
        {
            if (!exactMode)
            {
                Directory.CreateDirectory(directory, ownerOnly);
                continue;
            }
            using var parent = OpenDirectory(Path.GetDirectoryName(directory)!);
            var name = Path.GetFileName(directory);
            if (mkdirat(parent, name, (uint)ownerOnly) != 0)
            {
                if (Marshal.GetLastPInvokeError() != 17) throw NativeError(); // EEXIST
                using var existing = OpenDirectory(parent, name);
                continue;
            }
            // O_PATH opens the newly-created directory even under a mask that removes owner access.
            using var created = new SafeFileHandle((IntPtr)openat(parent, name, DirectoryOpenFlags | 0x200000), ownsHandle: true);
            if (created.IsInvalid) throw NativeError();
            var info = Inspect(created);
            if (info.Uid != EffectiveUserId) throw new UnauthorizedAccessException("New directory owner changed.");
            if ((info.Mode & 0xfff) != (uint)ownerOnly &&
                chmod(DirectoryHandlePath(created), (uint)ownerOnly) != 0)
                throw NativeError();
        }
    }

    internal static void CreateDirectory(SafeFileHandle parent, string name, uint mode)
    {
        if (mkdirat(parent, name, mode) != 0) throw NativeError();
    }

    internal static void SetMode(SafeFileHandle handle, uint mode)
    {
        if (fchmod(handle, mode & 0xfff) != 0) throw NativeError();
    }

    internal static FileStream CreateEmptyUninstallLock(SafeFileHandle directory, string name)
    {
        var handle = new SafeFileHandle((IntPtr)openat(directory, name, 0x80000 | 0x20000 | 0xc0 | 2, 0x180),
            ownsHandle: true); // O_CLOEXEC | O_NOFOLLOW | O_CREAT | O_EXCL | O_RDWR, 0600
        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw NativeError();
        }
        return new FileStream(handle, FileAccess.ReadWrite);
    }

    internal static void SetDirectoryInheritance(SafeFileHandle work, SafeFileHandle destination)
    {
        const uint privateMode = 0x1c0, setgid = 0x400, unchangedOwner = uint.MaxValue;
        var source = Inspect(destination);
        var mode = privateMode | (source.Mode & setgid);
        if ((source.Mode & setgid) != 0 && Inspect(work).Gid != source.Gid &&
            fchown(work, unchangedOwner, source.Gid) != 0)
            throw NativeError();
        if (fchmod(work, mode) != 0) throw NativeError();
        MatchAttribute(work, DefaultAcl, ReadAttribute(destination, DefaultAcl));
        if ((Inspect(work).Mode & 0xfff) != mode) throw NativeError();
    }

    internal static void MoveNoReplace(SafeFileHandle source, string name, SafeFileHandle destination, string newName)
    {
        if (renameat2(source, name, destination, newName, 1) != 0) // RENAME_NOREPLACE
            throw new IOException("설치 파일을 옮기지 못했습니다. 기존 파일은 보존했습니다.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    internal static void ExchangeEntries(SafeFileHandle source, string first, SafeFileHandle destination, string second)
    {
        if (renameat2(source, first, destination, second, 2) != 0) // RENAME_EXCHANGE
            throw new IOException("런처 설정 파일을 원자적으로 교체할 수 없습니다.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    internal static string DirectoryHandlePath(SafeFileHandle directory) =>
        $"/proc/self/fd/{directory.DangerousGetHandle().ToInt64()}";

    internal static string MountId(SafeFileHandle directory) =>
        File.ReadLines($"/proc/self/fdinfo/{directory.DangerousGetHandle().ToInt64()}")
            .FirstOrDefault(line => line.StartsWith("mnt_id:", StringComparison.Ordinal))
        ?? throw new IOException("폴더의 마운트 정보를 확인할 수 없습니다.");

    internal static void UnlinkVerifiedFile(SafeFileHandle directory, string name, FileStream verified)
    {
        if (name != Path.GetFileName(name)) throw new ArgumentException("Expected a single file name.", nameof(name));
        using var current = OpenRegularRead(Path.Combine(DirectoryHandlePath(directory), name));
        var expected = InspectWithLinks(verified.SafeFileHandle);
        if (expected.Links != 1 || expected != InspectWithLinks(current.SafeFileHandle))
            throw new IOException("정리할 파일이 바뀌었습니다. 파일을 보존했습니다.");
        if (unlinkat(directory, name, 0) != 0) throw NativeError();
    }

    internal static string AccountHome()
    {
        var buffer = Marshal.AllocHGlobal(64 * 1024);
        try
        {
            if (getpwuid_r(EffectiveUserId, out var account, buffer, 64 * 1024, out var result) != 0 || result == IntPtr.Zero ||
                Marshal.PtrToStringUTF8(account.Home) is not { } home || !Path.IsPathFullyQualified(home))
                throw new IOException("실행 계정의 홈 경로를 확인할 수 없습니다.");
            return home;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Account
    {
        public IntPtr Name, Password;
        public uint Uid, Gid;
        public IntPtr Gecos, Home, Shell;
    }

    internal static SafeFileHandle? OpenDirectoryForIdentity(string path, SafeFileHandle? parent = null)
    {
        const int pathDirectory = 0x200000 | 0x10000 | 0x80000; // O_PATH | O_DIRECTORY | O_CLOEXEC
        var fd = parent is null ? open(path, pathDirectory) : openat(parent, path, pathDirectory);
        if (fd >= 0) return new((IntPtr)fd, ownsHandle: true);
        if (Marshal.GetLastPInvokeError() is 2 or 20) return null; // Missing or not a directory.
        throw NativeError();
    }

    internal static Identity? InspectPathIdentity(string path)
    {
        // O_PATH follows the reference without reading it, even for a named pipe.
        using var handle = new SafeFileHandle((IntPtr)open(path, 0x200000 | 0x80000), ownsHandle: true);
        if (!handle.IsInvalid) return Inspect(handle);
        if (Marshal.GetLastPInvokeError() is 2 or 20 or 36) return null;
        throw NativeError();
    }

    internal static string ResolveRealPath(string path)
    {
        var buffer = realpath(path, IntPtr.Zero);
        if (buffer == IntPtr.Zero)
            throw new IOException("런처 설정의 실제 경로를 확인할 수 없습니다.", new Win32Exception(Marshal.GetLastPInvokeError()));
        try { return Marshal.PtrToStringUTF8(buffer)!; }
        finally { free(buffer); }
    }

    internal static void LockConfiguration(SafeFileHandle handle, bool exclusive)
    {
        if (!TryLockConfiguration(handle, exclusive))
            throw new IOException("런처 설정을 다른 작업에서 사용 중입니다. 작업이 끝난 뒤 다시 시도해 주세요.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    internal static bool TryLockConfiguration(SafeFileHandle handle, bool exclusive)
    {
        if (flock(handle, (exclusive ? 2 : 1) | 4) == 0) return true; // LOCK_EX/LOCK_SH | LOCK_NB
        if (Marshal.GetLastPInvokeError() == 11) return false; // EWOULDBLOCK
        throw NativeError();
    }

    public static Metadata ReadMetadata(SafeFileHandle handle) => new(Inspect(handle), ReadAttribute(handle, AccessAcl), ReadAttribute(handle, SelinuxLabel));

    public static void PreserveAccess(SafeFileHandle target, Metadata source)
    {
        var current = Inspect(target);
        if ((current.Uid != source.File.Uid || current.Gid != source.File.Gid) && fchown(target, source.File.Uid, source.File.Gid) != 0)
            throw NativeError();
        if (fchmod(target, source.File.Mode & 0xfff) != 0) throw NativeError();
        MatchAttribute(target, AccessAcl, source.PosixAcl);
        MatchAttribute(target, SelinuxLabel, source.SecurityLabel);
        if (!source.HasSameAccess(ReadMetadata(target))) throw new IOException("Could not preserve Linux file ownership or access metadata.");
    }

    private static byte[]? ReadAttribute(SafeFileHandle handle, string name)
    {
        var length = fgetxattr(handle, name, null, 0);
        if (length == -1 && Marshal.GetLastPInvokeError() == 61) return null; // ENODATA
        if (length < 0) throw NativeError();
        if (length > 65536) throw new IOException("Linux access attribute exceeds the supported size.");
        var value = new byte[(int)length];
        if (fgetxattr(handle, name, value, (nuint)value.Length) != length) throw NativeError();
        return value;
    }

    private static void MatchAttribute(SafeFileHandle handle, string name, byte[]? expected)
    {
        if (SameAttribute(ReadAttribute(handle, name), expected)) return;
        var result = expected is null ? fremovexattr(handle, name) : fsetxattr(handle, name, expected, (nuint)expected.Length, 0);
        if (result != 0) throw NativeError();
    }

    private static bool SameAttribute(byte[]? first, byte[]? second) => first is null ? second is null : second is not null && first.AsSpan().SequenceEqual(second);
    private static IOException NativeError() => new("Cannot inspect or preserve Linux file access metadata.", new Win32Exception(Marshal.GetLastPInvokeError()));

    [DllImport("libc", SetLastError = true)] private static extern int open(string path, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int openat(SafeFileHandle directory, string name, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int openat(SafeFileHandle directory, string name, int flags, uint mode);
    [DllImport("libc")] private static extern int access(string path, int mode);
    [DllImport("libc", SetLastError = true)] private static extern int mkdirat(SafeFileHandle parent, string name, uint mode);
    [DllImport("libc", SetLastError = true)] private static extern int unlinkat(SafeFileHandle directory, string name, int flags);
    [DllImport("libc")] private static extern uint geteuid();
    [DllImport("libc")] private static extern int getpwuid_r(uint uid, out Account account, IntPtr buffer, nuint size, out IntPtr result);
    [DllImport("libc", SetLastError = true)] private static extern int renameat2(SafeFileHandle source, string name,
        SafeFileHandle destination, string newName, uint flags);
    [DllImport("libc", SetLastError = true)] private static extern IntPtr realpath(string path, IntPtr resolved);
    [DllImport("libc")] private static extern void free(IntPtr buffer);
    [DllImport("libc", SetLastError = true)] private static extern int flock(SafeFileHandle handle, int operation);
    [DllImport("libc", EntryPoint = "syscall", CallingConvention = CallingConvention.Cdecl, SetLastError = true)]
    private static extern long FstatSyscall(long number, SafeFileHandle fd, IntPtr data);
    [DllImport("libc", SetLastError = true)] private static extern int fchown(SafeFileHandle fd, uint uid, uint gid);
    [DllImport("libc", SetLastError = true)] private static extern int fchmod(SafeFileHandle fd, uint mode);
    [DllImport("libc", SetLastError = true)] private static extern int chmod(string path, uint mode);
    [DllImport("libc", SetLastError = true)] private static extern nint fgetxattr(SafeFileHandle fd, string name, [Out] byte[]? value, nuint size);
    [DllImport("libc", SetLastError = true)] private static extern int fsetxattr(SafeFileHandle fd, string name, byte[] value, nuint size, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int fremovexattr(SafeFileHandle fd, string name);
}
