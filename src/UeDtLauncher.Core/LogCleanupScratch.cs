using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

internal static partial class LogFileCleanup
{
    internal sealed record ScratchFolder(string Path, ScratchEntry[] Entries, long Bytes);

    internal sealed record ScratchEntry(string Path, LinuxFileAccess.Snapshot Stamp, bool IsDirectory);

    [SupportedOSPlatform("linux")]
    internal static ScratchFolder ReadApprovedScratch(string root, IReadOnlyDictionary<string, string?> approved)
    {
        if (HasProtectedComponent(root)) throw new BoundaryException("보호 위치의 미리보기 폴더는 보존합니다.");
        var folder = ReadScratch(root);
        if (folder.Entries.Length == 1) return folder;
        var bundle = Path.Combine(root, "ue-dt-server-rhel84");
        var manifest = folder.Entries.SingleOrDefault(entry => entry.Path == Path.Combine(bundle, "SHA256SUMS") && !entry.IsDirectory);
        if (manifest is null || manifest.Stamp.Size > 1024 * 1024) throw new IOException("Missing approved preview manifest.");
        byte[] contents;
        using (var file = OpenScratchFile(manifest))
        using (var buffer = new MemoryStream())
        {
            file.CopyTo(buffer);
            contents = buffer.ToArray();
        }
        var digest = Convert.ToHexString(SHA256.HashData(contents)).ToLowerInvariant();
        if (!approved.TryGetValue(digest, out var configHash)) throw new IOException("Unknown preview bundle.");
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal) { [manifest.Path] = digest };
        foreach (var line in Encoding.ASCII.GetString(contents).TrimEnd('\r', '\n').Split('\n'))
        {
            var match = BundleEntryName().Match(line.TrimEnd('\r'));
            if (!match.Success || match.Groups[2].Value.Split('/').Any(part => part is "" or "." or "..") ||
                !hashes.TryAdd(Path.Combine(bundle, match.Groups[2].Value), match.Groups[1].Value))
                throw new IOException("Invalid approved preview manifest.");
        }
        if (new[] { "dt-setup.sh", "update-site.py", "server-linux-x64/UeDtLauncher.DistributionServer",
                "linux-x64/UeDtLauncher" }.Any(name => !hashes.ContainsKey(Path.Combine(bundle, name))))
            throw new IOException("Incomplete candidate manifest.");
        var optionalConfig = Path.Combine(bundle, "company-dt-setup.conf");
        if (configHash is not null && folder.Entries.Any(entry => entry.Path == optionalConfig))
            if (!hashes.TryAdd(optionalConfig, configHash)) throw new IOException("Duplicate preview configuration.");

