using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

[SupportedOSPlatform("linux")]
internal static class PortableInstallAudit
{
    private const int MaxStateBytes = 64 * 1024;


    private static async Task<T?> ReadMarkerAsync<T>(string path, long maximum, CancellationToken token) where T : class
    {
        SafePath.EnsureNoReparsePoints("/", path);
        if (!File.Exists(path)) return null;
        await using var input = LinuxFileAccess.OpenRegularRead(path);
        if (input.Length > maximum) throw new InvalidDataException("설치 표식 크기가 한도를 넘었습니다.");
        return await JsonSerializer.DeserializeAsync<T>(input, JsonFiles.Options, token)
            ?? throw new InvalidDataException("설치 표식이 비어 있습니다.");
    }
    internal static async Task<ReleaseSelection?> FindSimpleInstallationAsync(SimpleInstallLayout layout,
        ReleaseSelection track, CancellationToken token)
    {
        try
        {
            if (layout.ReadInstallation(layout.Root)?.Release is { } release &&
                (release with { Version = track.Version }) == track)
                return release;
        }
        catch (Exception error) when (error is InvalidDataException or JsonException) { }

        var path = SimpleInstallLayout.StatePath(layout.Root);
        SafePath.EnsureNoReparsePoints("/", path);
        if (!File.Exists(path)) return null;
        try
        {
            await using var input = LinuxFileAccess.OpenRegularRead(path);
            if (input.Length > MaxStateBytes) return null;
            var state = await JsonSerializer.DeserializeAsync<InstallState>(input, JsonFiles.Options, token);
            if (state is null || state.Environment != track.Environment || state.Channel != track.Channel ||
                state.Platform != track.Platform || string.IsNullOrWhiteSpace(state.Version)) return null;
            var release = track with { Version = state.Version };
            release.Validate();
            return release;
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or ArgumentException) { return null; }
    }

    internal static ReleaseSelection? FindVersionedInstallation(LauncherConfig config, ReleaseSelection track)
    {
        var bound = config.CopyForSimpleWork();
        VersionedReleasePaths.Bind(bound, track, forLocationEdit: true);
        return PortableInstallLocation.AdoptionInstallations(bound)
            .Select(candidate => (candidate.SelectedRelease, Evidence: EvidenceAt(candidate)))
            .Where(candidate => candidate.Evidence.Time.HasValue)
            .OrderByDescending(candidate => candidate.Evidence.HasMarker)
            .ThenByDescending(candidate => candidate.Evidence.Time)
            .ThenBy(candidate => candidate.SelectedRelease!.Version, StringComparer.Ordinal)
            .Select(candidate => candidate.SelectedRelease)
            .FirstOrDefault();

        static (bool HasMarker, DateTime? Time) EvidenceAt(LauncherConfig candidate)
        {
            SafePath.EnsureNoReparsePoints("/", candidate.InstallStatePath);
            SafePath.EnsureNoReparsePoints("/", candidate.InstalledManifestPath);
            if (File.Exists(candidate.InstallStatePath)) return (true, File.GetLastWriteTimeUtc(candidate.InstallStatePath));
            if (File.Exists(candidate.InstalledManifestPath)) return (true, File.GetLastWriteTimeUtc(candidate.InstalledManifestPath));
            SafePath.EnsureNoReparsePoints("/", candidate.InstallDir);
            return Directory.Exists(candidate.InstallDir) && Directory.EnumerateFileSystemEntries(candidate.InstallDir).Any()
                ? (false, Directory.GetLastWriteTimeUtc(candidate.InstallDir)) : (false, null);
        }
    }

