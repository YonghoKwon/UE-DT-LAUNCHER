using System.Text.Json.Serialization;

namespace UeDtLauncher;

public sealed class LauncherConfig
{
    public int SchemaVersion { get; set; } = 1;
    public string DeploymentMode { get; set; } = "portable";
    // Direct manifest mode. Used when CatalogUrl is empty.
    public string ManifestUrl { get; set; } = "http://localhost:8080/manifest.json";
    public string? ManifestSignatureUrl { get; set; }
    public string? ManifestPublicKeyPath { get; set; }

    // Release catalog mode. Recommended for multi-project / multi-version / multi-client deployment.
    public string? CatalogUrl { get; set; }
    public string? DistributionServerUrl { get; set; }
    [JsonIgnore] public string? VersionedInstallRoot { get; set; }
    [JsonIgnore] internal string? ConfiguredInstallRoot { get; set; }
    [JsonIgnore] internal PortableConfigGeneration? PortableConfigGeneration { get; set; }
    [JsonIgnore] internal string? ExpectedNewInstallDirectory { get; set; }
    [JsonIgnore] internal SimpleInstallLayout? SimpleLayout { get; set; }
    [JsonIgnore] internal SimpleInstallSourceMatch SimpleSourceMatch { get; set; }
    [JsonIgnore] internal string? SimpleResumeCacheDirectory { get; set; }
    [JsonIgnore] internal Func<IReadOnlyList<string>, CancellationToken, Task<bool>>? ConfirmSimpleFiles { get; set; }
    [JsonIgnore] public ReleaseSelection? SelectedRelease { get; set; }
    [JsonIgnore] public ManagedClientPresentation? ManagedPresentation { get; set; }
    [JsonIgnore] public string? ManagedIntegrationWarning { get; set; }
    [JsonIgnore] internal bool IsManagedClientContext { get; set; }
    [JsonIgnore] internal bool CatalogAuthenticated { get; set; }
    [JsonIgnore] internal DistributionCatalog? AuthenticatedCatalog { get; set; }
    [JsonIgnore] internal string? ExpectedResumeManifestSha256 { get; set; }
    [JsonIgnore] internal RuntimeIdentity? TrustedOperationOwner { get; set; }
    [JsonIgnore] internal OperationStatus? UiResumeOperation { get; set; }
    public string? CatalogSignatureUrl { get; set; }
    public string? CatalogPublicKeyPath { get; set; }

    // When true, catalog/manifest downloads fail unless signature verification actually runs.
    public bool RequireSignedManifests { get; set; }
    public LauncherSecurityConfig Security { get; set; } = new();
    public string? ProjectId { get; set; }
    private string _clientProfile = "general";
    [JsonIgnore] internal bool HasExplicitClientProfile { get; private set; }
    public string ClientProfile
    {
        get => _clientProfile;
        set { _clientProfile = value; HasExplicitClientProfile = true; }
    }
    public string Environment { get; set; } = "prod"; // prod, dev
    public string Channel { get; set; } = "stable"; // stable, beta, dev
    public string VersionPolicy { get; set; } = "latest"; // latest, exact
    public string? RequestedVersion { get; set; }
    public string TargetPlatform { get; set; } = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";

