using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher.Distribution.Authority;

internal enum AuthorityBoundary
{
    GenerationWrite, GenerationFlush, GenerationRename, GenerationDirectoryFlush,
    HeadWrite, HeadFlush, BeforeHeadRename, HeadRename, HeadDirectoryFlush, AuditAppend,
    BeforeCleanupDirectoryFlush, InitializationPrepared, InitializationPublished,
    InitializationGateContended, InitializationReserved, WindowsStartupSharingRetry
}

internal static class AuthorityDisk
{
    internal static readonly AsyncLocal<Action<AuthorityBoundary>?> Boundary = new();
    internal static readonly AsyncLocal<int?> WindowsRenameError = new();
    private const int AtCurrentDirectory = -100;
    private const int RenameNoReplace = 1;
    private const int FileRenameInfo = 3;
    private const int FileRenameInfoEx = 22;
    private const int ReplaceIfExistsAndPosixSemantics = 3;
    private const uint DeleteAccess = 0x00010000;
    private const uint GenericRead = 0x80000000;
    private const uint OpenExisting = 3;
    private static readonly int[] WindowsStartupRetryDelays = [25, 50, 100, 200, 400, 800];

    internal static T RetryWindowsStartupSharing<T>(string operation, Func<T> execute)
    {
        if (!OperatingSystem.IsWindows()) return execute();
        var retries = 0;
        var waitMilliseconds = 0;
        int? firstError = null;
        var completed = false;
        try
        {
            while (true)
            {
                try
                {
                    var result = execute();
                    completed = true;
                    return result;
                }
                catch (Exception error) when (retries < WindowsStartupRetryDelays.Length &&
                    WindowsStartupSharingError(error) is { } code)
                {
                    firstError ??= code;
                    var delay = WindowsStartupRetryDelays[retries++];
                    waitMilliseconds += delay;
                    Reach(AuthorityBoundary.WindowsStartupSharingRetry);
                    Thread.Sleep(delay);
                }
            }
        }
        finally
        {
            if (retries > 0)
            {
                var outcome = completed ? "completed" : "failed";
                try
                {
                    Console.Error.WriteLine(FormattableString.Invariant(
                        $"AuthorityWindowsRetry operation={operation} retries={retries} wait_ms={waitMilliseconds} first_error={firstError} outcome={outcome}"));
                }
                catch (IOException) { /* An unavailable log stream cannot change the operation result. */ }
            }
        }
    }

    private static int? WindowsStartupSharingError(Exception error)
    {
        for (Exception? current = error; current is IOException or UnauthorizedAccessException; current = current.InnerException)
        {
            if (current is AuthorityRootException { Kind: not AuthorityRootKind.Damaged }) return null;
            if (current.HResult == unchecked((int)0x80070020)) return 32; // ERROR_SHARING_VIOLATION
            if (current.HResult == unchecked((int)0x80070005)) return 5; // ERROR_ACCESS_DENIED can also mean an open NTFS child.
            if (current.InnerException is Win32Exception { NativeErrorCode: 5 or 32 } native) return native.NativeErrorCode;
        }
        return null;
    }

    internal static void PublishInitializationDirectory(string source, string destination, Action revalidate)
    {
        var retry = false;
        RetryWindowsStartupSharing("initialization-rename", () =>
        {
            if (retry) revalidate();
            retry = true;
            Rename(source, destination, directory: true);
            return true;
        });
    }

