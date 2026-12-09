using System.Text.Json;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

public sealed record ProjectStatePaths(
    string RootDir,
    string StagingDir,
    string BackupDir,
    string InstalledManifestPath,
    string InstallStatePath,
    string AppPidPath,
    string UpdateLockPath);

public static partial class LauncherPaths
{
    public static Task<LauncherConfig> LoadResolvedAsync(
        string configPath,
        CancellationToken cancellationToken = default,
        bool readOnly = false) =>
        LoadResolvedAsync(configPath, cancellationToken, readOnly, validateDisplay: null);

    internal static async Task<LauncherConfig> LoadResolvedAsync(
        string configPath, CancellationToken cancellationToken, bool readOnly, Action<LauncherConfig>? validateDisplay)
    {
        var fullConfigPath = Path.GetFullPath(configPath);
        LauncherConfig config;
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            await using var input = PortableConfigGeneration.OpenForRead(fullConfigPath, out var linuxTarget);
            using var buffer = new MemoryStream();
            await input.CopyToAsync(buffer, cancellationToken);
            var original = buffer.ToArray();
            await using var stream = new MemoryStream(original, writable: false);
            config = await JsonSerializer.DeserializeAsync<LauncherConfig>(stream, JsonFiles.Options, cancellationToken)
                ?? throw new InvalidDataException("런처 설정을 읽을 수 없습니다.");
            if (!config.IsManagedDeployment)
                config.PortableConfigGeneration = new(fullConfigPath, original, linuxTarget);
        }
        else config = await JsonFiles.ReadAsync<LauncherConfig>(fullConfigPath, cancellationToken);
        validateDisplay?.Invoke(config);
        ResolveValidatedInPlace(config, fullConfigPath, readOnly);
        return config;
    }

    internal static void ResolveValidatedInPlace(LauncherConfig config, string configPath, bool readOnly)
    {
        var legacy = LegacyStatePaths.From(config, configPath);
        ResolveInPlace(config, configPath);
        LauncherConfigValidator.Validate(config);
        if (!readOnly && string.IsNullOrWhiteSpace(config.DistributionServerUrl) &&
            PortableInstallLocations.Find(config, PortableInstallLocations.LegacyKey(config.ProjectId ?? "default", config.TargetPlatform),
                config.TargetPlatform) is null)
            MigrateLegacySingleProjectState(config, legacy);
    }

    public static void ResolveInPlace(
        LauncherConfig config,
        string configPath,
        string? installPathOverride = null)
    {
        RequirePathConfiguration(config);
        var fullConfigPath = Path.GetFullPath(configPath);
        config.OriginalStatePaths ??= (fullConfigPath, [config.StagingDir, config.BackupDir, config.InstalledManifestPath,
            config.InstallStatePath, config.AppPidPath]);
        config.ConfiguredInstallRoot ??= ResolveConfigRelative(fullConfigPath, config.InstallDir);
        config.InstallDir = installPathOverride is null
            ? config.ConfiguredInstallRoot : ResolveConfigRelative(fullConfigPath, installPathOverride);
        if (!string.IsNullOrWhiteSpace(config.DistributionServerUrl))
        {
            config.CatalogUrl = config.DistributionServerUrl.TrimEnd('/') + "/api/v1/catalog";
            config.VersionedInstallRoot ??= config.InstallDir;
        }
        config.StateRootDir = ResolveConfigRelative(fullConfigPath, config.StateRootDir);
        config.PortableShortInstallRoot = ResolveOptionalConfigRelative(fullConfigPath, config.PortableShortInstallRoot);
        config.LogDir = ResolveConfigRelative(fullConfigPath, config.LogDir);
        config.ManifestPublicKeyPath = ResolveOptionalConfigRelative(fullConfigPath, config.ManifestPublicKeyPath);
        config.CatalogPublicKeyPath = ResolveOptionalConfigRelative(fullConfigPath, config.CatalogPublicKeyPath);
        foreach (var key in config.Security.TrustedSigningKeys)
        {
            key.PublicKeyPath = ResolveConfigRelative(fullConfigPath, key.PublicKeyPath);
        }
        config.Security.CustomCaCertificatePath = ResolveOptionalConfigRelative(
            fullConfigPath,
            config.Security.CustomCaCertificatePath);

        if (config.WindowsIntegration.IconPath is not null)
        {
            config.WindowsIntegration.IconPath = ResolveConfigRelative(fullConfigPath, config.WindowsIntegration.IconPath);
        }

        if (config.SelfUpdate is not null)
        {
            config.SelfUpdate.InstallDir = ResolveConfigRelative(fullConfigPath, config.SelfUpdate.InstallDir);
            config.SelfUpdate.ManifestPublicKeyPath = ResolveOptionalConfigRelative(
                fullConfigPath,
                config.SelfUpdate.ManifestPublicKeyPath);
        }

        var state = For(config, fullConfigPath);
        if (string.IsNullOrWhiteSpace(config.DistributionServerUrl) &&
            PortableInstallLocations.Find(config, PortableInstallLocations.LegacyKey(config.ProjectId ?? "default", config.TargetPlatform),
                config.TargetPlatform) is { } location)
            config.InstallDir = location.InstallDirectory;
        config.StagingDir = state.StagingDir;
        config.BackupDir = state.BackupDir;
        config.InstalledManifestPath = state.InstalledManifestPath;
        config.InstallStatePath = state.InstallStatePath;
        config.AppPidPath = state.AppPidPath;
        foreach (var path in new[] { config.InstallDir, config.ConfiguredInstallRoot,
                     config.PortableShortInstallRoot, config.SelfUpdate?.InstallDir }
                     .Concat(config.Projects?.Select(project => project?.InstallPath) ?? [])
                     .Concat(config.PortableInstallLocations?.Values.Select(location => location?.InstallDirectory) ?? []))
        {
            if (!string.IsNullOrWhiteSpace(path)) LauncherSlotPaths.CheckWriteTree(ResolveConfigRelative(fullConfigPath, path));
        }
        foreach (var path in new[] { config.StateRootDir, config.LogDir, config.RuntimeData?.RootDirectory, config.ProjectAssetsDir })
            if (!string.IsNullOrWhiteSpace(path)) LauncherSlotPaths.CheckWrite(ResolveConfigRelative(fullConfigPath, path));
    }

    internal static void RequirePathConfiguration(LauncherConfig config)
    {
        if (config.Security?.TrustedSigningKeys is not { } keys || keys.Any(key => key is null) ||
            config.Security.AllowedDownloadHosts is null || config.WindowsIntegration is null)
            throw new InvalidDataException("Launcher path configuration is incomplete.");
    }

    public static ProjectStatePaths For(
        LauncherConfig config,
        string configPath,
        string? projectId = null,
        string? targetPlatform = null)
    {
        var stateKey = ValidateStateSegment(projectId ?? config.ProjectId ?? "default", "projectId");
        var platformKey = ValidateStateSegment(targetPlatform ?? config.TargetPlatform, "targetPlatform");
        var stateRoot = ResolveConfigRelative(configPath, config.StateRootDir);
        var configuredRoot = Path.Combine(stateRoot, stateKey, platformKey);
        var location = string.IsNullOrWhiteSpace(config.DistributionServerUrl)
            ? PortableInstallLocations.Find(config, PortableInstallLocations.LegacyKey(stateKey, platformKey), platformKey)
            : null;
        var root = location is null ? configuredRoot : SafePath.ResolveInside(configuredRoot, "loc/" + location.Generation);

        return new ProjectStatePaths(
            root,
            Path.Combine(root, "staging"),
            Path.Combine(root, "backups"),
            Path.Combine(root, "installed-manifest.json"),
            Path.Combine(root, "install-state.json"),
            Path.Combine(root, "app.pid"),
            Path.Combine(root, "update.lock"));
    }

    public static string ResolveConfigRelative(string configPath, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new InvalidOperationException("Configured path must not be empty.");
        }

        if (Path.IsPathRooted(path))
        {
            return Path.GetFullPath(path);
        }

        var fullConfigPath = Path.GetFullPath(configPath);
        var configDirectory = Path.GetDirectoryName(fullConfigPath)
                              ?? throw new InvalidOperationException($"Could not resolve the config directory: {configPath}");
        return Path.GetFullPath(Path.Combine(configDirectory, path));
    }

    public static string UpdateLockPath(LauncherConfig config) =>
        config.SimpleLayout?.LockPath ?? Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(config.InstallStatePath))
            ?? throw new InvalidOperationException("Could not resolve the project state directory."),
            "update.lock");

    private static string? ResolveOptionalConfigRelative(string configPath, string? path) =>
        string.IsNullOrWhiteSpace(path) ? path : ResolveConfigRelative(configPath, path);

    private static string ValidateStateSegment(string value, string fieldName)
    {
        if (!StateSegmentPattern().IsMatch(value))
        {
            throw new InvalidOperationException(
                $"{fieldName} must start with a letter or digit and contain only letters, digits, '.', '_' or '-': {value}");
        }

        return value;
    }

    private static void MigrateLegacySingleProjectState(LauncherConfig config, LegacyStatePaths legacy)
    {
        if (config.Projects.Count > 1)
        {
            return;
        }

        var needed = (File.Exists(legacy.InstalledManifestPath) && !File.Exists(config.InstalledManifestPath) && !SamePath(legacy.InstalledManifestPath, config.InstalledManifestPath)) ||
            (File.Exists(legacy.InstallStatePath) && !File.Exists(config.InstallStatePath) && !SamePath(legacy.InstallStatePath, config.InstallStatePath)) ||
            (Directory.Exists(legacy.BackupDir) && !SamePath(legacy.BackupDir, config.BackupDir) && (!Directory.Exists(config.BackupDir) || !Directory.EnumerateFileSystemEntries(config.BackupDir).Any()));
        if (!needed) return;
        // Legacy state is never silently adopted as proof of process quiescence.
        if (!File.Exists(RuntimeStore.RecordPath(config))) throw new RuntimeBlockedException(new(RuntimeState.Unknown,"legacy-runtime","기존 설치 상태 이전 전에 runtime recover 점검이 필요합니다."));
        using var lease = InstallationMutationLease.Acquire(config);

        CopyFileIfTargetMissing(legacy.InstalledManifestPath, config.InstalledManifestPath);
        CopyFileIfTargetMissing(legacy.InstallStatePath, config.InstallStatePath);
        CopyDirectoryIfTargetEmpty(legacy.BackupDir, config.BackupDir);
    }

    private static void CopyFileIfTargetMissing(string source, string target)
    {
        if (!File.Exists(source) || File.Exists(target) || SamePath(source, target))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
        File.Copy(source, target, overwrite: false);
    }

    private static void CopyDirectoryIfTargetEmpty(string source, string target)
    {
        if (!Directory.Exists(source) || SamePath(source, target))
        {
            return;
        }

        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
        {
            return;
        }

        foreach (var sourceFile in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, sourceFile);
            var targetFile = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
            File.Copy(sourceFile, targetFile, overwrite: false);
        }
    }

    private static bool SamePath(string left, string right)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), comparison);
    }

    private sealed record LegacyStatePaths(
        string BackupDir,
        string InstalledManifestPath,
        string InstallStatePath)
    {
        public static LegacyStatePaths From(LauncherConfig config, string configPath) =>
            new(
                ResolveConfigRelative(configPath, config.BackupDir),
                ResolveConfigRelative(configPath, config.InstalledManifestPath),
                ResolveConfigRelative(configPath, config.InstallStatePath));
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex StateSegmentPattern();
}
