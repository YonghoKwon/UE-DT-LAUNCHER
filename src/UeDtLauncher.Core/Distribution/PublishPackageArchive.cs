using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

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
    [JsonIgnore]
    internal IReadOnlyList<DuplicateZipFile> DuplicateFiles { get; init; } = [];
}

internal sealed record DuplicateZipFile(string Path, int Count);

public static class PublishPackageArchive
{
    private sealed record Item(string Name, bool Directory, long Bytes, Func<Stream>? Open, ZipArchiveEntry? ZipEntry = null);
    internal sealed record Detection(string? Build, string? Platform, string? Environment, string? Channel, bool IncludeDebugSymbols,
        IReadOnlyDictionary<string, UploadBuildTrack>? BuildTracks = null, bool Required = true);

    public static Task<PublishPackagePlan> PrepareAsync(string source, ReleaseSidecar release, string? destination,
        CancellationToken token = default) => PrepareAsync(source, release, destination, null, token);

    internal static async Task<PublishPackagePlan> PrepareAsync(string source, ReleaseSidecar release, string? destination,
        Detection? detection, CancellationToken token = default, IProgress<PackageWorkProgress>? progress = null)
    {
        if (destination is not null) LauncherSlotPaths.CheckWrite(destination);
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var volume = Path.GetPathRoot(source)!;
        _ = SafePath.ResolveInsideChecked(volume, Path.GetRelativePath(volume, source));
        var folder = Directory.Exists(source);
        if (!folder && (!File.Exists(source) || !source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("Source must be a UE folder or ZIP archive.");
        var limits = new ZipIntakeLimits();
        if (!folder && new FileInfo(source).Length > limits.MaxZipBytes)
            throw new InvalidDataException("ZIP 파일 크기 상한을 넘습니다.");
        using var zip = folder ? null : ZipFile.OpenRead(source);
        var duplicates = new List<DuplicateZipFile>();
        var items = zip is null ? ReadFolder(source, limits.MaxFiles).ToList() :
            await ReadZipAsync(zip, limits, duplicates, progress, token);
        if (zip is null)
        {
            var bytes = items.Sum(item => item.Bytes);
            progress?.Report(new("scan", 0, bytes, 0));
            if (bytes > limits.MaxExpandedBytes) throw new InvalidDataException("압축 해제 크기 상한을 넘습니다.");
            progress?.Report(new("scan", bytes, bytes, 0));
        }

        var files = items.Where(item => !item.Directory).Select(item => item.Name);
        // Windows binary aliases are checked by the path tree after build detection establishes the target platform.
        var windowsCandidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (zip is not null && detection is not null)
            files = files.Where(name => UnrealPackageBuild.Candidate(name)?.Platform != "windows-x64" || windowsCandidates.Add(name));
        var layout = detection is null ? null : UnrealPackageBuild.Detect(files,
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
            var canonical = tree.Add(rootless ? root + "/" + item.Name : item.Name, item.Directory, showCollisionPaths: zip is not null);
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
            IncludesDebugSymbols = symbolFiles != 0 && detection!.IncludeDebugSymbols,
            DuplicateFiles = duplicates.AsReadOnly()
        };
        if (destination is null) return plan;

        var path = Path.GetFullPath(destination);
        if (folder && IsWithinSource(source, path))
            throw new InvalidDataException("Package work directory must be outside the source folder.");
        IntakeDiskSpace.Require(Path.GetDirectoryName(path)!, IntakeDiskSpace.Estimate(expanded));
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous);
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            var buffer = new byte[128 * 1024];
            long written = 0;
            progress?.Report(new("compress", 0, expanded, 0));
            foreach (var (name, item) in entries.OrderBy(row => row.Key, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                var entry = archive.CreateEntry(item.Directory ? name + "/" : name, CompressionLevel.Fastest);
                if (item.Directory) continue;
                await using var file = entry.Open();
                await CopyEntryAsync(item, buffer, file, null, read =>
                {
                    written += read;
                    if (written < expanded) progress?.Report(new("compress", written, expanded, 0));
                }, token);
            }
        }
        output.Flush(flushToDisk: true);
        if (output.Length > limits.MaxZipBytes) throw new InvalidDataException("결과 ZIP 파일 크기 상한을 넘습니다.");
        progress?.Report(new("compress", expanded, expanded, 0));
        return plan;
    }

    private static async Task<List<Item>> ReadZipAsync(ZipArchive zip, ZipIntakeLimits limits,
        List<DuplicateZipFile> duplicates, IProgress<PackageWorkProgress>? progress, CancellationToken token)
    {
        if (zip.Entries.Count > limits.MaxFiles) throw new InvalidDataException("ZIP 항목 수 상한을 넘습니다.");
        long expanded = 0;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Length > limits.MaxExpandedBytes - expanded)
                throw new InvalidDataException("ZIP 압축 해제 크기 상한을 넘습니다.");
            expanded += entry.Length;
        }
        progress?.Report(new("scan", 0, expanded, 0));

