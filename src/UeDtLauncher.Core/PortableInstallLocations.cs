namespace UeDtLauncher;

internal static class PortableInstallLocations
{
    internal const int MaximumLocations = 64;

    internal static string LegacyKey(string project, string platform) => $"legacy/{project}/{platform}";
    internal static PortableInstallLocationOverride? NewInstallOverride(LauncherConfig config) =>
        Find(config, config.SelectedRelease?.ReleaseId ?? LegacyKey(config.ProjectId ?? "default", config.TargetPlatform),
            config.TargetPlatform) is { NewInstallOnly: true } location ? location : null;
    internal static string SimpleKey(string project, string platform) => $"simple/{project}/{platform}";
    internal static string TrackSimpleKey(string project, string environment, string channel, string platform) =>
        $"simple/track/{project}/{environment.ToLowerInvariant()}/{channel.ToLowerInvariant()}/{platform}";
    internal static bool SupportsPlatform(string platform) =>
        OperatingSystem.IsWindows() && platform == "windows-x64" || OperatingSystem.IsLinux() && platform == "linux-x64";

    internal static string PathIdentity(string path) =>
        ResumeCache.Digest(OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path)[..32];
    internal static string ShortKey(string project, string environment, string channel, string platform) =>
        $"short/track/{project}/{environment.ToLowerInvariant()}/{channel.ToLowerInvariant()}/{platform}";

    internal static string ShortPath(string root, string project, string environment, string channel, string platform)
    {
        ReleaseSidecar.Segment(project);
        KnownValues.ValidateReleaseTuple(platform, environment, channel);
        return SafePath.ResolveInside(root, DefaultTrack(environment, channel)
            ? $"{project}/{platform}" : $"{project}/.tracks/{environment.ToLowerInvariant()}/{channel.ToLowerInvariant()}/{platform}");
    }

    internal static string ShortRoot(string directory, string environment, string channel)
    {
        var result = new DirectoryInfo(directory);
        var levels = DefaultTrack(environment, channel) ? 2 : 5;
        for (var level = 0; level < levels; level++)
            result = result.Parent ?? throw new InvalidDataException("짧은 설치 경로를 확인할 수 없습니다.");
        return result.FullName;
    }

    private static bool DefaultTrack(string environment, string channel) =>
        string.Equals(environment, "prod", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(channel, "stable", StringComparison.OrdinalIgnoreCase);

    internal static string? VersionedTrackRoot(LauncherConfig config, string key)
    {
        if (config.PortableInstallLayouts is not { } layouts) return null;
        var matches = layouts.Where(pair => SafePath.FileSystemComparer.Equals(pair.Key, key)).ToArray();
        if (layouts.Count > MaximumLocations || matches.Length > 1 ||
            matches.Any(pair => string.IsNullOrWhiteSpace(pair.Value) || !Path.IsPathFullyQualified(pair.Value)))
            throw new InvalidDataException("저장된 설치 구조를 확인할 수 없습니다.");
        return matches.Length == 1 ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(matches[0].Value)) : null;
    }

    internal static PortableInstallLocationOverride? Find(LauncherConfig config, string key, string platform)
    {
        if (config.IsManagedDeployment ||
            !SupportsPlatform(platform) ||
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
        if (key.Split('/') is ["short", "track", var project, var environment, var channel, var targetPlatform] &&
            !SafePath.FileSystemComparer.Equals(directory,
                ShortPath(ShortRoot(directory, environment, channel), project, environment, channel, targetPlatform)))
            throw new InvalidDataException("저장된 짧은 설치 경로가 선택한 배포 트랙과 일치하지 않습니다.");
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

    internal static void Set(LauncherConfig config, string key, PortableInstallLocationOverride location, params string[] replacedKeys)
    {
        var locations = config.PortableInstallLocations is { } existing
            ? new Dictionary<string, PortableInstallLocationOverride>(existing, SafePath.FileSystemComparer)
            : new Dictionary<string, PortableInstallLocationOverride>(SafePath.FileSystemComparer);
        foreach (var replacedKey in replacedKeys)
            if (!SafePath.FileSystemComparer.Equals(replacedKey, key)) locations.Remove(replacedKey);
        if (!locations.ContainsKey(key) && locations.Count >= MaximumLocations)
            throw new IOException("저장할 수 있는 설치 위치 수에 도달했습니다.");
        locations[key] = location;
        config.PortableInstallLocations = locations;
    }
}
