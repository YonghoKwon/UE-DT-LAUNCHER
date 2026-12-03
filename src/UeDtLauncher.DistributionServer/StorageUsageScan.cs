using Microsoft.Win32.SafeHandles;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static class StorageUsageScan
{
    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    };

    internal static StorageDirectoryUsage[] Read(string root, IReadOnlyList<string> areas, Dictionary<string, long>? releaseBytes)
    {
        root = Path.GetFullPath(root);
        using var rootHandle = OpenDirectory(root) ?? throw new IOException("Storage usage root is unavailable.");
        var mount = OperatingSystem.IsLinux() ? AuthorityDisk.LinuxMountId((int)rootHandle.DangerousGetHandle()) : null;
        var scanRoot = ScanPath(rootHandle, root);
        return areas.Select(name => new StorageDirectoryUsage(name, Measure(Path.Combine(scanRoot, name), Path.Combine(root, name),
            mount, name == "releases" ? releaseBytes : null))).ToArray();
    }

    internal static (long Bytes, int Unreadable, int OtherMounts) ReadTree(string root, Dictionary<string, long> releaseBytes,
        Dictionary<string, long> areas, CancellationToken token)
    {
        using var rootHandle = OpenDirectory(root) ?? throw new IOException("Storage usage root is unavailable.");
        var mount = OperatingSystem.IsLinux() ? AuthorityDisk.LinuxMountId((int)rootHandle.DangerousGetHandle()) : null;
        var unreadable = 0;
        var otherMounts = 0;
        var bytes = Measure(ScanPath(rootHandle, root), root, mount, releaseBytes, areas, () => unreadable++,
            () => otherMounts++, token);
        return (bytes, unreadable, otherMounts);
    }

    private static long Measure(string scanPath, string logicalPath, string? mount, Dictionary<string, long>? releaseBytes,
        Dictionary<string, long>? areas = null, Action? unreadable = null, Action? otherMount = null, CancellationToken token = default)
    {
        var pending = new Stack<DirectoryFrame>();
        long bytes = 0;
        try
        {
            Push(scanPath, logicalPath, null);
            while (pending.TryPeek(out var parent))
            {
                token.ThrowIfCancellationRequested();
                if (!Advance(parent))
                {
                    pending.Pop().Dispose();
                    if (pending.Count == 1 && areas?.ContainsKey(parent.LogicalPath) == true)
                        areas[parent.LogicalPath] = bytes - parent.StartBytes;
                    continue;
                }

                var entry = parent.Entries.Current;
                var path = Path.Combine(parent.ScanPath, entry.Name);
                try
                {
                    if (entry is DirectoryInfo)
                    {
                        Push(path, Path.Combine(parent.LogicalPath, entry.Name), parent.ReleasePath);
                        continue;
                    }

                    var length = mount is not null
                        ? AuthorityDisk.UnlinkedFileLength(path, mount) : MaintenanceStorage.UnlinkedFileLength(path);
                    bytes = checked(bytes + length);
                    if (parent.ReleasePath is { } release)
                        releaseBytes![release] = checked(releaseBytes[release] + length);
                }
                catch (Exception error) when (unreadable is not null && IsReadFailure(error)) { unreadable(); }
            }
        }
        finally
        {
            while (pending.TryPop(out var frame)) frame.Dispose();
        }
        return bytes;

        bool Advance(DirectoryFrame frame)
        {
            try { return frame.Entries.MoveNext(); }
            catch (Exception error) when (pending.Count > 1 && unreadable is not null && IsReadFailure(error))
            {
                unreadable();
                return false;
            }
        }

        void Push(string path, string logical, string? release)
        {
            // For an overview, the first path is already pinned by the caller.
            var handle = areas is not null && pending.Count == 0 && OperatingSystem.IsLinux()
                ? OpenDirectory(Path.Combine(path, ".")) : OpenDirectory(path);
            if (handle is null) return;
            var pushed = false;
            try
            {
                if (mount is not null && AuthorityDisk.LinuxMountId((int)handle.DangerousGetHandle()) != mount)
                {
                    otherMount?.Invoke();
                    return;
                }
                var anchored = ScanPath(handle, path);
                if (releaseBytes?.ContainsKey(logical) == true) release = logical;
                pending.Push(new DirectoryFrame(handle, anchored, logical, release, bytes));
                pushed = true;
            }
            finally
            {
                if (!pushed) handle.Dispose();
            }
        }
    }

    private static bool IsReadFailure(Exception error) => error is IOException or UnauthorizedAccessException;

    private static SafeFileHandle? OpenDirectory(string path) => OperatingSystem.IsWindows()
        ? MaintenanceStorage.OpenUsageDirectory(path) : AuthorityDisk.OpenUsageEntry(path, directory: true);

    private static string ScanPath(SafeFileHandle handle, string path) => OperatingSystem.IsLinux()
        ? FormattableString.Invariant($"/proc/self/fd/{(int)handle.DangerousGetHandle()}") : path;

    private sealed class DirectoryFrame(SafeFileHandle handle, string scanPath, string logicalPath, string? releasePath, long startBytes) : IDisposable
    {
        internal SafeFileHandle Handle { get; } = handle;
        internal string ScanPath { get; } = scanPath;
        internal string LogicalPath { get; } = logicalPath;
        internal string? ReleasePath { get; } = releasePath;
        internal long StartBytes { get; } = startBytes;
        internal IEnumerator<FileSystemInfo> Entries { get; } = new DirectoryInfo(scanPath).EnumerateFileSystemInfos("*", Options).GetEnumerator();

        public void Dispose()
        {
            Entries.Dispose();
            Handle.Dispose();
        }
    }
}