        var items = new List<Item>();
        var seen = new Dictionary<string, (Item First, byte[]? Hash, int Count)>(StringComparer.Ordinal);
        byte[]? buffer = null;
        long scanned = 0;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            (string Path, bool Directory) shape;
            try { shape = PackagePathTree.Inspect(entry, rejectReparsePoints: true); }
            catch (InvalidDataException error)
            {
                throw new InvalidDataException($"ZIP 항목 경로 또는 종류를 확인하세요. '{entry.FullName}' · {error.Message}", error);
            }
            var item = new Item(shape.Path, shape.Directory, entry.Length, shape.Directory ? null : entry.Open, entry);
            if (seen.TryGetValue(item.Name, out var previous))
            {
                var other = previous.First;
                var collision = $"ZIP 경로가 겹칩니다. '{other.ZipEntry!.FullName}' / '{entry.FullName}'";
                if (item.Directory != other.Directory) throw new InvalidDataException(collision);
                if (item.Directory) continue;
                if (entry.Length != other.Bytes || entry.Crc32 != other.ZipEntry.Crc32)
                    throw new InvalidDataException(collision + " · 크기 또는 CRC가 다릅니다.");
                buffer ??= new byte[128 * 1024];
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var first = previous.Hash;
                if (first is null)
                {
                    await CopyEntryAsync(other, buffer, null, hash, null, token);
                    first = hash.GetHashAndReset();
                }
                var before = scanned;
                await CopyEntryAsync(item, buffer, null, hash, read =>
                {
                    scanned += read;
                    if (scanned < expanded) progress?.Report(new("scan", scanned, expanded, 0));
                }, token);
                if (!CryptographicOperations.FixedTimeEquals(first, hash.GetHashAndReset()))
                    throw new InvalidDataException(collision + " · 압축을 푼 내용이 다릅니다.");
                seen[item.Name] = (other, first, previous.Count + 1);
                scanned = before;
            }
            else
            {
                items.Add(item);
                seen.Add(item.Name, (item, null, 1));
            }
            scanned += entry.Length;
            if (scanned < expanded) progress?.Report(new("scan", scanned, expanded, 0));
        }
        foreach (var (path, record) in seen)
            if (record.Count > 1) duplicates.Add(new(path, record.Count));
        progress?.Report(new("scan", expanded, expanded, 0));
        return items;
    }

    private static async Task CopyEntryAsync(Item item, byte[] buffer, Stream? output, IncrementalHash? hash,
        Action<int>? onBytes, CancellationToken token)
    {
        try
        {
            await using var input = item.Open!();
            long actual = 0;
            var crc = uint.MaxValue;
            int read;
            while ((read = await input.ReadAsync(buffer, token)) != 0)
            {
                actual += read;
                if (actual > item.Bytes) throw new InvalidDataException("기록된 크기를 넘습니다.");
                if (item.ZipEntry is not null)
                    for (var index = 0; index < read; index++) crc = CrcTable[(crc ^ buffer[index]) & 255] ^ (crc >> 8);
                hash?.AppendData(buffer, 0, read);
                if (output is not null) await output.WriteAsync(buffer.AsMemory(0, read), token);
                onBytes?.Invoke(read);
            }
            if (actual != item.Bytes || item.ZipEntry is { } zip && ~crc != zip.Crc32)
                throw new InvalidDataException("기록된 크기 또는 CRC와 다릅니다.");
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException($"패키지 항목을 읽지 못했습니다. '{item.Name}' · {error.Message}", error);
        }
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(value =>
    {
        var crc = (uint)value;
        for (var bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        return crc;
    }).ToArray();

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
