using System.ComponentModel;
using System.Buffers;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

internal sealed record UninstallFile(string Path, long Bytes, string Identity, string Sha256, bool VerifiedSlot,
    string? MountRoot, bool CurrentOwnerOnly, WindowsPathLease.FileIdentity FileId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AppDataRoot { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SharedWrite { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ProtectedPermissions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SharedWriterSids { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WriteDeleteSids { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PrivateAppAccess { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AppendIdentity { get; init; }
}

internal static partial class LogFileCleanup
{
    // Keep portable removal and log cleanup on the same handle-bound deletion
    // path. The caller still has to establish product and registration ownership.
    internal static UninstallFile ReadUninstallFile(string path, bool verifiedSlot = false, string? mountRoot = null,
        bool currentOwnerOnly = false, string? appDataRoot = null, bool bindPrivateAppAccess = false)
    {
        CheckUninstallMount(mountRoot, path);
        using var directory = OpenUninstallDirectory(Path.GetDirectoryName(path)!, currentOwnerOnly, appDataRoot);
        using var file = directory.Open(path, delete: false);
        return ReadUninstallFile(directory, file, path, verifiedSlot, mountRoot, currentOwnerOnly,
            bindPrivateAppAccess: bindPrivateAppAccess) with { AppDataRoot = appDataRoot };
    }

    internal static bool CanDeleteUninstallFile(UninstallFile approved) => CheckOrDeleteUninstallFile(approved, delete: false);

    internal static bool DeleteUninstallFile(UninstallFile approved) => CheckOrDeleteUninstallFile(approved, delete: true);

    internal static bool IsUninstallLogAppend(UninstallFile approved, UninstallFile current)
    {
        if (approved.AppendIdentity is null || current.Bytes < approved.Bytes ||
            (current with { Identity = approved.Identity, Sha256 = approved.Sha256, Bytes = approved.Bytes }) != approved)
            return false;
        if (current.Bytes == approved.Bytes) return current.Sha256 == approved.Sha256;

        try
        {
            CheckUninstallMount(current.MountRoot, current.Path);
            using var directory = OpenUninstallDirectory(Path.GetDirectoryName(current.Path)!, currentOwnerOnly: true);
            using var file = directory.Open(current.Path, delete: false);
            var before = directory.Read(current.Path, file);
            return Identity(before) == current.Identity && before.AppendIdentity == current.AppendIdentity &&
                HashUninstallFile(file, approved.Bytes) == approved.Sha256 && directory.Read(current.Path, file) == before;
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { return false; }
    }

    internal static (T Value, UninstallFile Proof) ReadAppRemovalDocument<T>(string path, int limit, string? appDataRoot)
    {
        using var directory = OpenUninstallDirectory(Path.GetDirectoryName(path)!, appDataRoot: appDataRoot);
        using var file = directory.Open(path, delete: false);
        using var bytes = new MemoryStream();
        var proof = ReadUninstallFile(directory, file, path, false, null, false, capture: bytes, limit: limit) with
        { AppDataRoot = appDataRoot };
        bytes.Position = 0;
        var value = JsonSerializer.Deserialize<T>(bytes, JsonFiles.Options) ?? throw new InvalidDataException();
        return (value, proof);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    internal static void CheckHeldLinuxUninstallLock(string path, Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        string? mountRoot)
    {
        CheckUninstallMount(mountRoot, path);
        using var directory = (LinuxDirectory)OpenUninstallDirectory(Path.GetDirectoryName(path)!);
        directory.CheckHeldLock(path, handle);
    }

    [SupportedOSPlatform("linux")]
    internal static SafeFileHandle BindLinuxUninstallLockParent(string path, string? mountRoot)
    {
        var parent = Path.GetDirectoryName(path)!;
        CheckUninstallMount(mountRoot, parent, directory: true);
        var directory = OpenLinuxDirectory(parent, rejectMountedLeaf: true);
        try
        {
            if (!LinuxFileAccess.CanWriteDirectory(LinuxFileAccess.DirectoryHandlePath(directory)))
                throw new UnauthorizedAccessException();
            return directory;
        }
        catch { directory.Dispose(); throw; }
    }

    [SupportedOSPlatform("linux")]
    internal static UninstallFile ReadLegacyUninstallFile(string path, bool verifiedSlot, string mountRoot,
        IReadOnlySet<string> directories)
    {
        CheckUninstallMount(mountRoot, path);
        using var directory = new LinuxDirectory(Path.GetDirectoryName(path)!, legacyDirectories: directories);
        using var file = directory.Open(path, delete: false);
        return ReadUninstallFile(directory, file, path, verifiedSlot, mountRoot, false,
            (name, handle) => directory.ReadProof(name, handle, allowLegacyMode: true));
    }

    [SupportedOSPlatform("linux")]
    internal static SafeFileHandle OpenLegacyUninstallPath(string path, string root, bool directory,
        IReadOnlySet<string> directories)
    {
        CheckUninstallMount(root, path, directory);
        if (HasProtectedComponent(path)) throw new BoundaryException("보호 폴더를 보존합니다.");
        if (directory) return OpenLinuxDirectory(path, rejectMountedLeaf: true, legacyDirectories: directories);
        using var parent = OpenLinuxDirectory(Path.GetDirectoryName(path)!, rejectMountedLeaf: true,
            legacyDirectories: directories);
        var file = OpenAt(parent, Path.GetFileName(path), NonBlocking);
        try
        {
            var stamp = LinuxFileAccess.InspectSnapshot(file);
            if (LinuxMountId(parent) != LinuxMountId(file) || stamp.Identity.Uid != LinuxFileAccess.EffectiveUserId ||
                (stamp.Identity.Mode & 0xf000) != 0x8000 || stamp.Links != 1)
                throw new BoundaryException("파일 소유자, 링크 또는 마운트를 확인하세요.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private static bool CheckOrDeleteUninstallFile(UninstallFile approved, bool delete)
    {
        if (!approved.VerifiedSlot) LauncherSlotPaths.CheckWrite(approved.Path);
        CheckUninstallMount(approved.MountRoot, approved.Path);
        using var directory = OpenUninstallDirectory(Path.GetDirectoryName(approved.Path)!, approved.CurrentOwnerOnly, approved.AppDataRoot);
        using var file = directory.Open(approved.Path, delete: true);
        var stamp = directory.Read(approved.Path, file);
        if (Identity(stamp) != approved.Identity || (ReadUninstallFile(directory, file, approved.Path, approved.VerifiedSlot,
                approved.MountRoot, approved.CurrentOwnerOnly, bindPrivateAppAccess: approved.PrivateAppAccess)
            with { AppDataRoot = approved.AppDataRoot }) != approved) return false;
        if (!delete) return true;
        CheckUninstallMount(approved.MountRoot, approved.Path);
        return directory.Delete(stamp, file, beforeQuarantine: null);
    }

    private static DirectoryBinding OpenUninstallDirectory(string path, bool currentOwnerOnly = false, string? appDataRoot = null)
    {
        if (appDataRoot is not null && (!OperatingSystem.IsWindows() || Path.GetDirectoryName(appDataRoot) is null ||
            !(Paths.Equals(appDataRoot, path) || SafePath.IsInside(appDataRoot, path, SafePath.FileSystemComparison))))
            throw new BoundaryException("승인한 앱 폴더 밖의 파일은 남깁니다.");
        if (HasProtectedComponent(path) && !(OperatingSystem.IsWindows() && appDataRoot is not null &&
            !HasProtectedComponent(appDataRoot) && SafePath.IsInside(appDataRoot, path, SafePath.FileSystemComparison)))
            throw new BoundaryException("보호 폴더를 보존합니다.");
        if (OperatingSystem.IsWindows()) return new WindowsDirectory(path, allowTrustedOwner: !currentOwnerOnly, appRoot: appDataRoot);
        if (OperatingSystem.IsLinux()) return new LinuxDirectory(path, allowStickyDirectory: path == "/tmp");
        throw new PlatformNotSupportedException();
    }

    internal static void CheckUninstallMount(string? scope, string path, bool directory = false)
    {
        if (!OperatingSystem.IsLinux() || scope is null) return;
        using var anchor = LinuxFileAccess.OpenDirectory(scope);
        var parentPath = directory ? path : Path.GetDirectoryName(path)!;
        using var parent = LinuxFileAccess.OpenDirectory(parentPath);
        if (LinuxMountId(anchor) != LinuxMountId(parent))
            throw new BoundaryException("설치 폴더 아래 별도 마운트는 보존합니다.");
    }

    internal static string UninstallDirectoryIdentity(string path, string? appDataRoot = null)
    {
        using var directory = OpenUninstallDirectory(path, appDataRoot: appDataRoot);
        return OperatingSystem.IsWindows() ? WindowsPathLease.ReadDirectoryIdentity(path).ToString() :
            OperatingSystem.IsLinux() ? LinuxFileAccess.InspectDirectory(path).ToString() : throw new PlatformNotSupportedException();
    }

    private static UninstallFile ReadUninstallFile(DirectoryBinding directory, Microsoft.Win32.SafeHandles.SafeFileHandle file,
        string path, bool verifiedSlot, string? mountRoot, bool currentOwnerOnly, Func<string, SafeFileHandle, Item>? proof = null,
        Stream? capture = null, long limit = long.MaxValue, bool bindPrivateAppAccess = false)
    {
        proof ??= directory.Read;
        var before = proof(path, file);
        if (before.Bytes > limit) throw new InvalidDataException("앱 설치 기록의 크기를 확인해 주세요.");
        var digest = HashUninstallFile(file, before.Bytes, capture);
        if (proof(path, file) != before) throw new IOException("파일이 바뀌었습니다.");
        return new(path, before.Bytes, Identity(before), digest, verifiedSlot, mountRoot, currentOwnerOnly, before.FileId)
        {
            SharedWrite = before.SharedWrite, ProtectedPermissions = !before.PlainInheritance,
            SharedWriterSids = before.SharedWrite ? before.SharedWriterSids : null, WriteDeleteSids = before.WriteDeleteSids,
            PrivateAppAccess = bindPrivateAppAccess && before.PrivateAppAccess, AppendIdentity = before.AppendIdentity
        };
    }

    private static string HashUninstallFile(SafeFileHandle file, long bytes, Stream? capture = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            long offset = 0;
            while (offset < bytes)
            {
                var length = (int)Math.Min(buffer.Length, bytes - offset);
                var read = RandomAccess.Read(file, buffer.AsSpan(0, length), offset);
                if (read == 0) throw new IOException("파일이 바뀌었습니다.");
                hash.AppendData(buffer, 0, read);
                capture?.Write(buffer, 0, read);
                offset += read;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static string Identity(Item item) => $"{item.Directory}/{item.File}";

    internal static void RemoveEmptyUninstallDirectory(string path, string identity, string? appDataRoot)
    {
        if (Directory.EnumerateFileSystemEntries(path).Any()) return;
        if (OperatingSystem.IsWindows())
        {
            var expected = WindowsPathLease.ReadDirectoryIdentity(path);
            if (expected.ToString() != identity) throw new IOException("폴더가 바뀌었습니다.");
            using var scope = new WindowsPathLease();
            using var handle = scope.OpenDirectoryForMutation(path, expected, readSecurity: appDataRoot is not null);
            if (appDataRoot is not null) _ = RequireAppOwner(handle);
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
    [SupportedOSPlatform("windows")]
    internal static void PreserveSiblingDirectory(string path, string destination, string identity, string? appDataRoot = null)
    {
        if (!SafePath.FileSystemComparer.Equals(Path.GetDirectoryName(path), Path.GetDirectoryName(destination)) ||
            DirectoryIdentity(path, appDataRoot: appDataRoot) != identity || Attributes(destination) is not null)
            throw new IOException("보존 폴더의 위치나 신원을 확인할 수 없습니다.");
        LauncherSlotPaths.CheckWrite(destination);
        var expected = WindowsPathLease.ReadDirectoryIdentity(path);
        if (expected.ToString() != identity) throw new IOException("보관 폴더가 바뀌었습니다.");
        using var lease = new WindowsPathLease();
        using var source = lease.OpenDirectoryForMutation(path, expected, readSecurity: appDataRoot is not null);
        if (appDataRoot is not null) _ = LogFileCleanup.RequireAppOwner(source);
        lease.RenameIntoPinnedDirectory(source, destination);
    }

    internal static string DirectoryIdentity(string path, string? mountRoot = null, string? appDataRoot = null)
    {
        if (Attributes(path) is not { } type || (type & FileAttributes.Directory) == 0)
            throw new IOException("폴더의 소유 또는 파일 시스템을 확인할 수 없습니다.");
        LogFileCleanup.CheckUninstallMount(mountRoot, path, directory: true);
        return LogFileCleanup.UninstallDirectoryIdentity(path, appDataRoot);
    }

    internal static void DeleteEmptyDirectory(string path, string identity, string? mountRoot = null, string? appDataRoot = null)
    {
        if (Attributes(path) is null) return;
        if (DirectoryIdentity(path, mountRoot, appDataRoot) != identity) throw new IOException("폴더가 바뀌었습니다.");
        LogFileCleanup.RemoveEmptyUninstallDirectory(path, identity, appDataRoot);
    }

    internal static void CheckDirectoryDeletion(string path, string identity, string? mountRoot, string? appDataRoot = null)
    {
        if (DirectoryIdentity(path, mountRoot, appDataRoot) != identity) throw new IOException("폴더가 바뀌었습니다.");
        if (!OperatingSystem.IsWindows()) return;
        var expected = WindowsPathLease.ReadDirectoryIdentity(path);
        if (expected.ToString() != identity) throw new IOException("폴더가 바뀌었습니다.");
        using var scope = new WindowsPathLease();
        using var handle = scope.OpenDirectoryForMutation(path, expected, readSecurity: appDataRoot is not null);
        if (appDataRoot is not null) _ = LogFileCleanup.RequireAppOwner(handle);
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
                throw new LogFileCleanup.BoundaryException("링크 또는 정션을 보존합니다. 실제 설치 폴더를 확인해 주세요.");
        }
        return attributes;
    }

    internal static bool IsBoundaryError(Exception error) => error is IOException or UnauthorizedAccessException or
        Win32Exception or ArgumentException or InvalidOperationException or InvalidDataException or
        System.Security.SecurityException or System.Text.Json.JsonException;
}