        var directories = new HashSet<string>(StringComparer.Ordinal) { root };
        foreach (var path in hashes.Keys)
            for (var parent = Path.GetDirectoryName(path)!; directories.Add(parent); parent = Path.GetDirectoryName(parent)!) { }
        if (!directories.SetEquals(folder.Entries.Where(entry => entry.IsDirectory).Select(entry => entry.Path)) ||
            !hashes.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(folder.Entries.Where(entry => !entry.IsDirectory).Select(entry => entry.Path)))
            throw new IOException("Unexpected preview contents.");
        foreach (var entry in folder.Entries.Where(entry => !entry.IsDirectory))
        {
            using var file = OpenScratchFile(entry);
            if (!Convert.ToHexString(SHA256.HashData(file)).Equals(hashes[entry.Path], StringComparison.OrdinalIgnoreCase) ||
                LinuxFileAccess.InspectSnapshot(file.SafeFileHandle) != entry.Stamp)
                throw new IOException("Preview contents changed.");
        }
        return folder;
    }

    [SupportedOSPlatform("linux")]
    private static FileStream OpenScratchFile(ScratchEntry entry)
    {
        var file = LinuxFileAccess.OpenRegularRead(entry.Path);
        if (LinuxFileAccess.InspectSnapshot(file.SafeFileHandle) == entry.Stamp) return file;
        file.Dispose();
        throw new IOException("Preview contents changed.");
    }

    [SupportedOSPlatform("linux")]
    private static ScratchFolder ReadScratch(string root)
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
                if (entries.Count >= 4096) throw new IOException("The temporary folder exceeds the cleanup scan limit.");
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

    private static Result DeleteScratch(ScratchFolder folder, Action<string>? beforeQuarantine)
    {
        if (!OperatingSystem.IsLinux()) return new(0, 0, 0, folder.Entries.Length);
        var parent = Path.GetDirectoryName(folder.Path)!;
        var name = Path.GetFileName(folder.Path);
        var holdingName = ".uedt-log-clean-" + Guid.NewGuid().ToString("N");
        try
        {
            if (!ReadScratch(folder.Path).Entries.SequenceEqual(folder.Entries))
                return new(0, 0, 0, folder.Entries.Length);
            using var origin = OpenLinuxDirectory(parent);
            if (mkdirat(origin, holdingName, 0x1c0) != 0) return new(0, 0, 0, folder.Entries.Length);
            try
            {
                using var holding = OpenQuarantine(origin, holdingName);
                if (renameat2(origin, name, holding, name, 1) != 0) return new(0, 0, 0, folder.Entries.Length);
                var staged = Path.Combine(parent, holdingName, name);
                var removedRoot = false;
                var retainedChild = false;
                try
                {
                    var result = DeleteStagedScratch(folder, staged, holding, beforeQuarantine, () => retainedChild = true);
                    removedRoot = result.Removed == folder.Entries.Length;
                    return result;
                }
                finally
                {
                    if (!removedRoot && (retainedChild || renameat2(holding, name, origin, name, 1) != 0))
                        Console.Error.WriteLine("보관한 폴더를 확인하세요. " + Display(staged));
                }
            }
            finally { _ = unlinkat(origin, holdingName, 0x200); }
        }
        catch (Exception error) when (Inaccessible(error)) { return new(0, 0, 0, folder.Entries.Length); }
    }

    [SupportedOSPlatform("linux")]
    private static Result DeleteStagedScratch(ScratchFolder folder, string staged, SafeFileHandle holding,
        Action<string>? beforeQuarantine, Action retained)
    {
        var actual = ReadScratch(staged).Entries;
        if (actual.Length != folder.Entries.Length) return new(0, 0, 0, folder.Entries.Length);
        using var lease = new LogCleanupLinuxLease();
        using var opened = new FileBatch();
        var directories = new Dictionary<string, SafeFileHandle>(StringComparer.Ordinal);
        for (var index = 0; index < actual.Length; index++)
        {
            var expected = folder.Entries[index];
            var entry = actual[index];
            var stamp = expected.Stamp;
            if (index == 0)
                stamp = stamp with { ChangedSeconds = entry.Stamp.ChangedSeconds, ChangedNanoseconds = entry.Stamp.ChangedNanoseconds };
            if (entry.Path != staged + expected.Path[folder.Path.Length..] || entry.IsDirectory != expected.IsDirectory || entry.Stamp != stamp)
                return new(0, 0, 0, folder.Entries.Length);
            var parent = index == 0 ? holding : directories[Path.GetDirectoryName(entry.Path)!];
            var handle = OpenAt(parent, Path.GetFileName(entry.Path), entry.IsDirectory ? DirectoryOnly : NonBlocking);
            opened.Handles.Add(handle);
            if (LinuxFileAccess.InspectSnapshot(handle) != stamp) return new(0, 0, 0, folder.Entries.Length);
            if (entry.IsDirectory) directories.Add(entry.Path, handle);
            else lease.Acquire(handle);
        }
        // Directory change times also detect a child added or replaced during the
        // admission pass. Recheck the entire staged tree before deleting an entry.
        if (actual.Where((entry, index) => LinuxFileAccess.InspectSnapshot(opened.Handles[index]) != entry.Stamp ||
            !entry.IsDirectory && !LogCleanupLinuxLease.Held(opened.Handles[index])).Any())
            return new(0, 0, 0, folder.Entries.Length);
        var removed = 0;
        var freed = 0L;
        for (var index = actual.Length - 1; index >= 0; index--)
        {
            var entry = actual[index];
            var parent = index == 0 ? holding : directories[Path.GetDirectoryName(entry.Path)!];
            var handle = opened.Handles[index];
            // Removing an approved child changes its parent's directory metadata.
            // The retained descriptor still supplies the approved directory identity.
            var expected = entry.IsDirectory ? LinuxFileAccess.InspectSnapshot(handle) : entry.Stamp;
            try
            {
                if (!MoveAndDelete(parent, entry.Path, handle, expected, entry.IsDirectory, beforeQuarantine, retained)) break;
            }
            catch (Exception error) when (Inaccessible(error)) { break; }
            removed++;
            if (!entry.IsDirectory) freed += entry.Stamp.Size;
        }
        return new(removed, freed, 0, folder.Entries.Length - removed);
    }

    [GeneratedRegex(@"\A([a-f0-9]{64})  ([A-Za-z0-9_.+/-]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex BundleEntryName();
}
