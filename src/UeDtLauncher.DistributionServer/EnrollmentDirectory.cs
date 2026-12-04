using Microsoft.Win32.SafeHandles;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

/// <summary>Keeps request operations on the directories that were opened without following links.</summary>
internal sealed class EnrollmentDirectory(string fullPath, IReadOnlyList<SafeFileHandle> handles) : IDisposable
{
    internal SafeFileHandle Handle => handles[^1];
    internal string FullPath => fullPath;
    internal string PathOnHandle => VisiblePath(Handle, fullPath);

    internal string Identity
    {
        get
        {
            if (!OperatingSystem.IsLinux()) return MaintenanceStorage.DirectoryIdentity(fullPath);
            var file = LinuxFileAccess.Inspect(Handle);
            return $"linux:{unchecked((long)file.Device)}:{unchecked((long)file.Inode)}";
        }
    }

    internal static EnrollmentDirectory Open(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath)!;
        var directories = new List<SafeFileHandle>();
        try
        {
            directories.Add(OpenHandle(root));
            var prefix = root;
            foreach (var segment in fullPath[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                directories.Add(OpenHandle(Path.Combine(VisiblePath(directories[^1], prefix), segment)));
                prefix = Path.Combine(prefix, segment);
            }
            return new(fullPath, directories);
        }
        catch
        {
            foreach (var handle in directories) handle.Dispose();
            throw;
        }
    }

    internal EnrollmentDirectory OpenChild(string name)
        => new(Path.Combine(fullPath, name), [OpenHandle(Entry(name))]);

    internal string Entry(string name) => Path.Combine(PathOnHandle, name);

    internal FileStream OpenFile(string name, bool forRename = false) => OperatingSystem.IsLinux()
        ? LinuxFileAccess.OpenRegularRead(Entry(name))
        : AuthorityDisk.OpenWindowsEnrollmentFile(Entry(name), forRename);

    private static SafeFileHandle OpenHandle(string path)
    {
        var handle = OperatingSystem.IsLinux() ? AuthorityDisk.OpenUsageEntry(path, directory: true)
            : MaintenanceStorage.OpenUsageDirectory(path);
        return handle ?? throw new IOException("Enrollment directory is missing or linked.");
    }

    private static string VisiblePath(SafeFileHandle handle, string fullPath) => OperatingSystem.IsLinux()
        ? FormattableString.Invariant($"/proc/self/fd/{(int)handle.DangerousGetHandle()}")
        : fullPath;

    public void Dispose()
    {
        for (var index = handles.Count - 1; index >= 0; index--) handles[index].Dispose();
    }
}
