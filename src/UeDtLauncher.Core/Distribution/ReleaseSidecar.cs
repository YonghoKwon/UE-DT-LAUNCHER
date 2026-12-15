using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

public sealed class ReleaseSidecar
{
    public int SchemaVersion { get; set; } = 1;
    public string PackageFile { get; set; } = "";
    public long PackageSize { get; set; }
    public string PackageSha256 { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Version { get; set; } = "";
    public string Environment { get; set; } = "prod";
    public string Channel { get; set; } = "stable";
    public string Platform { get; set; } = "windows-x64";
    public string PayloadRoot { get; set; } = ".";
    public string EntryPoint { get; set; } = "";
    public List<string> ExecutablePaths { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Build { get; set; }
    public string? Notes { get; set; }
    public string? HeroPath { get; set; }
    public string? ThumbnailPath { get; set; }

    public string ReleaseId => string.Join("/", ProjectId, Environment, Channel, Version, Platform);

    public void Validate()
    {
        if (SchemaVersion != 1) throw new InvalidDataException("Unsupported release.json schemaVersion.");
        ValidateReleaseFields();
        if (string.IsNullOrWhiteSpace(PackageFile) || PackageFile.Contains('/') || PackageFile.Contains('\\') ||
            PackageFile.Contains(':') || !PackageFile.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("packageFile must name a ZIP in the upload directory.");
        if (PackageSize <= 0 || !Regex.IsMatch(PackageSha256, "^[0-9a-fA-F]{64}$"))
            throw new InvalidDataException("ZIP size and SHA-256 are required.");
    }

    internal void ValidateReleaseFields()
    {
        Segment(ProjectId); Segment(Version);
        KnownValues.ValidateReleaseTuple(Platform, Environment, Channel);
        UnrealPackageBuild.Validate(Build);
        if (PayloadRoot != ".") Relative(PayloadRoot);
        Relative(EntryPoint);
        foreach (var path in ExecutablePaths) Relative(path);
        if (HeroPath is not null) Relative(HeroPath);
        if (ThumbnailPath is not null) Relative(ThumbnailPath);
    }

    public static void Segment(string value)
    {
        if (!Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z"))
            throw new InvalidDataException("Invalid release identifier segment.");
    }

    public static string Relative(string value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 4096)
            throw new InvalidDataException("Package path exceeds its length limit.");
        var depth = 1;
        foreach (var character in value)
            if (character is '/' or '\\' && ++depth > 128)
                throw new InvalidDataException("Package directory depth exceeds its limit.");
        var normalized = value.Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(value) || normalized.Split('/').Any(s =>
                s is "" or "." or ".." || s.EndsWith('.') || s.EndsWith(' ') ||
                s.Any(c => c < 32 || ":*?\"<>|".Contains(c)) ||
                Regex.IsMatch(s, "^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])([.]|$)", RegexOptions.IgnoreCase)))
            throw new InvalidDataException("Invalid relative package path.");
        return normalized;
    }
}

public sealed record ZipIntakeLimits(long MaxExpandedBytes = 500L * 1024 * 1024 * 1024,
    int MaxFiles = 250_000, long MaxZipBytes = 200L * 1024 * 1024 * 1024);

public static class SidecarPackageValidator
{
    internal const int MaxDocumentBytes = 1024 * 1024;

    public static async Task<ReleaseSidecar> ReadAsync(string path, CancellationToken token = default)
    {
        var bytes = await ReadDocumentAsync(path, token);
        return Parse(bytes);
    }
    public static ReleaseSidecar Parse(byte[] bytes)
    {
        var metadata = System.Text.Json.JsonSerializer.Deserialize<ReleaseSidecar>(bytes, JsonFiles.Options)
            ?? throw new InvalidDataException("release.json is empty.");
        metadata.Validate();
        return metadata;
    }
    public static async Task<byte[]> ReadDocumentAsync(string path, CancellationToken token = default)
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new MemoryStream(); var buffer = new byte[8192]; int count;
        while ((count = await input.ReadAsync(buffer, token)) != 0)
        {
            if (output.Length + count > MaxDocumentBytes) throw new InvalidDataException("release.json exceeds 1 MiB.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    public static async Task GenerateAsync(string zipPath, string output, ReleaseSidecar metadata,
        CancellationToken token = default) => await GenerateAsync(zipPath, output, metadata, token, null);

    internal static async Task GenerateAsync(string zipPath, string output, ReleaseSidecar metadata,
        CancellationToken token, IProgress<PackageWorkProgress>? progress)
    {
        metadata.PackageFile = Path.GetFileName(zipPath);
        metadata.PackageSize = new FileInfo(zipPath).Length;
        metadata.PackageSha256 = progress is null ? await Hashing.Sha256FileAsync(zipPath, token)
            : await Hashing.Sha256FileAsync(zipPath, metadata.PackageSize, progress, token);
        metadata.Validate();
        SerializeForGeneration(metadata);
        if (File.Exists(output)) throw new IOException("Sidecar already exists; choose a new output path.");
        await JsonFiles.WriteAsync(output, metadata, overwrite: false, cancellationToken: token);
    }

    internal static byte[] SerializeForGeneration(ReleaseSidecar metadata)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(metadata, JsonFiles.Options);
        if (bytes.Length > MaxDocumentBytes) throw new ReleaseDocumentSizeException();
        return bytes;
    }

    /// <summary>Read-only ZIP/hash/inventory validation for upload planning; extraction remains server-side.</summary>
    public static async Task<long> ValidateArchiveAsync(string zipPath, ReleaseSidecar metadata, CancellationToken token = default)
    {
        var result = await InspectArchiveAsync(zipPath, metadata, null, token, null);
        using var archive = result.Archive;
        return result.Expanded;
    }

    private static async Task<(PackagePathTree Entries, long Expanded, ZipArchive Archive)> InspectArchiveAsync(
        string zipPath, ReleaseSidecar metadata, ZipIntakeLimits? limits, CancellationToken token,
        IProgress<PackageWorkProgress>? progress, bool enforceUnrealTrack = false)
    {
        metadata.Validate();
        limits ??= new();
        if (new FileInfo(zipPath).Length != metadata.PackageSize || metadata.PackageSize > limits.MaxZipBytes)
            throw new InvalidDataException("ZIP size mismatch or size limit exceeded.");
        progress?.Report(new("hash", 0, metadata.PackageSize, 0));
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            await using var input = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var hashBuffer = new byte[128 * 1024]; long hashed = 0; int read;
            while ((read = await input.ReadAsync(hashBuffer, token)) != 0)
            {
                hash.AppendData(hashBuffer, 0, read); hashed += read;
                progress?.Report(new("hash", hashed, metadata.PackageSize, 0));
            }
            if (hashed != metadata.PackageSize || !Convert.ToHexString(hash.GetHashAndReset()).Equals(metadata.PackageSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ZIP SHA-256 mismatch.");
        }
        progress?.Report(new("archive-scan", 0, 0, 0));
        var archive = ZipFile.OpenRead(zipPath);
        try
        {
        if (archive.Entries.Count > limits.MaxFiles) throw new InvalidDataException("ZIP entry limit exceeded.");
        var entries = new PackagePathTree(metadata.Platform);
        var prefix = metadata.PayloadRoot == "." ? "" : ReleaseSidecar.Relative(metadata.PayloadRoot) + "/";
        var required = metadata.ExecutablePaths.Append(metadata.EntryPoint)
            .Concat(new[] { metadata.HeroPath, metadata.ThumbnailPath }.OfType<string>())
            .Select(path => prefix + ReleaseSidecar.Relative(path)).ToArray();
        foreach (var path in required) entries.Prefer(path);
        var buildCandidates = enforceUnrealTrack ? new List<UnrealPackageBuild.Layout>() : null;
        var pathComparison = metadata.Platform.Equals("windows-x64", StringComparison.OrdinalIgnoreCase)
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            var item = PackagePathTree.Inspect(entry);
            entries.Add(item.Path, item.Directory);
            if (buildCandidates is not null && !item.Directory && item.Path.StartsWith(prefix, pathComparison) &&
                UnrealPackageBuild.Candidate(item.Path[prefix.Length..]) is { } candidate)
                buildCandidates.Add(candidate);
            expanded = checked(expanded + entry.Length);
            if (expanded > limits.MaxExpandedBytes) throw new InvalidDataException("Expanded ZIP size limit exceeded.");
        }
        foreach (var path in required)
            if (entries.Find(path) is not { Directory: false })
                throw new InvalidDataException("Required file is absent from ZIP: " + path);
        if (buildCandidates is not null) UnrealPackageBuild.ValidateDistribution(metadata, buildCandidates);

        return (entries, expanded, archive);
        }
        catch { archive.Dispose(); throw; }
    }

    public static async Task<string> ValidateAndExtractAsync(string zipPath, ReleaseSidecar metadata,
        string destination, ZipIntakeLimits? limits = null, CancellationToken token = default,
        IProgress<PackageWorkProgress>? progress = null, Func<string, long>? availableBytes = null, bool enforceUnrealTrack = false)
    {
        limits ??= new();
        var (entries, expanded, openedArchive) = await InspectArchiveAsync(zipPath, metadata, limits, token, progress, enforceUnrealTrack);
        using var archive = openedArchive;
        if (Directory.Exists(destination)) throw new IOException("Extraction destination must be new.");
        var estimate = IntakeDiskSpace.Estimate(expanded);
        progress?.Report(new("extract", 0, expanded, estimate));
        IntakeDiskSpace.Require(destination, estimate, availableBytes);
        Directory.CreateDirectory(destination);
        long actualTotal = 0;
        var buffer = new byte[128 * 1024];
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            var item = entries.Find(entry.FullName.TrimEnd('/', '\\'))!;
            var target = SafePath.ResolveInsideChecked(destination, item.Path);
            if (item.Directory) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using var input = entry.Open();
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            long written = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                written += count; actualTotal = checked(actualTotal + count);
                if (written > entry.Length || actualTotal > limits.MaxExpandedBytes)
                    throw new InvalidDataException("ZIP expanded beyond declared limits.");
                await output.WriteAsync(buffer.AsMemory(0, count), token);
                progress?.Report(new("extract", actualTotal, expanded, IntakeDiskSpace.Estimate(expanded - actualTotal)));
            }
            if (written != entry.Length) throw new InvalidDataException("Truncated ZIP entry.");
        }
        return metadata.PayloadRoot == "." ? destination : SafePath.ResolveInside(destination, entries.Find(metadata.PayloadRoot)!.Path);
    }
}

internal sealed class ReleaseDocumentSizeException() : IOException("release.json exceeds 1 MiB.");
