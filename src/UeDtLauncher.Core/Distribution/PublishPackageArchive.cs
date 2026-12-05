using System.IO.Compression;

namespace UeDtLauncher;

public sealed record PublishPackagePlan(string PayloadRoot, int Files, long ExpandedBytes)
{
    public string? Build { get; init; }
    public string? Platform { get; init; }
    public string? Environment { get; init; }
    public string? Channel { get; init; }
    public string? EntryPoint { get; init; }
    public string? EntryPointWarning { get; init; }
    public string? Binary { get; init; }
    public IReadOnlyList<string> ExecutablePaths { get; init; } = [];
    public int DebugSymbolFiles { get; init; }
    public long DebugSymbolBytes { get; init; }
    public bool IncludesDebugSymbols { get; init; }
}

public static class PublishPackageArchive
{
    private sealed record Item(string Name, bool Directory, long Bytes, Func<Stream>? Open);
    internal sealed record Detection(string? Build, string? Platform, string? Environment, string? Channel, bool IncludeDebugSymbols,
        IReadOnlyDictionary<string, UploadBuildTrack>? BuildTracks = null, bool Required = true);

    public static Task<PublishPackagePlan> PrepareAsync(string source, ReleaseSidecar release, string? destination,
        CancellationToken token = default) => PrepareAsync(source, release, destination, null, token);

    internal static async Task<PublishPackagePlan> PrepareAsync(string source, ReleaseSidecar release, string? destination,
        Detection? detection, CancellationToken token = default)
    {
        if (destination is not null) LauncherSlotPaths.CheckWrite(destination);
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

        var layout = detection is null ? null : UnrealPackageBuild.Detect(items.Where(item => !item.Directory).Select(item => item.Name),
            detection.Build, detection.Platform, detection.Required);
        if (layout is not null)
        {
            ApplyBuild(release, layout, detection!);
            if (release.EntryPoint.Length == 0) release.EntryPoint = layout.EntryPoint;
        }
        var comparer = release.Platform == "windows-x64" ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var wrapper = release.Platform == "windows-x64" ? "Windows" : "Linux";
        var rootless = layout is not null ? layout.Root is null : folder || items.Any(item => !item.Directory && !item.Name.Contains('/'));
        var roots = items.Select(item => item.Name.Split('/')[0]).Distinct(comparer).Take(2).ToArray();
        if (!rootless && roots.Length != 1)
            throw new InvalidDataException("ZIP needs a single top-level folder or files at its root.");
        var root = rootless ? wrapper : layout?.Root ?? roots[0];
        var tree = new PackagePathTree(release.Platform);
        var entries = new Dictionary<string, Item>(StringComparer.Ordinal);
        long expanded = 0;
        long symbolBytes = 0;
        int symbolFiles = 0;
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            if (!rootless && !comparer.Equals(item.Name.Split('/')[0], root))
                throw new InvalidDataException("Unreal package contains entries outside its top-level folder.");
            var canonical = tree.Add(rootless ? root + "/" + item.Name : item.Name, item.Directory);
            if (layout?.Build == UnrealPackageBuild.Development && !item.Directory &&
                (item.Name.EndsWith(".debug", StringComparison.OrdinalIgnoreCase) || item.Name.EndsWith(".sym", StringComparison.OrdinalIgnoreCase)))
            {
                symbolFiles++;
                symbolBytes = checked(symbolBytes + item.Bytes);
                if (!detection!.IncludeDebugSymbols) continue;
            }
            entries.TryAdd(canonical.Path, item);
            expanded = checked(expanded + item.Bytes);
            if (expanded > limits.MaxExpandedBytes) throw new InvalidDataException("Expanded ZIP size limit exceeded.");
        }

