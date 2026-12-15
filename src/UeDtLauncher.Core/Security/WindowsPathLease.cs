using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

internal sealed class WindowsPathLease : IDisposable
{
    private readonly Dictionary<string, SafeFileHandle> _directories = new(SafePath.FileSystemComparer);

    internal void PinDirectory(string path, bool create = false, bool readSecurity = false)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var parent = Path.GetDirectoryName(path);
        if (parent is null) return;
        PinDirectory(parent, create);
        if (_directories.TryGetValue(path, out var held))
        {
            RequireDirectory(held);
            return;
        }
        if (create && !Directory.Exists(path))
        {
            LauncherSlotPaths.CheckWrite(path);
            Directory.CreateDirectory(path);
        }
        // Attribute-only handles do not deny renames through Windows share access.
        const uint traverseAndReadAttributes = 0xA0;
        var handle = Open(path, readAccess: traverseAndReadAttributes | (readSecurity ? 0x20000u : 0), share: FileShare.ReadWrite);
        try
        {
            RequireDirectory(handle);
            _directories.Add(path, handle);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal SafeFileHandle PinDirectoryForOwnerCheck(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        PinDirectory(path, readSecurity: true);
        return _directories[path];
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static RawSecurityDescriptor ReadOwnerAndAcl(SafeFileHandle handle)
    {
        const uint ownerAndDacl = 0x5;
        var result = GetSecurityInfo(handle, 1, ownerAndDacl, out _, IntPtr.Zero, out _, IntPtr.Zero, out var descriptor);
        if (result != 0) throw NativeFailure((int)result);
        try
        {
            var bytes = new byte[GetSecurityDescriptorLength(descriptor)];
            Marshal.Copy(descriptor, bytes, 0, bytes.Length);
            return new RawSecurityDescriptor(bytes, 0);
        }
        finally { _ = LocalFree(descriptor); }
    }

    [DllImport("advapi32.dll")]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, uint objectType, uint securityInfo,
        out IntPtr owner, IntPtr group, out IntPtr dacl, IntPtr sacl, out IntPtr descriptor);

    [DllImport("advapi32.dll")]
    private static extern int GetSecurityDescriptorLength(IntPtr descriptor);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    internal void PinExisting(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var parent = Path.GetDirectoryName(path);
        if (parent is null || _directories.ContainsKey(path)) return;
        PinExisting(parent);
        if (SafePath.IsReparsePoint(path)) throw new IOException("The update directory contains a link.");
        if (Directory.Exists(path)) PinDirectory(path);
    }

    internal void ReleaseDirectory(string path)
    {
        if (_directories.Remove(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), out var handle)) handle.Dispose();
    }

    public void Dispose()
    {
        foreach (var handle in _directories.Values.Reverse()) handle.Dispose();
        _directories.Clear();
    }

