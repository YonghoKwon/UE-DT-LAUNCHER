using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

[SupportedOSPlatform("linux")]
internal static class PortableInstallAudit
{
    private const int MaxStateBytes = 64 * 1024;
    internal sealed record Findings(IReadOnlyList<string> Markers, IReadOnlyList<string> Files);

    internal static async Task<LauncherConfig?> ReadSimpleCandidateAsync(LauncherConfig config, string root, CancellationToken token)
    {
        try
        {
            var marker = await ReadIdentityAsync(root, token);
            var manifest = SimpleInstallLayout.ManifestPath(root);
            var state = SimpleInstallLayout.StatePath(root);
            if (marker is null && !File.Exists(manifest) && !File.Exists(state)) return null;
            var candidate = config.CopyForSimpleWork();
            candidate.SimpleLayout = new(root, marker?.Generation ?? Guid.Empty.ToString("N"), config.StateRootDir);
            candidate.InstallDir = root;
            candidate.InstalledManifestPath = manifest;
            candidate.InstallStatePath = state;
            return candidate;
        }
        catch (Exception error) when (error is JsonException or InvalidDataException) { return null; }
    }

    internal static async Task<bool?> CheckManagedAsync(LauncherConfig candidate, ReleaseSelection track, bool configured,
        CancellationToken token)
    {
        // Evidence is independent: a bad or missing marker must never erase a valid one.
        var state = await ReadEvidenceAsync<InstallState>(candidate.InstallStatePath, MaxStateBytes, token);
        var local = await ReadEvidenceAsync<LauncherManifest>(candidate.InstalledManifestPath, candidate.Security.MaxManifestBytes, token);
        var identity = candidate.SimpleLayout is null ? null : await ReadIdentityAsync(candidate.InstallDir, token);
        var stateVersion = state is not null && IsDigest(state.ManifestSha256) &&
            state.Environment == track.Environment && state.Channel == track.Channel && state.Platform == track.Platform ? state.Version : null;
        var localVersion = local is not null && IsWellFormed(local) && local.AppId == track.ProjectId &&
            local.Platform == track.Platform && local.Channel == track.Channel ? local.Version : null;
        var identityVersion = identity is not null && (identity.Release with { Version = track.Version }) == track
            ? identity.Release.Version : null;
        var version = identityVersion ?? stateVersion ?? localVersion;
        if (string.IsNullOrWhiteSpace(version)) return configured ? true : null;
        var release = track with { Version = version };
        try { release.Validate(); }
        catch (ArgumentException) { return configured ? true : null; }

        var check = candidate.CopyForSimpleWork();
        check.VersionPolicy = "exact";
        check.RequestedVersion = release.Version;
        using var http = SecureHttpClientFactory.Create(check);
        await CatalogResolver.ResolveAsync(check, http, log: null, token, forLocationEdit: true, readOnly: true);
        var signed = await ManifestDownloader.DownloadAsync(check, http, cancellationToken: token);
        var digest = ResumeCache.Digest(signed.Json);
        var evidence = stateVersion == version && state!.ManifestSha256 == digest ||
            identityVersion == version && identity!.ManifestSha256!.Equals(digest, StringComparison.OrdinalIgnoreCase) ||
            localVersion == version && JsonSerializer.Serialize(local, JsonFiles.Options) == JsonSerializer.Serialize(signed.Manifest, JsonFiles.Options);
        if (!check.CatalogAuthenticated || check.SelectedRelease != release || !signed.SignatureVerified || !evidence)
        {
            if (configured) return true;
            throw new InvalidDataException("기존 설치 기록의 서명 배포를 확인할 수 없습니다. 폴더를 먼저 점검해 주세요.");
        }
        var installed = candidate.CopyForSimpleWork();
        installed.SelectedRelease = release;
        return (await VerifyAsync(installed, signed, token)).Count != 0;
    }

    private static async Task<SimpleInstallLayout.Installation?> ReadIdentityAsync(string root, CancellationToken token)
    {
        var identity = await ReadEvidenceAsync<SimpleInstallLayout.Installation>(
            Path.Combine(root, SimpleInstallLayout.Metadata, "identity.json"), 8192, token);
        return identity is not null && identity.Release is not null &&
            Guid.TryParseExact(identity.Stamp, "N", out _) && Guid.TryParseExact(identity.Generation, "N", out _) &&
            IsDigest(identity.ManifestSha256) && IsDigest(identity.StateSha256) ? identity : null;
    }

    private static bool IsDigest(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static async Task<T?> ReadEvidenceAsync<T>(string path, long maximum, CancellationToken token) where T : class
    {
        try { return await ReadMarkerAsync<T>(path, maximum, token); }
        catch (Exception error) when (error is JsonException or InvalidDataException) { return null; }
    }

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
        return PortableInstallLocation.AdoptionSources(bound, track)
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

    internal static async Task<IReadOnlyList<string>> VerifyAsync(LauncherConfig config, ManifestDocument signed, CancellationToken token)
    {
        var findings = await InspectAsync(config, signed, token);
        return [.. findings.Markers, .. findings.Files];
    }

    internal static async Task<Findings> InspectAsync(LauncherConfig config, ManifestDocument signed,
        CancellationToken token, string? ownedWork = null)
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
                else if (simple.ReadInstallation(root)?.Release != config.SelectedRelease)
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
            if ((mode & 0x49) != (entry.Executable ? 0x49u : 0))
                problems.Add("실행 비트 변경 · " + entry.Path);
        }

        if (!Directory.Exists(root)) return new(markers, problems);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (SafePath.IsReparsePoint(path)) throw new IOException("설치 폴더에 링크가 있습니다.");
                if (path == ownedWork) continue;
                if (config.SimpleLayout is not null && path == Path.Combine(root, SimpleInstallLayout.Metadata)) continue;
                if (Directory.Exists(path))
                {
                    pending.Push(path);
                    if (directories.Contains(path)) continue;
                }
                else if (expected.Contains(path)) continue;
                problems.Add("추가 파일 · " + Path.GetRelativePath(root, path));
            }
        return new(markers, problems);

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

    private static bool IsWellFormed(LauncherManifest manifest)
    {
        if (manifest.Files is null || manifest.Files.Any(file => file is null || string.IsNullOrWhiteSpace(file.Path))) return false;
        try { LauncherEngine.ValidateManifest(manifest); return true; }
        catch (InvalidOperationException) { return false; }
    }
}