    // The gate leaves no file in the root. Even an invalid or interrupted root
    // can be classified before creating the persistent writer/maintenance locks.
    internal static IDisposable LockInitialization(string root)
    {
        if (OperatingSystem.IsWindows())
        {
            const uint backupSemantics = 0x02000000;
            const int fileIdInfo = 18;
            using var directory = CreateFile(ExtendedPath(root), 0, FileShare.ReadWrite | FileShare.Delete,
                IntPtr.Zero, OpenExisting, backupSemantics, IntPtr.Zero);
            if (directory.IsInvalid || !GetFileInformationByHandleEx(directory, fileIdInfo, out var id, 24))
                throw NativeError("Identify authority root for initialization", Marshal.GetLastPInvokeError());
            // Volume and file identity keep Windows path aliases on the same gate.
            return new InitializationMutex(FormattableString.Invariant(
                $"Global\\UeDtLauncher.AuthorityInit.{id.Volume:x16}.{id.FileLow:x16}.{id.FileHigh:x16}"));
        }
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Authority storage supports Windows or Linux.");
        var descriptor = OpenDirectory(root, DirectoryFlag | 0x80000); // O_DIRECTORY | O_CLOEXEC
        if (descriptor < 0) throw NativeError("Open authority root for initialization lock", Marshal.GetLastPInvokeError());
        var handle = new SafeFileHandle((IntPtr)descriptor, ownsHandle: true);
        try
        {
            var started = Stopwatch.GetTimestamp();
            var waiting = false;
            while (Flock(handle, 2 | 4) != 0) // LOCK_EX | LOCK_NB
            {
                var error = Marshal.GetLastPInvokeError();
                if (error is not (4 or 11) || Stopwatch.GetElapsedTime(started) >= TimeSpan.FromSeconds(30))
                    throw NativeError("Lock authority root for initialization", error);
                if (!waiting)
                {
                    Reach(AuthorityBoundary.InitializationGateContended);
                    waiting = true;
                }
                Thread.Sleep(20);
            }
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    private sealed class InitializationMutex : IDisposable
    {
        private readonly Mutex mutex;

        internal InitializationMutex(string name)
        {
            mutex = new(false, name);
            try
            {
                if (!mutex.WaitOne(0))
                {
                    Reach(AuthorityBoundary.InitializationGateContended);
                    if (!mutex.WaitOne(TimeSpan.FromSeconds(30)))
                        throw new IOException("Timed out waiting for authority initialization.");
                }
            }
            catch (AbandonedMutexException) { /* The current thread owns the abandoned gate. */ }
            catch { mutex.Dispose(); throw; }
        }

        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    internal static FileStream OpenReader(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    internal static void Reach(AuthorityBoundary point) => Boundary.Value?.Invoke(point);

    internal static string Temporary(string path) => path + ".tmp-" + Guid.NewGuid().ToString("N");

    // Create exactly one entry. Directory.CreateDirectory can recreate missing ancestors.
    internal static void ReserveInitializationDirectory(string path, bool requireNew = false)
    {
        bool created;
        int alreadyExists;
        if (OperatingSystem.IsLinux())
        {
            created = Mkdir(path, 0x1c0) == 0; // 0700
            alreadyExists = 17; // EEXIST
        }
        else if (OperatingSystem.IsWindows())
        {
            created = CreateWindowsDirectory(ExtendedPath(path), IntPtr.Zero);
            alreadyExists = 183; // ERROR_ALREADY_EXISTS
        }
        else throw new PlatformNotSupportedException("Authority storage supports Windows or Linux.");
        if (created) return;
        var error = Marshal.GetLastPInvokeError();
        if (requireNew || error != alreadyExists) throw NativeError("Reserve authority initialization directory", error);
    }

    internal static void Write(string path, byte[] bytes, bool head = false, string? initializationOwner = null)
    {
        var temporary = Temporary(initializationOwner is null ? path : path + ".init-" + initializationOwner);
        // The cleanup scope starts only after we exclusively create the entry.
        var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
            initializationOwner is null ? FileShare.None : FileShare.Read);
        try
        {
            using (file)
            {
                file.Write(bytes);
                Reach(head ? AuthorityBoundary.HeadWrite : AuthorityBoundary.GenerationWrite);
                file.Flush(true);
                Reach(head ? AuthorityBoundary.HeadFlush : AuthorityBoundary.GenerationFlush);
            }
            if (head) Reach(AuthorityBoundary.BeforeHeadRename);
            Rename(temporary, path, replace: head);
        }
        finally { TryDelete(temporary); }

        if (!head)
        {
            Reach(AuthorityBoundary.GenerationRename);
            FlushDirectory(Path.GetDirectoryName(path)!);
            Reach(AuthorityBoundary.GenerationDirectoryFlush);
        }
    }

    internal static void CompleteHeadPublication(string directory, long generation)
    {
        try
        {
            Reach(AuthorityBoundary.HeadRename);
            FlushDirectory(directory);
            Reach(AuthorityBoundary.HeadDirectoryFlush);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new AuthorityCommitDurabilityException(generation, error);
        }
    }

    internal static void Rename(string source, string destination, bool replace = false, bool directory = false)
    {
        if (OperatingSystem.IsLinux())
        {
            var result = replace ? RenameLinux(source, destination)
                : RenameAt2(AtCurrentDirectory, source, AtCurrentDirectory, destination, RenameNoReplace);
            if (result != 0) throw NativeError("Authority rename", Marshal.GetLastPInvokeError());
            return;
        }
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Authority storage requires Windows or Linux.");
        if (replace) ReplaceWindows(source, destination);
        else if (directory) Directory.Move(source, destination);
        else File.Move(source, destination, overwrite: false);
    }

    private static void ReplaceWindows(string source, string destination)
    {
        using var handle = CreateFile(ExtendedPath(source), DeleteAccess, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (handle.IsInvalid) throw NativeError("Open authority rename source", Marshal.GetLastPInvokeError());
        RenameWindowsHandle(handle, destination, replace: true);
    }

    internal static FileStream OpenWindowsEnrollmentFile(string path, bool forRename)
    {
        var handle = CreateFile(ExtendedPath(path), GenericRead | (forRename ? DeleteAccess : 0),
            forRename ? FileShare.Read : FileShare.Read | FileShare.Delete, IntPtr.Zero, OpenExisting,
            0x00200000, IntPtr.Zero); // OPEN_REPARSE_POINT
        if (!handle.IsInvalid) return new FileStream(handle, FileAccess.Read);
        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        throw NativeError("Open enrollment file", error);
    }

    internal static void RenameWindowsHandle(SafeFileHandle handle, string destination, bool replace = false)
    {
        var name = Encoding.Unicode.GetBytes(ExtendedPath(destination) + "\0");
        // FILE_RENAME_INFO stores a DWORD, an aligned HANDLE, a DWORD, then a WCHAR array.
        var lengthOffset = 2 * IntPtr.Size;
        var nameOffset = lengthOffset + sizeof(int);
        var size = nameOffset + name.Length;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(buffer, replace ? ReplaceIfExistsAndPosixSemantics : 0);
            if (IntPtr.Size == 8) Marshal.WriteInt32(buffer, sizeof(int), 0);
            Marshal.WriteIntPtr(buffer, IntPtr.Size, IntPtr.Zero);
            Marshal.WriteInt32(buffer, lengthOffset, name.Length - sizeof(char));
            Marshal.Copy(name, 0, IntPtr.Add(buffer, nameOffset), name.Length);

            var error = (replace ? WindowsRenameError.Value : null) ??
                (SetFileInformationByHandle(handle, replace ? FileRenameInfoEx : FileRenameInfo, buffer, (uint)size)
                ? 0 : Marshal.GetLastPInvokeError());
            if (replace && error is 1 or 50 or 87 or 120)
                throw NativeError("Atomic authority replacement requires FileRenameInfoEx with POSIX semantics on local NTFS", error);
            if (error != 0) throw NativeError("Atomic file rename", error);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static void DeleteWindowsEnrollmentFile(SafeFileHandle handle)
    {
        const int fileDispositionInfo = 4;
        var buffer = Marshal.AllocHGlobal(1); // FILE_DISPOSITION_INFO.DeleteFile is a BOOLEAN.
        try
        {
            Marshal.WriteByte(buffer, 1);
            if (!SetFileInformationByHandle(handle, fileDispositionInfo, buffer, 1))
                throw NativeError("Delete enrollment file", Marshal.GetLastPInvokeError());
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static string ExtendedPath(string path) => path.StartsWith(@"\\?\", StringComparison.Ordinal)
        ? path : @"\\?\" + path;

    internal static void EnsureSupportedFileSystem(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var volume = new StringBuilder(32768);
            var format = new StringBuilder(32);
            if (!GetVolumePathName(path, volume, (uint)volume.Capacity) ||
                !GetVolumeInformation(volume.ToString(), IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    format, (uint)format.Capacity))
                throw new AuthorityFileSystemException("Cannot identify the authority volume.",
                    NativeError("Identify authority volume", Marshal.GetLastPInvokeError()));
            if (GetDriveType(volume.ToString()) != 3 || !string.Equals(format.ToString(), "NTFS", StringComparison.OrdinalIgnoreCase))
                throw new AuthorityFileSystemException("Windows authority storage requires a local NTFS volume.");
            return;
        }
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Authority storage requires Windows or Linux.");
        // struct statfs starts with a native long f_type. The remaining Linux fields fit in this buffer.
        var buffer = Marshal.AllocHGlobal(256);
        try
        {
            if (StatFs(path, buffer) != 0)
                throw new AuthorityFileSystemException("Cannot identify the authority filesystem.",
                    NativeError("Identify authority filesystem", Marshal.GetLastPInvokeError()));
            var magic = unchecked((uint)Marshal.ReadIntPtr(buffer).ToInt64());
            // Allow the ext filesystem magic and XFS. This also excludes network mounts implemented through FUSE.
            if (magic is not (0xef53 or 0x58465342))
                throw new AuthorityFileSystemException($"Authority storage requires local ext4 or XFS (statfs magic 0x{magic:X8}).");
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    internal static string? DirectoryMountId(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var volume = new StringBuilder(32768);
            if (GetVolumePathName(path, volume, (uint)volume.Capacity)) return volume.ToString().ToUpperInvariant();
            var error = Marshal.GetLastPInvokeError();
            if (error is 2 or 3) return null;
            throw NativeError("Identify authority directory mount", error);
        }
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Authority storage requires Windows or Linux.");

        // mnt_id identifies bind mounts even when st_dev is shared. fdinfo also works
        // on kernels predating the STATX_MNT_ID flag, including the RHEL 8 base kernel.
        var descriptor = OpenDirectory(path, DirectoryFlag | 0x200000 | 0x80000); // O_PATH | O_CLOEXEC
        if (descriptor < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == 2) return null;
            throw NativeError("Open authority directory for mount identification", error);
        }
        try { return LinuxMountId(descriptor); }
        finally { Close(descriptor); }
    }

    internal static string LinuxMountId(int descriptor)
    {
        const string field = "mnt_id:";
        foreach (var line in File.ReadLines(FormattableString.Invariant($"/proc/self/fdinfo/{descriptor}")))
            if (line.StartsWith(field, StringComparison.Ordinal)) return line[field.Length..].Trim();
        throw new AuthorityFileSystemException("The authority mount ID is unavailable in procfs.");
    }

    internal static bool MatchesInitializationPrefix(string path, byte[] expected)
    {
        if (!OperatingSystem.IsLinux()) return ReadPrefix(path);

        // Open the inode without opening its contents, then refuse links, special
        // files, and files from another user before any read. Read through the
        // verified descriptor so the file identity cannot change with its path.
        var noFollow = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64 ? 0x8000 : 0x20000;
        var descriptor = OpenDirectory(path, noFollow | 0x200000 | 0x80000); // O_PATH | O_CLOEXEC
        if (descriptor < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == 2) throw new FileNotFoundException("Initialization file moved.");
            throw NativeError("Inspect authority initialization file", error);
        }
        try
        {
            const uint identityFields = 0x0d; // STATX_TYPE | STATX_NLINK | STATX_UID
            if (Statx(descriptor, "", 0x1000, identityFields, out var stat) != 0) // AT_EMPTY_PATH
                throw NativeError("Inspect authority initialization file identity", Marshal.GetLastPInvokeError());
            return (stat.Mask & identityFields) == identityFields && (stat.Mode & 0xf000) == 0x8000 &&
                stat.Links == 1 && stat.User == EffectiveUserId() &&
                ReadPrefix(FormattableString.Invariant($"/proc/self/fd/{descriptor}"));
        }
        finally { Close(descriptor); }

        bool ReadPrefix(string source)
        {
            using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var prefix = new byte[expected.Length + 1];
            var count = file.ReadAtLeast(prefix, prefix.Length, false);
            return count <= expected.Length && prefix.AsSpan(0, count).SequenceEqual(expected.AsSpan(0, count));
        }
    }

    internal static SafeFileHandle? OpenUsageEntry(string path, bool directory)
    {
        var noFollow = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64 ? 0x8000 : 0x20000;
        var descriptor = OpenDirectory(path, noFollow | 0x200000 | 0x80000 | (directory ? DirectoryFlag : 0));
        if (descriptor < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error is 2 or 20 or 40) return null;
            throw NativeError("Open storage usage entry", error);
        }
        return new SafeFileHandle((IntPtr)descriptor, true);
    }

    internal static long UnlinkedFileLength(string path, string mount)
    {
        using var handle = OpenUsageEntry(path, directory: false);
        if (handle is null) return 0;
        var descriptor = (int)handle.DangerousGetHandle();
        const uint required = 0x205; // STATX_TYPE | STATX_NLINK | STATX_SIZE
        const uint mountId = 0x1000; // STATX_MNT_ID, absent on older RHEL kernels
        if (Statx(descriptor, "", 0x1000, required | mountId, out var stat) != 0) // AT_EMPTY_PATH
            throw NativeError("Inspect storage usage file", Marshal.GetLastPInvokeError());
        if ((stat.Mask & required) != required) throw new IOException("Storage usage file metadata is unavailable.");
        return (stat.Mode & 0xf000) == 0x8000 && stat.Links == 1 &&
            ((stat.Mask & mountId) != 0 && ulong.TryParse(mount, out var expectedMount)
                ? stat.MountId == expectedMount : LinuxMountId(descriptor) == mount)
            ? checked((long)stat.Length) : 0;
    }

    private static int DirectoryFlag => RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64 ? 0x4000 : 0x10000;

    internal static void FlushDirectory(string path)
    {
        if (OperatingSystem.IsLinux()) FlushLinux(path, wholeFileSystem: false);
        // On Windows FileStream.Flush(true) flushes file data via FlushFileBuffers.
        // There is no ordinary directory-handle fsync equivalent for this publication path.
    }

    // S3 calls this after staging Linux release payload and metadata, before publishing HEAD.
    internal static void SyncFileSystem(string path)
    {
        if (OperatingSystem.IsLinux()) FlushLinux(path, wholeFileSystem: true);
        else throw new PlatformNotSupportedException("Flush individual release files on Windows.");
    }

    private static void FlushLinux(string path, bool wholeFileSystem)
    {
        // Linux ARM and AArch64 use their own O_DIRECTORY value.
        var descriptor = OpenDirectory(path, DirectoryFlag);
        if (descriptor < 0) throw NativeError("Open authority directory", Marshal.GetLastPInvokeError());
        try
        {
            int result, error;
            do
            {
                result = wholeFileSystem ? SyncFs(descriptor) : Fsync(descriptor);
                error = Marshal.GetLastPInvokeError();
            } while (result != 0 && error == 4); // EINTR
            if (result != 0) throw NativeError(wholeFileSystem ? "Authority syncfs" : "Authority directory fsync", error);
        }
        finally { Close(descriptor); }
    }

    internal static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch (IOException) when (OperatingSystem.IsWindows()) { return false; }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows()) { return false; }
    }

    private static IOException NativeError(string operation, int error) =>
        new($"{operation} failed (OS error {error}).", new Win32Exception(error));

    [DllImport("libc", EntryPoint = "rename", SetLastError = true)]
    private static extern int RenameLinux(string source, string destination);
    [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
    private static extern int RenameAt2(int sourceDirectory, string source, int destinationDirectory, string destination, int flags);
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenDirectory(string path, int flags);
    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int descriptor);
    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Flock(SafeFileHandle descriptor, int operation);
    [DllImport("libc", EntryPoint = "mkdir", SetLastError = true)]
    private static extern int Mkdir(string path, uint mode);
    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int Statx(int descriptor, string path, int flags, uint mask, out InitializationFileStat stat);
    [DllImport("libc", EntryPoint = "geteuid")]
    internal static extern uint EffectiveUserId();

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct InitializationFileStat
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(20)] internal uint User;
        [FieldOffset(28)] internal ushort Mode;
        [FieldOffset(40)] internal ulong Length;
        [FieldOffset(144)] internal ulong MountId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsFileId
    {
        internal ulong Volume;
        internal ulong FileLow;
        internal ulong FileHigh;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateWindowsDirectory(string path, IntPtr securityAttributes);
    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int Fsync(int descriptor);
    [DllImport("libc", EntryPoint = "syncfs", SetLastError = true)]
    private static extern int SyncFs(int descriptor);
    [DllImport("libc", EntryPoint = "statfs", SetLastError = true)]
    private static extern int StatFs(string path, IntPtr stat);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string fileName, uint access, FileShare share,
        IntPtr securityAttributes, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass,
        out WindowsFileId information, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, IntPtr buffer, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumePathName(string path, StringBuilder volume, uint length);
    [DllImport("kernel32.dll", EntryPoint = "GetVolumeInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeInformation(string volume, IntPtr volumeName, uint volumeNameLength, IntPtr serialNumber,
        IntPtr maximumComponentLength, IntPtr flags, StringBuilder format, uint formatLength);
    [DllImport("kernel32.dll", EntryPoint = "GetDriveTypeW", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveType(string volume);
}