    internal static FileIdentity ReadIdentity(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(handle, 18, out FileIdentity id, Marshal.SizeOf<FileIdentity>()))
            throw NativeFailure();
        return id;
    }

    internal static FileIdentity ReadDirectoryIdentity(string path)
    {
        using var handle = Open(path, readAccess: 0x80, share: FileShare.ReadWrite);
        RequireDirectory(handle);
        return ReadIdentity(handle);
    }

    internal static FileIdentity? InspectDirectoryIdentity(string path) => InspectPathIdentity(path, directoryOnly: true);

    internal static FileIdentity? InspectPathIdentity(string path, bool directoryOnly = false)
    {
        // Metadata-only probe follows aliases to compare their actual FileId.
        using var handle = CreateFile(SafePath.ToWindowsExtendedPath(path), 0x80, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error is 2 or 3 or 123 or 206 or 267) return null;
            throw NativeFailure(error);
        }
        return !directoryOnly || Info(handle).Attributes.HasFlag(FileAttributes.Directory) ? ReadIdentity(handle) : null;
    }

    internal SafeFileHandle OpenDirectoryForMutation(string path, FileIdentity expected, Action? afterRelease = null,
        bool readSecurity = false)
    {
        PinDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        ReleaseDirectory(path);
        afterRelease?.Invoke();
        const uint deleteTraverseAndReadAttributes = 0x100A0;
        var handle = Open(path, readAccess: deleteTraverseAndReadAttributes | (readSecurity ? 0x20000u : 0), share: FileShare.ReadWrite);
        try
        {
            RequireDirectory(handle);
            if (ReadIdentity(handle) != expected)
                throw new IOException("The launcher update directory was replaced before publication or cleanup.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static void RequireDirectory(SafeFileHandle handle)
    {
        if ((Info(handle).Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException("Expected a regular Windows directory.");
    }

    internal static FileStream OpenBoundFile(string path, bool delete = false, bool setOwner = false, bool write = false)
        => new(OpenBoundHandle(path, delete, setOwner, write), write ? FileAccess.ReadWrite : FileAccess.Read);

    internal static SafeFileHandle OpenBoundHandle(string path, bool delete, bool setOwner = false, bool write = false)
    {
        const uint genericRead = 0x80000000, genericWrite = 0x40000000, deleteAccess = 0x10000, writeOwner = 0x80000;
        var access = genericRead | (delete ? deleteAccess : 0) | (setOwner ? writeOwner : 0) | (write ? genericWrite : 0);
        var handle = Open(path, readAccess: access, share: write ? FileShare.None : FileShare.Read);
        try
        {
            var info = Info(handle);
            if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || info.NumberOfLinks != 1)
                throw new IOException("Expected a regular, single-link Windows file.");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal static FileStamp ReadFileStamp(SafeFileHandle file)
    {
        var info = Info(file);
        if ((info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 || info.NumberOfLinks != 1 ||
            !GetFileInformationByHandleEx(file, 0, out BasicInformation times, Marshal.SizeOf<BasicInformation>()))
            throw NativeFailure();
        return new(ReadIdentity(file), ((long)info.SizeHigh << 32) | info.SizeLow, times.LastWrite, times.Change);
    }

    internal readonly record struct FileStamp(FileIdentity Identity, long Length, long LastWrite, long Change);

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInformation
    {
        internal long Creation, LastAccess, LastWrite, Change;
        internal uint Attributes;
    }

    internal static byte[] SmallFileHash(FileStream file, int limit)
    {
        if (file.Length > limit) throw new IOException("The file exceeds its verification limit.");
        return SHA256.HashData(file);
    }

    internal static void DeleteVerifiedFile(FileStream file) => DeleteVerifiedPath(file.SafeFileHandle);

    internal static void DeleteVerifiedPath(SafeFileHandle handle)
    {
        var disposition = 1;
        if (!SetFileInformationByHandle(handle, 4, ref disposition, sizeof(int))) throw NativeFailure();
    }

    internal static void PublishVerifiedFile(FileStream file, string path) => RenameVerifiedPath(file.SafeFileHandle, path);

    internal void RenameIntoPinnedDirectory(SafeFileHandle source, string destination)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        PinDirectory(parent);
        RenameVerifiedPath(source, Path.Combine(FinalPath(_directories[parent], 0), Path.GetFileName(destination)));
    }

    internal static bool SameLocalFile(string expected, string actual)
    {
        using var expectedFile = OpenBoundFile(expected);
        using var actualFile = OpenBoundFile(actual);
        // A volume GUID binds the local namespace in addition to the file ID.
        const uint volumeNameGuid = 1;
        return ReadIdentity(expectedFile.SafeFileHandle) == ReadIdentity(actualFile.SafeFileHandle) &&
            SafePath.FileSystemComparer.Equals(FinalPath(expectedFile.SafeFileHandle, volumeNameGuid),
                FinalPath(actualFile.SafeFileHandle, volumeNameGuid));
    }

    private static string FinalPath(SafeFileHandle handle, uint volumeName)
    {
        var physical = new StringBuilder(32768);
        var length = GetFinalPathNameByHandle(handle, physical, (uint)physical.Capacity, volumeName);
        if (length == 0 || length >= physical.Capacity) throw NativeFailure();
        return physical.ToString();
    }

    internal static string ResolveExistingPath(string path)
    {
        const uint backupSemantics = 0x02000000;
        using var handle = CreateFile(SafePath.ToWindowsExtendedPath(path), 0x80, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, 3, backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid) throw NativeFailure();
        var physical = FinalPath(handle, 0);
        return physical.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + physical[8..] :
            physical.StartsWith(@"\\?\", StringComparison.Ordinal) ? physical[4..] : physical;
    }

    private static void RenameVerifiedPath(SafeFileHandle handle, string path)
    {
        var destination = Encoding.Unicode.GetBytes(SafePath.ToWindowsExtendedPath(path));
        var rootOffset = IntPtr.Size;
        var lengthOffset = rootOffset + IntPtr.Size;
        var nameOffset = lengthOffset + sizeof(int);
        var size = nameOffset + destination.Length + sizeof(char);
        var info = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(info, 0, 0); // FILE_RENAME_INFO, ReplaceIfExists = false.
            Marshal.WriteIntPtr(info, rootOffset, IntPtr.Zero);
            Marshal.WriteInt32(info, lengthOffset, destination.Length);
            Marshal.Copy(destination, 0, IntPtr.Add(info, nameOffset), destination.Length);
            Marshal.WriteInt16(info, nameOffset + destination.Length, 0);
            if (!SetFileInformationByHandle(handle, 3, info, size)) throw NativeFailure();
        }
        finally { Marshal.FreeHGlobal(info); }
    }

    private static SafeFileHandle Open(string path, uint readAccess, FileShare share)
    {
        const uint openExisting = 3, openWithoutFollowingLinks = 0x02200000;
        var handle = CreateFile(SafePath.ToWindowsExtendedPath(path), readAccess, share, IntPtr.Zero, openExisting, openWithoutFollowingLinks, IntPtr.Zero);
        if (!handle.IsInvalid) return handle;
        var error = Marshal.GetLastPInvokeError();
        handle.Dispose();
        if (error == 2) throw new FileNotFoundException("The Windows path could not be opened.", path);
        if (error == 3) throw new DirectoryNotFoundException("The Windows path could not be opened.");
        throw NativeFailure(error);
    }

    private static FileInformation Info(SafeFileHandle file)
    {
        if (!GetFileInformationByHandle(file, out var info)) throw NativeFailure();
        return info;
    }

    private static IOException NativeFailure(int? code = null) =>
        new("The Windows file or directory could not be bound.", new Win32Exception(code ?? Marshal.GetLastPInvokeError()));

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct FileIdentity(ulong Volume, ulong Low, ulong High);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal FileAttributes Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Creation, LastAccess, LastWrite;
        internal uint Volume, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out FileIdentity info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out BasicInformation info, int size);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, IntPtr info, int size);
}
