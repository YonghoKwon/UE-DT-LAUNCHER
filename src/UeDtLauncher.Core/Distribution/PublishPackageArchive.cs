using System.IO.Compression;

namespace UeDtLauncher;

public sealed record PublishPackagePlan(string PayloadRoot, int Files, long ExpandedBytes);

public static class PublishPackageArchive
{
    private sealed record Item(string Name, bool Directory, long Bytes, Func<Stream>? Open);

    public static async Task<PublishPackagePlan> PrepareAsync(string source, ReleaseSidecar release, string? destination,
        CancellationToken token = default)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var volume = Path.GetPathRoot(source)!;
        _ = SafePath.ResolveInsideChecked(volume, Path.GetRelativePath(volume, source));
        var folder = Directory.Exists(source);
        if (!folder && (!File.Exists(source) || !source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Source must be a UE folder or ZIP archive.");
        using var zip = folder ? null : ZipFile.OpenRead(source);
        var limits = new ZipIntakeLimits();
        if (zip is not null && zip.Entries.Count > limits.MaxFiles) throw new InvalidDataException("ZIP entry limit exceeded.");
        var items = folder ? ReadFolder(source, limits.MaxFiles).ToList() : zip!.Entries.Select(entry =>
        {
            var item = PackagePathTree.Inspect(entry);
            return new Item(item.Path, item.Directory, entry.Length, item.Directory ? null : entry.Open);
        }).ToList();

        var comparer = release.Platform == "windows-x64" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var wrapper = release.Platform == "windows-x64" ? "Windows" : "Linux";
        var rootless = folder || items.Any(item => !item.Directory && !item.Name.Contains('/'));
        var roots = items.Select(item => item.Name.Split('/')[0]).Distinct(comparer).Take(2).ToArray();
        if (!rootless && roots.Length != 1)
            throw new InvalidDataException("ZIP needs a single top-level folder or files at its root.");
        var root = rootless ? wrapper : roots[0];
        var tree = new PackagePathTree(release.Platform);
        var entries = new Dictionary<string, Item>(StringComparer.Ordinal);
        long expanded = 0;
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            var canonical = tree.Add(rootless ? root + "/" + item.Name : item.Name, item.Directory);
            entries.TryAdd(canonical.Path, item);
            expanded = checked(expanded + item.Bytes);
            if (expanded > limits.MaxExpandedBytes) throw new InvalidDataException("Expanded ZIP size limit exceeded.");
        }

        root = tree.Find(root)?.Path ?? throw new InvalidDataException("Package has no files.");
        string RequireFile(string path)
        {
            var entry = tree.Find(root + "/" + ReleaseSidecar.Relative(path));
            if (entry is not { Directory: false }) throw new InvalidDataException("Required package file is missing: " + path);
            return entry.Path[(root.Length + 1)..];
        }
        release.EntryPoint = RequireFile(release.EntryPoint);
        release.ExecutablePaths = release.ExecutablePaths.Select(RequireFile).ToList();
        if (release.HeroPath is not null) release.HeroPath = RequireFile(release.HeroPath);
        if (release.ThumbnailPath is not null) release.ThumbnailPath = RequireFile(release.ThumbnailPath);
        release.PayloadRoot = root;
        var plan = new PublishPackagePlan(root, entries.Values.Count(item => !item.Directory), expanded);
        if (destination is null) return plan;

        var path = Path.GetFullPath(destination);
        if (folder && Path.GetRelativePath(source, path).Split(Path.DirectorySeparatorChar)[0] != "..")
            throw new InvalidDataException("Package work directory must be outside the source folder.");
        IntakeDiskSpace.Require(Path.GetDirectoryName(path)!, IntakeDiskSpace.Estimate(expanded));
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous);
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, item) in entries.OrderBy(row => row.Key, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var entry = archive.CreateEntry(item.Directory ? name + "/" : name, CompressionLevel.Fastest);
                if (item.Directory) continue;
                await using var input = item.Open!();
                await using var file = entry.Open();
                var buffer = new byte[128 * 1024];
                long actual = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, token)) != 0)
                {
                    actual = checked(actual + read);
                    if (actual > item.Bytes) throw new InvalidDataException("Package source changed during packaging.");
                    await file.WriteAsync(buffer.AsMemory(0, read), token);
                }
                if (actual != item.Bytes) throw new InvalidDataException("Package source changed during packaging.");
            }
        }
        output.Flush(flushToDisk: true);
        return plan;
    }

    private static IEnumerable<Item> ReadFolder(string root, int limit)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        var count = 0;
        while (pending.TryPop(out var directory))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory).Order(StringComparer.Ordinal))
            {
                if (++count > limit) throw new InvalidDataException("Package entry limit exceeded.");
                var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                _ = SafePath.ResolveInsideChecked(root, relative);
                var file = new FileInfo(path);
                var child = file.Attributes.HasFlag(FileAttributes.Directory);
                if (child) pending.Push(path);
                yield return new(relative, child, child ? 0 : file.Length,
                    child ? null : () => File.OpenRead(SafePath.ResolveInsideChecked(root, relative)));
            }
        }
    }
}
