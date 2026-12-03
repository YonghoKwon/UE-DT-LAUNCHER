namespace UeDtLauncher;

internal static class PortableInstallLocations
{
    private const int MaximumLocations = 64;

    internal static string LegacyKey(string project, string platform) => $"legacy/{project}/{platform}";
    internal static string SimpleKey(string project, string platform) => $"simple/{project}/{platform}";

    internal static PortableInstallLocationOverride? Find(LauncherConfig config, string key, string platform)
    {
        if (config.IsManagedDeployment ||
            !(OperatingSystem.IsWindows() && platform == "windows-x64" || OperatingSystem.IsLinux() && platform == "linux-x64") ||
            config.PortableInstallLocations is not { } locations)
            return null;
        if (locations.Count > MaximumLocations)
            throw new InvalidDataException("설치 위치 설정의 항목 수가 너무 많습니다.");
        var matches = locations.Where(pair => SafePath.FileSystemComparer.Equals(pair.Key, key)).ToArray();
        if (matches.Length == 0) return null;
        if (matches.Length != 1 || matches[0].Value is not { } value ||
            !Guid.TryParseExact(value.Generation, "N", out _) ||
            string.IsNullOrWhiteSpace(value.InstallDirectory) || !Path.IsPathFullyQualified(value.InstallDirectory))
            throw new InvalidDataException("저장된 프로젝트 설치 위치를 확인할 수 없습니다.");
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value.InstallDirectory));
        _ = VersionedRoot(key, directory);
        return value with { InstallDirectory = directory };
    }

    internal static string? VersionedRoot(string key, string directory)
    {
        if (key.Split('/') is not { Length: 5 } releaseParts) return null;
        var root = new DirectoryInfo(directory);
        foreach (var part in releaseParts.Reverse())
        {
            if (!SafePath.FileSystemComparer.Equals(root.Name, part) || root.Parent is not { } parent)
                throw new InvalidDataException("저장된 설치 경로와 배포 식별자가 일치하지 않습니다.");
            root = parent;
        }
        return root.FullName;
    }

    internal static string StateDirectory(LauncherConfig config, string key, string platform, string? legacyRelative = null)
    {
        var original = SafePath.ResolveInside(config.StateRootDir, legacyRelative ?? key);
        return Find(config, key, platform) is { } location
            ? SafePath.ResolveInside(original, "loc/" + location.Generation)
            : original;
    }

    internal static void Set(LauncherConfig config, string key, PortableInstallLocationOverride location)
    {
        var locations = config.PortableInstallLocations is { } existing
            ? new Dictionary<string, PortableInstallLocationOverride>(existing, SafePath.FileSystemComparer)
            : new Dictionary<string, PortableInstallLocationOverride>(SafePath.FileSystemComparer);
        if (!locations.ContainsKey(key) && locations.Count == MaximumLocations)
            throw new IOException("저장할 수 있는 설치 위치 수에 도달했습니다.");
        locations[key] = location;
        config.PortableInstallLocations = locations;
    }
}