        root = tree.Find(root)?.Path ?? throw new InvalidDataException("Package has no files.");
        string RequireFile(string path)
        {
            var entry = tree.Find(root + "/" + ReleaseSidecar.Relative(path));
            if (entry is not { Directory: false } || !entries.ContainsKey(entry.Path))
                throw new InvalidDataException("Required package file is missing: " + path);
            return entry.Path[(root.Length + 1)..];
        }
        release.EntryPoint = RequireFile(release.EntryPoint);
        var binary = layout is null ? null : RequireFile(layout.Binary);
        var executablePaths = release.ExecutablePaths.Select(RequireFile);
        release.ExecutablePaths = layout?.Platform == "linux-x64"
            ? executablePaths.Concat([release.EntryPoint, binary!]).Distinct(comparer).ToList()
            : executablePaths.ToList();
        if (release.HeroPath is not null) release.HeroPath = RequireFile(release.HeroPath);
        if (release.ThumbnailPath is not null) release.ThumbnailPath = RequireFile(release.ThumbnailPath);
        release.PayloadRoot = root;
        release.ValidateReleaseFields();
        var plan = new PublishPackagePlan(root, entries.Values.Count(item => !item.Directory), expanded)
        {
            Build = release.Build, Platform = release.Platform, Environment = release.Environment, Channel = release.Channel,
            EntryPoint = release.EntryPoint, Binary = binary, ExecutablePaths = release.ExecutablePaths.AsReadOnly(),
            EntryPointWarning = layout is null ? null : EntryPointWarning(release.EntryPoint, layout.EntryPoint, comparer),
            DebugSymbolFiles = symbolFiles, DebugSymbolBytes = symbolBytes,
            IncludesDebugSymbols = symbolFiles != 0 && detection!.IncludeDebugSymbols
        };
        if (destination is null) return plan;

        var path = Path.GetFullPath(destination);
        if (folder && IsWithinSource(source, path))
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

    internal static bool IsWithinSource(string source, string output)
    {
        var relative = Path.GetRelativePath(source, output);
        return !Path.IsPathRooted(relative) && relative.Split(Path.DirectorySeparatorChar)[0] != "..";
    }

    internal static string? ClassifyExistingZip(string source, ReleaseSidecar release, Detection detection)
    {
        using var zip = ZipFile.OpenRead(source);
        if (zip.Entries.Count > new ZipIntakeLimits().MaxFiles) throw new InvalidDataException("ZIP entry limit exceeded.");
        var layout = UnrealPackageBuild.Detect(zip.Entries.Select(PackagePathTree.Inspect)
            .Where(item => !item.Directory).Select(item => item.Path), detection.Build, detection.Platform, detection.Required);
        if (layout is null) return null;
        ApplyBuild(release, layout, detection);
        var windows = layout.Platform == "windows-x64";
        var comparer = windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var comparison = windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var prefix = release.PayloadRoot == "." ? "" : ReleaseSidecar.Relative(release.PayloadRoot) + "/";
        var root = layout.Root is null ? "" : layout.Root + "/";
        if (!windows)
        {
            var rootedBinary = root + layout.Binary;
            if (!rootedBinary.StartsWith(prefix, comparison))
                throw new CliArgumentException("The detected binary is outside --payload-root.");
            release.ExecutablePaths = release.ExecutablePaths.Concat([release.EntryPoint, rootedBinary[prefix.Length..]])
                .Distinct(comparer).ToList();
        }
        return EntryPointWarning(prefix + ReleaseSidecar.Relative(release.EntryPoint), root + layout.EntryPoint, comparer);
    }

    private static string? EntryPointWarning(string chosen, string inferred, StringComparer comparer) =>
        comparer.Equals(chosen, inferred) ? null : $"Using the specified entry point '{chosen}'. The detected default is '{inferred}'.";

    private static void ApplyBuild(ReleaseSidecar release, UnrealPackageBuild.Layout layout, Detection detection)
    {
        var track = UnrealPackageBuild.DefaultTrack(layout.Build);
        var configured = detection.BuildTracks?.GetValueOrDefault(layout.Build);
        release.Build = layout.Build;
        release.Platform = layout.Platform;
        release.Environment = detection.Environment ?? configured?.Environment ?? track.Environment;
        release.Channel = detection.Channel ?? configured?.Channel ?? track.Channel;
        if (UnrealPackageBuild.UsesGeneralTrack(release.Build, release.Environment, release.Channel))
            throw new CliArgumentException("Development packages cannot use prod/stable. Choose dev/beta or another restricted track.");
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
