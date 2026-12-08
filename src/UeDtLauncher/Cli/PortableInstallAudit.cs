using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher;

[SupportedOSPlatform("linux")]
internal static class PortableInstallAudit
{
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