    internal static async Task<IReadOnlyList<string>> VerifyAsync(LauncherConfig config, ManifestDocument signed,
        CancellationToken token, Action? fileVerified = null)
    {
        if (!signed.SignatureVerified) throw new InvalidDataException("검증할 배포 서명을 확인할 수 없습니다.");
        var root = config.InstallDir;
        LinuxAdoptionPath.Inspect(root);
        var markers = new List<string>();
        var problems = new List<string>();
        var manifest = signed.Manifest;
        if (config.SimpleLayout is { } simple)
        {
            try
            {
                var identity = SafePath.ResolveInsideChecked(root, $"{SimpleInstallLayout.Metadata}/identity.json");
                if (!File.Exists(identity)) markers.Add("표식 누락 · identity.json");
                else if (simple.ReadInstallation(root) is not { } record || record.Release != config.SelectedRelease ||
                    !await MatchesMarkerHashAsync(config.InstalledManifestPath, config.Security.MaxManifestBytes, record.ManifestSha256, token) ||
                    !await MatchesMarkerHashAsync(config.InstallStatePath, MaxStateBytes, record.StateSha256, token))
                    markers.Add("표식 불일치 · identity.json");
            }
            catch (Exception error) when (error is InvalidDataException or JsonException or ArgumentException)
            { markers.Add("표식 손상 · identity.json"); }
        }
        await CheckMarkerAsync<InstallState>(config.InstallStatePath, MaxStateBytes, state =>
            state.ManifestSha256 == ResumeCache.Digest(signed.Json) && state.Version == manifest.Version &&
            state.Environment == config.Environment && state.Channel == manifest.Channel && state.Platform == manifest.Platform,
            state => !string.IsNullOrWhiteSpace(state.Version) && state.ManifestSha256 is { Length: 64 } digest && digest.All(Uri.IsHexDigit));
        await CheckMarkerAsync<LauncherManifest>(config.InstalledManifestPath, config.Security.MaxManifestBytes,
            local => JsonSerializer.Serialize(local, JsonFiles.Options) == JsonSerializer.Serialize(manifest, JsonFiles.Options), IsWellFormed);

        var expected = new HashSet<string>(StringComparer.Ordinal);
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            var file = SafePath.ResolveInsideChecked(root, entry.Path);
            expected.Add(file);
            for (var directory = Path.GetDirectoryName(file)!; directory != root && directories.Add(directory);
                directory = Path.GetDirectoryName(directory)!) { }
            if (!File.Exists(file))
            {
                problems.Add("누락 · " + entry.Path);
                continue;
            }
            await using var input = LinuxFileAccess.OpenRegularRead(file);
            var mode = LinuxFileAccess.Inspect(input.SafeFileHandle).Mode;
            if (input.Length != entry.Size || !Convert.ToHexString(await SHA256.HashDataAsync(input, token))
                .Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))
                problems.Add("해시 변경 · " + entry.Path);
            if (entry.Executable ? (mode & 0x40) == 0 : (mode & 0x49) != 0)
                problems.Add("실행 비트 변경 · " + entry.Path);
            fileVerified?.Invoke();
            fileVerified = null;
        }

        if (!Directory.Exists(root)) return [.. markers, .. problems];
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (SafePath.IsReparsePoint(path)) throw new IOException("설치 폴더에 링크가 있습니다.");
                if (config.SimpleLayout is not null && path == Path.Combine(root, SimpleInstallLayout.Metadata))
                {
                    foreach (var metadata in Directory.EnumerateFileSystemEntries(path))
                        if (Path.GetFileName(metadata) is not ("identity.json" or "install-state.json" or "installed-manifest.json") ||
                            SafePath.IsReparsePoint(metadata))
                            problems.Add("추가 표식 · " + Path.GetRelativePath(root, metadata));
                    continue;
                }
                if (Directory.Exists(path))
                {
                    pending.Push(path);
                    if (directories.Contains(path)) continue;
                }
                else if (expected.Contains(path)) continue;
                problems.Add("추가 파일 · " + Path.GetRelativePath(root, path));
            }
        return [.. markers, .. problems];

        async Task CheckMarkerAsync<T>(string path, long maximum, Func<T, bool> matches, Func<T, bool> valid) where T : class
        {
            var name = Path.GetFileName(path);
            try
            {
                var marker = await ReadMarkerAsync<T>(path, maximum, token);
                if (marker is null) markers.Add("표식 누락 · " + name);
                else if (!valid(marker)) markers.Add("표식 손상 · " + name);
                else if (!matches(marker)) markers.Add("표식 불일치 · " + name);
            }
            catch (Exception error) when (error is InvalidDataException or JsonException)
            { markers.Add("표식 손상 · " + name); }
        }
    }

    private static async Task<bool> MatchesMarkerHashAsync(string path, long maximum, string? expected, CancellationToken token)
    {
        if (expected is not { Length: 64 }) return false;
        SafePath.EnsureNoReparsePoints("/", path);
        await using var input = LinuxFileAccess.OpenRegularRead(path);
        return input.Length <= maximum &&
            Convert.ToHexString(await SHA256.HashDataAsync(input, token)).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsWellFormed(LauncherManifest manifest)
    {
        if (manifest.Files is null || manifest.Files.Any(file => file is null || string.IsNullOrWhiteSpace(file.Path))) return false;
        try { LauncherEngine.ValidateManifest(manifest); return true; }
        catch (InvalidOperationException) { return false; }
    }
}
