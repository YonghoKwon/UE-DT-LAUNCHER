namespace UeDtLauncher;

// Compare each directory with the other's ancestors. An ordinary common
// container such as / or the account home does not make two siblings overlap.
internal sealed record LogDirectoryIdentity(WindowsPathLease.FileIdentity? Directory,
    HashSet<WindowsPathLease.FileIdentity> Ancestors)
{
    internal bool IsInside(LogDirectoryIdentity other) =>
        other.Directory is { } parent && Ancestors.Contains(parent);

    internal bool Overlaps(LogDirectoryIdentity other) => IsInside(other) || other.IsInside(this);

    internal static LogDirectoryIdentity Read(string path)
    {
        var identities = new HashSet<WindowsPathLease.FileIdentity>();
        WindowsPathLease.FileIdentity? leaf = null;
        var directory = new DirectoryInfo(path);
        for (DirectoryInfo? part = directory; part is not null; part = part.Parent)
        {
            if (OperatingSystem.IsLinux())
            {
                using var opened = LinuxFileAccess.OpenDirectoryForIdentity(part.FullName);
                if (opened is null) continue;
                var first = LinuxFileAccess.Inspect(opened);
                var identity = new WindowsPathLease.FileIdentity(first.Device, first.Inode, 0);
                if (ReferenceEquals(part, directory)) leaf = identity;
                if (!identities.Add(identity)) continue;
                // Opened parents include the actual ancestry of a symlink target.
                // The lexical walk also preserves containment of configured names.
                using var initial = LinuxFileAccess.OpenDirectoryForIdentity("..", opened);
                var current = initial;
                try
                {
                    while (current is not null)
                    {
                        var info = LinuxFileAccess.Inspect(current);
                        if (!identities.Add(new(info.Device, info.Inode, 0))) break;
                        var next = LinuxFileAccess.OpenDirectoryForIdentity("..", current);
                        if (!ReferenceEquals(current, initial)) current.Dispose();
                        current = next;
                    }
                }
                finally { if (!ReferenceEquals(current, initial)) current?.Dispose(); }
            }
            else if (OperatingSystem.IsWindows() && WindowsPathLease.InspectDirectoryIdentity(part.FullName) is { } id)
            {
                if (ReferenceEquals(part, directory)) leaf = id;
                identities.Add(id);
            }
        }
        return new(leaf, identities);
    }
}
