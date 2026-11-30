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

    private static long Measure(string scanPath, string logicalPath, string? mount, Dictionary<string, long>? releaseBytes)
    {
        var pending = new Stack<DirectoryFrame>();
        long bytes = 0;
        try
        {
            Push(scanPath, logicalPath, null);
            while (pending.TryPeek(out var parent))
            {
                if (!parent.Entries.MoveNext())
                {
                    pending.Pop().Dispose();
                    continue;
                }

                var entry = parent.Entries.Current;
                var path = Path.Combine(parent.ScanPath, entry.Name);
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
        }
        finally
        {
            while (pending.TryPop(out var frame)) frame.Dispose();
        }
        return bytes;

        void Push(string path, string logical, string? release)
        {
            if (OpenDirectory(path) is not { } handle) return;
            var pushed = false;
            try
            {
                if (mount is not null && AuthorityDisk.LinuxMountId((int)handle.DangerousGetHandle()) != mount) return;
                var anchored = ScanPath(handle, path);
                if (releaseBytes?.ContainsKey(logical) == true) release = logical;
                pending.Push(new DirectoryFrame(handle, anchored, logical, release));
                pushed = true;
            }
            finally
            {
                if (!pushed) handle.Dispose();
            }
        }
    }

    private static SafeFileHandle? OpenDirectory(string path) => OperatingSystem.IsWindows()
        ? MaintenanceStorage.OpenUsageDirectory(path) : AuthorityDisk.OpenUsageEntry(path, directory: true);

    private static string ScanPath(SafeFileHandle handle, string path) => OperatingSystem.IsLinux()
        ? FormattableString.Invariant($"/proc/self/fd/{(int)handle.DangerousGetHandle()}") : path;

    private sealed class DirectoryFrame(SafeFileHandle handle, string scanPath, string logicalPath, string? releasePath) : IDisposable
    {
        internal SafeFileHandle Handle { get; } = handle;
        internal string ScanPath { get; } = scanPath;
        internal string LogicalPath { get; } = logicalPath;
        internal string? ReleasePath { get; } = releasePath;
        internal IEnumerator<FileSystemInfo> Entries { get; } = new DirectoryInfo(scanPath).EnumerateFileSystemInfos("*", Options).GetEnumerator();

        public void Dispose()
        {
            Entries.Dispose();
            Handle.Dispose();
        }
    }
}