    public string InstallDir { get; set; } = "app";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PortableShortInstallRoot { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? PortableInstallLayouts { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, PortableInstallLocationOverride>? PortableInstallLocations { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? PortableServiceStateGenerations { get; set; }
    // Runtime state is isolated per project/platform below this directory.
    // The legacy path fields remain part of the config schema so a single-project
    // installation can be migrated safely on first use.
    public string StateRootDir { get; set; } = ".state";
    public string StagingDir { get; set; } = ".staging";
    public string BackupDir { get; set; } = ".backup";
    public string InstalledManifestPath { get; set; } = "installed-manifest.json";
    public string InstallStatePath { get; set; } = "install-state.json";
    [JsonIgnore] internal (string ConfigPath, string[] Paths)? OriginalStatePaths { get; set; }
    public string AppPidPath { get; set; } = "app.pid";
    public string LogDir { get; set; } = "logs";
    public int MaxBackupCount { get; set; } = 3;
    public ServiceModeConfig? ServiceMode { get; set; }
    public bool LaunchAfterUpdate { get; set; } = true;
    public int LaunchGraceSeconds { get; set; } = 3;
    public bool RepairMode { get; set; }
    public bool RemoveFilesNotInManifest { get; set; }
    public int MaxRetryCount { get; set; } = 3;
    public int HttpTimeoutSeconds { get; set; } = 120;
    public LauncherPerformanceConfig Performance { get; set; } = new();
    public LauncherScheduledCheckOptions ScheduledCheck { get; set; } = new();
    public string[]? LaunchArguments { get; set; }
    public RuntimeDataOptions? RuntimeData { get; set; }
    public List<LauncherPackage> Packages { get; set; } = new();
    public SelfUpdateConfig? SelfUpdate { get; set; }
    public WindowsIntegrationConfig WindowsIntegration { get; set; } = new();

    // UI metadata. Images are optional and loaded from local files.
    public string ProjectAssetsDir { get; set; } = "assets/projects";
    public List<ProjectUiConfig> Projects { get; set; } = new();

    [JsonIgnore] public string? ResolvedReleaseVersion { get; set; }
    [JsonIgnore] public bool IsManagedDeployment => string.Equals(DeploymentMode, "managed-agent", StringComparison.OrdinalIgnoreCase);

    internal LauncherConfig CopyForSimpleWork() => (LauncherConfig)MemberwiseClone();
}

public sealed record PortableInstallLocationOverride(string InstallDirectory, string Generation)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NewInstallOnly { get; init; }
}

public sealed class LauncherPerformanceConfig
{
    public long? ResumeCacheBytes { get; set; } // null uses the portable default or keeps the managed cache disabled.
    public int DownloadConcurrency { get; set; } = 2;
    public int HashConcurrency { get; set; } = 2;
    public bool ReusePreviousInstallations { get; set; } = true;
}

public sealed class ProjectUiConfig
{
    public string ProjectId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ThumbnailPath { get; set; }
    public string? HeroPath { get; set; }
    public string? Status { get; set; }
    public string? InstallPath { get; set; }
    public string? EngineVersion { get; set; }
    public string? Technology { get; set; }
    public int SortOrder { get; set; }
    public bool IsPinned { get; set; }
    public List<string> VisibleToProfiles { get; set; } = new();
}

public sealed class DistributionCatalog
{
    public string? SelectionPolicy { get; set; }
    public int SchemaVersion { get; set; } = 1;
    public string GeneratedAt { get; set; } = DateTimeOffset.UtcNow.ToString("O");
    public long Sequence { get; set; }
    public string? IssuedAtUtc { get; set; }
    public string? ExpiresAtUtc { get; set; }
    public string? MinimumLauncherVersion { get; set; }
    public List<DistributionProject> Projects { get; set; } = new();
}

public sealed class DistributionProject
{
    public RemoteProjectAsset? Hero { get; set; }
    public RemoteProjectAsset? Thumbnail { get; set; }
    public string ProjectId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public List<DistributionRelease> Releases { get; set; } = new();
}

public sealed class DistributionRelease
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Build { get; set; }
    public string Version { get; set; } = string.Empty;
    public string Channel { get; set; } = "stable";
    public string Environment { get; set; } = "prod";
    public string Platform { get; set; } = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
    public string ManifestUrl { get; set; } = string.Empty;
    public string? ManifestSignatureUrl { get; set; }
    public List<string> AllowedClientProfiles { get; set; } = new() { "general" };
    public bool IsLatest { get; set; }
    public string? Notes { get; set; }
}

public sealed class LauncherPackage
{
    public string Id { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Size { get; set; }
    public string ExtractTo { get; set; } = ".";
    public bool Required { get; set; } = true;
    public string? Format { get; set; }
}

public sealed class SelfUpdateConfig
{
    public bool Enabled { get; set; }
    public string ManifestUrl { get; set; } = string.Empty;
    public string? ManifestSignatureUrl { get; set; }
    public string? ManifestPublicKeyPath { get; set; }
    public string InstallDir { get; set; } = "launcher-update";
    public string EntryPoint { get; set; } = OperatingSystem.IsWindows() ? "UeDtLauncher.exe" : "UeDtLauncher";
    /// <summary>Legacy JSON compatibility only. Portable slot updates do not use this setting.</summary>
    public bool AutoApply { get; set; }
}

/// <summary>Marker written next to the launcher binary when a staged self-update awaits apply.</summary>
public sealed class SelfUpdatePending
{
    public string StagedDir { get; set; } = string.Empty;
    public string EntryPoint { get; set; } = string.Empty;
    public string PreparedAtUtc { get; set; } = DateTimeOffset.UtcNow.ToString("O");
}

public sealed class WindowsIntegrationConfig
{
    public string AppName { get; set; } = "UE Digital Twin";
    public string Publisher { get; set; } = "UE-DT";
    public string? ShortcutName { get; set; } = "UE Digital Twin Launcher";
    public string? IconPath { get; set; }
    public bool CreateDesktopShortcut { get; set; }
    public bool CreateStartMenuShortcut { get; set; }
    public bool RegisterAppEntry { get; set; }
}

public sealed class LauncherManifest
{
    public string AppId { get; set; } = "ue-dt-app";
    public string Version { get; set; } = "0.0.0";
    public string Channel { get; set; } = "stable";
    public string Platform { get; set; } = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
    public string EntryPoint { get; set; } = string.Empty;
    public string? BaseUrl { get; set; }
    public List<ManifestFile> Files { get; set; } = new();
}

public sealed class ManifestFile
{
    public string Path { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long Size { get; set; }
    public string? Url { get; set; }
    public bool Executable { get; set; }
}

/// <summary>Settings for headless service mode (e.g. unattended pixel streaming servers).</summary>
public sealed class ServiceModeConfig
{
    public int IntervalSeconds { get; set; } = 300;
    public bool AutoRestartApp { get; set; } = true;
    public int StartupGraceSeconds { get; set; } = 5;
    public string? HealthCheckUrl { get; set; }
    public int HealthCheckTimeoutSeconds { get; set; } = 60;
    /// <summary>Legacy compatibility field; service-run does not perform automatic health-failure rollback.</summary>
    public bool RollbackOnHealthCheckFailure { get; set; } = true;
    /// <summary>Legacy compatibility field; no running process is identified or stopped by name.</summary>
    public string? ProcessName { get; set; }
}

/// <summary>Legacy PID document shape preserved for compatibility; current launches use supervised runtime records.
/// Existing legacy PID files still block unsafe mutation; this model does not authorize process termination.</summary>
public sealed class AppPidInfo
{
    public int Pid { get; set; }
    public string EntryPoint { get; set; } = string.Empty;
    public string StartedAtUtc { get; set; } = DateTimeOffset.UtcNow.ToString("O");
}

/// <summary>Snapshot of what is currently installed; used by rollback and service mode.</summary>
public sealed class InstallState
{
    public string Version { get; set; } = string.Empty;
    public string? Channel { get; set; }
    public string? Environment { get; set; }
    public string? Platform { get; set; }
    public string? ManifestSha256 { get; set; }
    public string InstalledAtUtc { get; set; } = DateTimeOffset.UtcNow.ToString("O");
    public string? LastBackupRoot { get; set; }
    public Dictionary<string, string> AppliedPackageHashes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> SkippedOptionalPackages { get; set; } = new();
}

public sealed record RemoteProjectAsset(string Url, string Sha256, long Size);

public sealed class UpdatePlan
{
    public List<ManifestFile> DownloadOrRepair { get; } = new();
    public List<string> Remove { get; } = new();

    [JsonIgnore]
    public bool HasChanges => DownloadOrRepair.Count > 0 || Remove.Count > 0;
}

public sealed record LauncherProgress(
    string Stage,
    string Message,
    double? Percent = null,
    long? BytesDownloaded = null,
    long? TotalBytes = null,
    int? FileIndex = null,
    int? FileCount = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LauncherPerformanceMetrics? Performance = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? PauseAvailable = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? CurrentBytesDownloaded = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RetryAfterSeconds = null);
