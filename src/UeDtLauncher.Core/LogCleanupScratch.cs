using System.Runtime.Versioning;

namespace UeDtLauncher;

internal static partial class LogFileCleanup
{
    internal sealed record ScratchFolder(string Path, ScratchEntry[] Entries, long Bytes);

    internal sealed record ScratchEntry(string Path, LinuxFileAccess.Snapshot Stamp, bool IsDirectory);

    [SupportedOSPlatform("linux")]
    internal static ScratchFolder ReadScratch(string root)
    {
        var entries = new List<ScratchEntry>();
        using var parent = OpenLinuxDirectory(Path.GetDirectoryName(root)!);
        var device = LinuxFileAccess.Inspect(parent).Device;
        Walk(root);
        return new(root, entries.ToArray(), entries.Where(entry => !entry.IsDirectory).Sum(entry => entry.Stamp.Size));

        void Walk(string path)
        {
            if (entries.Count >= 4096) throw new IOException("The temporary folder exceeds the cleanup scan limit.");
            using var directory = OpenLinuxDirectory(path);
            var info = LinuxFileAccess.InspectSnapshot(directory);
            if (info.Identity.Device != device || IsLinuxMount(path))
                throw new IOException("The temporary folder contains a mount.");
            entries.Add(new(path, info, true));
            foreach (var child in Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
            {
                if (path == root && Path.GetFileName(child) != "ue-dt-server-rhel84")
                    throw new IOException("Unexpected temporary folder contents.");
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || IsLinuxMount(child))
                    throw new IOException("The temporary folder contains a link or mount.");
                if ((attributes & FileAttributes.Directory) != 0) Walk(child);
                else
                {
                    var item = ReadItem(child);
                    entries.Add(new(child, (LinuxFileAccess.Snapshot)item.File, false));
                }
            }
        }
    }

    private static bool IsLinuxMount(string path)
    {
        var encoded = path.Replace("\\", "\\134", StringComparison.Ordinal).Replace(" ", "\\040", StringComparison.Ordinal)
            .Replace("\t", "\\011", StringComparison.Ordinal).Replace("\n", "\\012", StringComparison.Ordinal);
        return File.ReadLines("/proc/self/mountinfo").Any(line => line.Split(' ', 6).ElementAtOrDefault(4) == encoded);
    }

    private static Result DeleteScratch(ScratchFolder folder)
    {
        if (!OperatingSystem.IsLinux()) return new(0, 0, 0, folder.Entries.Length);
        try
        {
            if (!ReadScratch(folder.Path).Entries.SequenceEqual(folder.Entries))
                return new(0, 0, 0, folder.Entries.Length);
        }
        catch (Exception error) when (Inaccessible(error)) { return new(0, 0, 0, folder.Entries.Length); }
        var removed = 0;
        var freed = 0L;
        foreach (var entry in folder.Entries.Reverse())
        {
            try
            {
                var parent = Path.GetDirectoryName(entry.Path)!;
                if (entry.IsDirectory)
                {
                    using var directory = OpenLinuxDirectory(entry.Path);
                    using var owner = OpenLinuxDirectory(parent);
                    using var current = OpenAt(owner, Path.GetFileName(entry.Path), DirectoryOnly);
                    var identity = LinuxFileAccess.Inspect(directory);
                    if (identity != entry.Stamp.Identity || LinuxFileAccess.Inspect(current) != identity ||
                        IsLinuxMount(entry.Path) || unlinkat(owner, Path.GetFileName(entry.Path), 0x200) != 0)
                        continue;
                }
                else
                {
                    using var binding = new LinuxDirectory(parent);
                    using var file = binding.Open(entry.Path, delete: true);
                    var current = binding.Read(entry.Path, file);
                    if (!Equals(current.File, entry.Stamp) || !binding.Delete(current, file)) continue;
                    freed += current.Bytes;
                }
                removed++;
            }
            catch (Exception error) when (Inaccessible(error)) { }
        }
        return new(removed, freed, 0, folder.Entries.Length - removed);
    }
}
