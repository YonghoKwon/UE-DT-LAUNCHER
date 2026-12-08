using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

[SupportedOSPlatform("linux")]
internal static class PortableInstallAudit
{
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
            if (input.Length > 64 * 1024) return null;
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
        if (!signed.SignatureVerified) throw new InvalidDataException("검증할 배포 서명을 확인할 수 없습니다.");
        var root = config.InstallDir;
        LinuxAdoptionPath.Inspect(root);
        var problems = new List<string>();
        var manifest = signed.Manifest;
        if (config.SimpleLayout is { } simple)
        {
            try
            {
                if (simple.ReadInstallation(root)?.Release != config.SelectedRelease)
                    problems.Add("표식 누락 또는 불일치");
            }
            catch (Exception error) when (error is InvalidDataException or JsonException)
            { problems.Add("표식 누락 또는 불일치"); }
        }
        SafePath.EnsureNoReparsePoints("/", config.InstallStatePath);
        if (!File.Exists(config.InstallStatePath))
            problems.Add("표식 누락 · install-state.json");
        else if ((await JsonFiles.ReadAsync<InstallState>(config.InstallStatePath, token)).ManifestSha256 != ResumeCache.Digest(signed.Json))
            problems.Add("표식 불일치 · install-state.json");
        SafePath.EnsureNoReparsePoints("/", config.InstalledManifestPath);
        if (!File.Exists(config.InstalledManifestPath))
            problems.Add("표식 누락 · installed-manifest.json");
        else
        {
            await using var file = LinuxFileAccess.OpenRegularRead(config.InstalledManifestPath);
            if (file.Length > config.Security.MaxManifestBytes ||
                JsonSerializer.Serialize(await JsonSerializer.DeserializeAsync<LauncherManifest>(file, JsonFiles.Options, token), JsonFiles.Options) !=
                JsonSerializer.Serialize(manifest, JsonFiles.Options))
                problems.Add("표식 불일치 · installed-manifest.json");
        }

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

        if (!Directory.Exists(root)) return problems;
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (SafePath.IsReparsePoint(path)) throw new IOException("설치 폴더에 링크가 있습니다.");
                if (config.SimpleLayout is not null && path == Path.Combine(root, SimpleInstallLayout.Metadata)) continue;
                if (Directory.Exists(path))
                {
                    pending.Push(path);
                    if (directories.Contains(path)) continue;
                }
                else if (expected.Contains(path)) continue;
                problems.Add("추가 파일 · " + Path.GetRelativePath(root, path));
            }
        return problems;
    }
}
