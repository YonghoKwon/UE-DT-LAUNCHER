namespace UeDtLauncher;

internal sealed class LauncherLogPaths
{
    private readonly string[] _protected;
    private readonly string[] _installationRoots;
    private readonly Lazy<LogDirectoryIdentity[]> _protectedIdentities;
    private readonly Lazy<LogConfigurationProtection?> _configuration;
    private readonly Dictionary<string, LogDirectoryIdentity> _directories = new(SafePath.FileSystemComparer);
    private readonly string _home = GetFolder(Environment.SpecialFolder.UserProfile);
    private readonly string _local = OperatingSystem.IsLinux()
        ? LinuxUserData.DataHome() : GetFolder(Environment.SpecialFolder.LocalApplicationData);

    internal LauncherLogPaths(LauncherConfig? config = null, string? configPath = null,
        IEnumerable<string>? protectedRoots = null, string? accountHome = null, string? registrationDirectory = null,
        Func<string, string>? resolveRuntimePath = null)
    {
        var home = accountHome ?? _home;
        _installationRoots = ResolvePaths(InstallationPaths(config), configPath).Concat(protectedRoots ?? [])
            .Where(Path.IsPathFullyQualified).Distinct(SafePath.FileSystemComparer).ToArray();
        _protected = ConfiguredPaths(config, configPath)
            .Append(RuntimeDataPolicy.DefaultRoot())
            .Concat(new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos }
                .Select(GetFolder))
            .Concat(Path.IsPathFullyQualified(_home) ? new[] { "Desktop", "Documents", "Downloads", "Music", "Pictures", "Videos" }
                .Select(name => Path.Combine(_home, name)) : [])
            .Concat(ProtectedHomeDirectories(home))
            .Concat(protectedRoots ?? [])
            .Where(Path.IsPathFullyQualified).Distinct(SafePath.FileSystemComparer).ToArray();
        _protectedIdentities = new(() => _protected.Select(LogDirectoryIdentity.Read)
            .Where(scope => scope.Directory is not null).ToArray());
        _configuration = new(() => LogConfigurationProtection.Read(configPath, registrationDirectory,
            ConfiguredPaths(config, configPath), resolveRuntimePath));
    }

    internal static bool IsDefaultLogDirectory(string directory, string? configPath, string? managedDefault = null) =>
        SafePath.FileSystemComparer.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)),
            Path.TrimEndingDirectorySeparator(managedDefault ?? (configPath is null ? Path.GetFullPath("logs") :
                LauncherPaths.ResolveConfigRelative(configPath, "logs"))));

    internal static bool SameSelection(LauncherConfig first, LauncherConfig second, string configPath) =>
        first.IsManagedDeployment == second.IsManagedDeployment &&
        !string.IsNullOrWhiteSpace(first.LogDir) && !string.IsNullOrWhiteSpace(second.LogDir) &&
        SafePath.FileSystemComparer.Equals(LauncherPaths.ResolveConfigRelative(configPath, first.LogDir),
            LauncherPaths.ResolveConfigRelative(configPath, second.LogDir)) &&
        ConfiguredPaths(first, configPath).ToHashSet(SafePath.FileSystemComparer).SetEquals(ConfiguredPaths(second, configPath));

    private static IEnumerable<string> ConfiguredPaths(LauncherConfig? config, string? configPath)
    {
        if (config is null) return [];
        return ResolvePaths(InstallationPaths(config).Concat(new[]
        {
            config.StateRootDir, config.StagingDir, config.BackupDir,
            config.ProjectAssetsDir, config.RuntimeData?.RootDirectory, config.InstalledManifestPath,
            config.InstallStatePath, config.AppPidPath
        }), configPath).Concat(config.OriginalStatePaths is { } original
            ? ResolvePaths(original.Paths, original.ConfigPath) : []);
    }

    private static IEnumerable<string?> InstallationPaths(LauncherConfig? config) => config is null ? [] :
        new[] { config.InstallDir, config.ConfiguredInstallRoot, config.VersionedInstallRoot, config.PortableShortInstallRoot,
            config.SelfUpdate?.InstallDir }.Concat(config.Projects?.Select(project => project?.InstallPath) ?? [])
            .Concat(config.PortableInstallLocations?.Values.Select(location => location?.InstallDirectory) ?? []);

    private static IEnumerable<string> ResolvePaths(IEnumerable<string?> paths, string? configPath) => paths
        .Where(path => !string.IsNullOrWhiteSpace(path))
        .Select(path => configPath is null ? Path.GetFullPath(path!) : LauncherPaths.ResolveConfigRelative(configPath, path!));

    internal string? FindMountNotice(string directory) => LogMountBoundary.FindNotice(directory, _installationRoots);

    internal bool AllowsDirectory(string path, bool dedicated = false) =>
        !IsTopLevel(path) && (dedicated || !HasComponent(path, "RuntimeAttempts")) &&
        !LogFileCleanup.HasProtectedComponent(path) && !_protectedIdentities.Value.Any(Identity(path).Overlaps);

    internal string? ConfigurationNotice => _configuration.Value is null ? LogConfigurationProtection.Notice : null;

    internal bool AllowsFile(LogFileCleanup.Item item) =>
        _configuration.Value is { } config && !config.Contains(item.FileId) &&
        !LogFileCleanup.HasProtectedComponent(item.Path) &&
        !_protectedIdentities.Value.Any(Identity(Path.GetDirectoryName(item.Path)!).IsInside);

    private LogDirectoryIdentity Identity(string path)
    {
        if (!_directories.TryGetValue(path, out var identity)) _directories.Add(path, identity = LogDirectoryIdentity.Read(path));
        return identity;
    }

    private bool IsTopLevel(string path) =>
        new[] { _home, _local, Path.GetPathRoot(path), AppContext.BaseDirectory }.Any(root =>
            !string.IsNullOrEmpty(root) && SafePath.FileSystemComparer.Equals(Path.TrimEndingDirectorySeparator(root),
                Path.TrimEndingDirectorySeparator(path)));

    private static bool HasComponent(string path, string component) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Contains(component, StringComparer.OrdinalIgnoreCase);

    private static string GetFolder(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

    private static IEnumerable<string> ProtectedHomeDirectories(string home)
    {
        if (!Path.IsPathFullyQualified(home)) yield break;
        yield return Path.Combine(home, "uedt-upload");
        yield return Path.Combine(home, "uedt-bundle");
        if (!Directory.Exists(home)) yield break;
        foreach (var tools in Directory.EnumerateDirectories(home, "uedt-tools-*")) yield return tools;
    }
}
