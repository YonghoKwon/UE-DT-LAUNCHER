using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static class OverviewExportPath
{
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    internal static void RequireOutside(EnrollmentDirectory destination, string requestedPath, IEnumerable<string> protectedRoots)
    {
        var roots = protectedRoots.Select(Path.TrimEndingDirectorySeparator).Distinct(IntakeJobs.PathComparer).ToArray();
        if (roots.Any(root => Contains(root, requestedPath))) throw Protected();
        var name = Path.GetFileName(requestedPath);
        if (OperatingSystem.IsWindows())
        {
            var target = Path.Combine(MaintenanceStorage.WindowsFinalPath(destination.Handle), name);
            foreach (var root in roots)
            {
                using var directory = OpenExistingAncestor(root, out var relative);
                var protectedPath = Path.GetFullPath(Path.Combine(MaintenanceStorage.WindowsFinalPath(directory.Handle), relative));
                if (Contains(protectedPath, target)) throw Protected();
            }
        }
        else if (OperatingSystem.IsLinux()) RequireOutsideLinux(destination, name, roots);
        else throw new PlatformNotSupportedException();
    }

    [SupportedOSPlatform("linux")]
    private static void RequireOutsideLinux(EnrollmentDirectory destination, string name, string[] roots)
    {
        var mounts = File.ReadLines("/proc/self/mountinfo").Select(ParseMount).ToDictionary(mount => mount.Id);
        var parent = OpenedLocation(destination.Handle, mounts);
        var target = parent with { Visible = Path.Combine(parent.Visible, name), Backing = Path.Combine(parent.Backing, name) };
        var identity = LinuxFileAccess.Inspect(destination.Handle);
        foreach (var root in roots)
        {
            using var directory = OpenExistingAncestor(root, out var relative);
            var ancestor = OpenedLocation(directory.Handle, mounts);
            var source = ancestor with { Visible = Path.GetFullPath(Path.Combine(ancestor.Visible, relative)),
                Backing = Path.GetFullPath(Path.Combine(ancestor.Backing, relative)) };
            var protectedIdentity = LinuxFileAccess.Inspect(directory.Handle);
            if ((relative == "." && identity.Device == protectedIdentity.Device && identity.Inode == protectedIdentity.Inode) ||
                Contains(source.Visible, target.Visible) || Encloses(source.Mount.Device, source.Backing, target))
                throw Protected();

            // A bind alias of a subdirectory on a nested mount may not share the installation root's device.
            if (mounts.Values.Any(mount => Contains(source.Visible, mount.Target) && Encloses(mount.Device, mount.Root, target)))
                throw Protected();
        }
    }

    private static bool Encloses(string device, string path, LinuxLocation candidate) =>
        candidate.Mount.Device == device && Contains(path, candidate.Backing);

    private static bool Contains(string root, string path) =>
        string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(path), PathComparison) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, PathComparison);

    private static LinuxLocation OpenedLocation(SafeFileHandle handle, IReadOnlyDictionary<string, LinuxMount> mounts)
    {
        var descriptor = (int)handle.DangerousGetHandle();
        var visible = new DirectoryInfo(FormattableString.Invariant($"/proc/self/fd/{descriptor}")).LinkTarget;
        if (visible is null || !mounts.TryGetValue(AuthorityDisk.LinuxMountId(descriptor), out var mount) ||
            !Contains(mount.Target, visible))
            throw new IOException("Cannot resolve the opened directory's filesystem location.");
        return new(mount, visible, Path.GetFullPath(Path.Combine(mount.Root, Path.GetRelativePath(mount.Target, visible))));
    }

    private static LinuxMount ParseMount(string line)
    {
        var fields = line.Split(' ');
        return new(fields[0], fields[2], Unescape(fields[3]), Unescape(fields[4]));
    }

    private static string Unescape(string value) => Regex.Replace(value, @"\\([0-7]{3})",
        match => ((char)Convert.ToInt32(match.Groups[1].Value, 8)).ToString());

    private static EnrollmentDirectory OpenExistingAncestor(string path, out string relative)
    {
        var resolved = ResolveDirectory(path);
        var ancestor = resolved;
        while (!Directory.Exists(ancestor))
            ancestor = Path.GetDirectoryName(ancestor) ?? throw new IOException("Cannot resolve the protected folder location.");
        relative = Path.GetRelativePath(ancestor, resolved);
        return EnrollmentDirectory.Open(ancestor);
    }

    private static string ResolveDirectory(string path)
    {
        var root = Path.GetPathRoot(path)!;
        var current = root;
        foreach (var part in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = new DirectoryInfo(Path.Combine(current, part));
            current = next.LinkTarget is null ? next.FullName : next.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
        }
        return current;
    }

    private static ReleaseMaintenanceException Protected() =>
        new("overview-output-path", "설정·키·저장소 밖의 새 파일을 선택하세요.");

    private sealed record LinuxMount(string Id, string Device, string Root, string Target);
    private sealed record LinuxLocation(LinuxMount Mount, string Visible, string Backing);
}
