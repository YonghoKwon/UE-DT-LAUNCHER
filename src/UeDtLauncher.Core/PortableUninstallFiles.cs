using System.ComponentModel;
using System.Buffers;
using System.Security.Cryptography;

namespace UeDtLauncher;

internal sealed record UninstallFile(string Path, long Bytes, string Identity, string Sha256, bool VerifiedSlot);

internal static partial class LogFileCleanup
{
    // Keep portable removal and log cleanup on the same handle-bound deletion
    // path. The caller still has to establish product and registration ownership.
    internal static UninstallFile ReadUninstallFile(string path, bool verifiedSlot = false)
    {
        using var directory = OpenUninstallDirectory(Path.GetDirectoryName(path)!);
        using var file = directory.Open(path, delete: false);
        return ReadUninstallFile(directory, file, path, verifiedSlot);
    }

    internal static bool DeleteUninstallFile(UninstallFile approved)
    {
        if (!approved.VerifiedSlot) LauncherSlotPaths.CheckWrite(approved.Path);
        using var directory = OpenUninstallDirectory(Path.GetDirectoryName(approved.Path)!);
        using var file = directory.Open(approved.Path, delete: true);
        var stamp = directory.Read(approved.Path, file);
        return Identity(stamp) == approved.Identity && ReadUninstallFile(directory, file, approved.Path, approved.VerifiedSlot) == approved &&
            directory.Delete(stamp, file, beforeQuarantine: null);
    }

    private static DirectoryBinding OpenUninstallDirectory(string path) =>
        OperatingSystem.IsLinux() && path == "/tmp" ? new LinuxDirectory(path, allowStickyDirectory: true) : OpenDirectory(path);

    private static UninstallFile ReadUninstallFile(DirectoryBinding directory, Microsoft.Win32.SafeHandles.SafeFileHandle file,
        string path, bool verifiedSlot)
    {
        var before = directory.Read(path, file);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            long offset = 0;
            while (offset < before.Bytes)
            {
                var length = (int)Math.Min(buffer.Length, before.Bytes - offset);
                var read = RandomAccess.Read(file, buffer.AsSpan(0, length), offset);
                if (read == 0) throw new IOException("파일이 바뀌었습니다.");
                hash.AppendData(buffer, 0, read);
                offset += read;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        var digest = Convert.ToHexString(hash.GetHashAndReset());
        if (directory.Read(path, file) != before) throw new IOException("파일이 바뀌었습니다.");
        return new(path, before.Bytes, Identity(before), digest, verifiedSlot);
    }

    private static string Identity(Item item) => $"{item.Directory}/{item.File}";

    internal static void RemoveEmptyUninstallDirectory(string path)
    {
        if (Directory.EnumerateFileSystemEntries(path).Any()) return;
        if (OperatingSystem.IsWindows())
        {
            var identity = WindowsPathLease.ReadDirectoryIdentity(path);
            using var scope = new WindowsPathLease();
            using var handle = scope.OpenDirectoryForMutation(path, identity);
            WindowsPathLease.DeleteVerifiedPath(handle);
        }
        else if (OperatingSystem.IsLinux())
        {
            using var handle = OpenLinuxDirectory(path, rejectMountedLeaf: true);
            using var parent = OpenLinuxDirectory(Path.GetDirectoryName(path)!);
            using var current = OpenAt(parent, Path.GetFileName(path), DirectoryOnly);
            if (LinuxMountId(current) != LinuxMountId(parent) ||
                LinuxFileAccess.Inspect(current) != LinuxFileAccess.Inspect(handle))
                throw new IOException("폴더가 바뀌었습니다.");
            if (unlinkat(parent, Path.GetFileName(path), 0x200) != 0)
                throw new IOException("빈 폴더를 지우지 못했습니다.");
        }
    }
}

internal static class PortableUninstallFiles
{
    internal static string DirectoryIdentity(string path)
    {
        if (Attributes(path) is not { } type || (type & FileAttributes.Directory) == 0 ||
            LogFileCleanup.DirectoryBoundaryReason(path) is not null)
            throw new IOException("폴더의 소유 또는 파일 시스템을 확인할 수 없습니다.");
        if (OperatingSystem.IsWindows()) return WindowsPathLease.ReadDirectoryIdentity(path).ToString();
        if (OperatingSystem.IsLinux()) return LinuxFileAccess.InspectDirectory(path).ToString();
        throw new PlatformNotSupportedException();
    }

    internal static void DeleteEmptyDirectory(string path, string identity)
    {
        if (Attributes(path) is null) return;
        if (DirectoryIdentity(path) != identity) throw new IOException("폴더가 바뀌었습니다.");
        LogFileCleanup.RemoveEmptyUninstallDirectory(path);
    }

    internal static FileAttributes? Attributes(string path)
    {
        var parents = new Stack<string>();
        for (string? parent = Path.GetFullPath(path); parent is not null; parent = Path.GetDirectoryName(parent))
            parents.Push(parent);
        FileAttributes attributes = default;
        while (parents.TryPop(out var parent))
        {
            try { attributes = File.GetAttributes(parent); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("링크 또는 정션을 보존합니다.");
        }
        return attributes;
    }

    internal static bool IsBoundaryError(Exception error) => error is IOException or UnauthorizedAccessException or
        Win32Exception or ArgumentException or InvalidOperationException or InvalidDataException or
        System.Security.SecurityException or System.Text.Json.JsonException;
}
