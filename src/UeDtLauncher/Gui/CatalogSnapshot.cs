namespace UeDtLauncher.Gui;

public sealed class CatalogSnapshot
{
    public string? SelectionPolicy { get; init; }
    public string Status { get; init; } = "카탈로그 미확인";
    public List<CatalogProjectOption> Projects { get; init; } = new();
    public List<CatalogReleaseOption> Releases { get; init; } = new();
}

public sealed class CatalogProjectOption
{
    internal bool UsesProjectIdAsName { get; init; }
    public string? HeroPath { get; init; }
    public string? ThumbnailPath { get; init; }
    public string ProjectId { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public int ReleaseCount { get; init; }
}

public sealed class CatalogReleaseOption
{
    public string ProjectId { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Environment { get; init; } = string.Empty;
    public string Channel { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
    public bool IsLatest { get; init; }
    public string? Notes { get; init; }
    public string? Build { get; init; }
}

public static class CatalogSnapshotService
{
    public static Task<CatalogSnapshot> LoadAsync(LauncherConfig config, string currentPlatform, CancellationToken cancellationToken = default) =>
        LoadAsync(config, currentPlatform, cancellationToken, includeImages: true);

    internal static async Task<CatalogSnapshot> LoadAsync(LauncherConfig config, string currentPlatform,
        CancellationToken cancellationToken, bool includeImages, Action<LauncherProgress>? progress = null, string? cacheProfile = null,
        ManagedAgentClient? agent = null, string? imageCacheRoot = null)
    {
        if (!config.IsManagedDeployment && string.IsNullOrWhiteSpace(config.CatalogUrl))
        {
            return new CatalogSnapshot { Status = "직접 manifest 모드" };
        }

        var managedAgent = config.IsManagedDeployment ? agent ?? new ManagedAgentClient() : null;
        var catalog = await ReadCatalogAsync(config, cancellationToken, progress, managedAgent);

        var allowedProjects = new List<CatalogProjectOption>();
        var allowedReleases = new List<CatalogReleaseOption>();

        foreach (var project in catalog.Projects)
        {
            if (string.Equals(project.ProjectId, PortableLauncherUpdate.Project, StringComparison.OrdinalIgnoreCase)) continue;
            var releases = project.Releases
                .Where(release => string.Equals(release.Platform, currentPlatform, StringComparison.OrdinalIgnoreCase))
                .Where(release => IsAllowed(config, release))
                .ToList();

            if (releases.Count == 0) continue;

            allowedProjects.Add(new CatalogProjectOption
            {
                HeroPath = includeImages ? await LoadImageAsync(project.ProjectId, "hero", project.Hero, config, cacheProfile, cancellationToken, managedAgent, imageCacheRoot) : null,
                ThumbnailPath = includeImages ? await LoadImageAsync(project.ProjectId, "thumbnail", project.Thumbnail, config, cacheProfile, cancellationToken, managedAgent, imageCacheRoot) : null,
                ProjectId = project.ProjectId,
                DisplayName = string.IsNullOrWhiteSpace(project.DisplayName) ? project.ProjectId : project.DisplayName,
                UsesProjectIdAsName = string.IsNullOrWhiteSpace(project.DisplayName),
                ReleaseCount = releases.Count
            });

            allowedReleases.AddRange(releases.Select(release => new CatalogReleaseOption
            {
                ProjectId = project.ProjectId,
                Version = release.Version,
                Environment = release.Environment,
                Channel = release.Channel,
                Platform = release.Platform,
                IsLatest = release.IsLatest,
                Notes = release.Notes,
                Build = release.Build
            }));
        }

        return new CatalogSnapshot
        {
            SelectionPolicy = catalog.SelectionPolicy,
            Status = $"카탈로그 확인 완료 · 프로젝트 {allowedProjects.Count}개 · 릴리스 {allowedReleases.Count}개",
            Projects = allowedProjects
                .OrderBy(project => project.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ToList(),
            Releases = allowedReleases
                .OrderByDescending(release => release.IsLatest)
                .ThenByDescending(release => VersionSortKey.Parse(release.Version))
                .ToList()
        };
    }

    internal static bool IsAllowed(LauncherConfig config, DistributionRelease release) =>
        release.AllowedClientProfiles.Contains(config.ClientProfile, StringComparer.OrdinalIgnoreCase) &&
        (config.ClientProfile == "developer" || (release.Environment == "prod" && release.Channel == "stable"));

    internal static async Task<DistributionCatalog> ReadCatalogAsync(LauncherConfig config, CancellationToken token,
        Action<LauncherProgress>? progress = null, ManagedAgentClient? managedAgent = null, bool requireSigned = false)
    {
        if (config.IsManagedDeployment)
        {
            var response = await (managedAgent ?? new ManagedAgentClient()).SendStreamingAsync("catalog", null,
                value => progress?.Invoke(value.ToLauncherProgress()), cancellationToken: token);
            response.ThrowIfFailed();
            if (requireSigned && response.CatalogAuthenticated != true)
                throw new System.Security.Cryptography.CryptographicException("The Agent did not confirm a signed Catalog.");
            return response.Catalog ?? throw new InvalidDataException("배포 목록을 가져오지 못했습니다.");
        }
        using var http = SecureHttpClientFactory.Create(config, new DistributionReadRetry(seconds =>
            progress?.Invoke(DistributionReadRetry.WaitProgress(seconds))));
        var catalog = await CatalogResolver.DownloadCatalogAsync(config, http,
            (stage, message, percent) => progress?.Invoke(new LauncherProgress(stage, message, percent)),
            token, retryUnavailable: true);
        if (requireSigned && !config.CatalogAuthenticated)
            throw new System.Security.Cryptography.CryptographicException("A signed Catalog is required.");
        return catalog;
    }

    private static async Task<string?> LoadImageAsync(string projectId, string kind, RemoteProjectAsset? asset,
        LauncherConfig config, string? profile, CancellationToken token, ManagedAgentClient? agent, string? imageCacheRoot)
    {
        if (asset is null) return null;
        var cache = imageCacheRoot ?? LauncherSlotPaths.Default(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UE-DT Launcher", "images"));
        var scoped = ProjectAssetCache.IsProjectInfoAsset(asset);
        try
        {
            if (scoped)
                cache = ProjectAssetCache.ScopedDirectory(cache, asset, profile ?? config.ClientProfile, projectId, kind);
            var path = agent is not null
                ? await ProjectAssetCache.FindAsync(asset, cache, token)
                    ?? await agent.GetProjectAssetAsync(projectId, kind, cache, token, expected: asset)
                : await ProjectAssetCache.GetAsync(asset, config, cache, token);
            if (scoped && path is not null) ProjectAssetCache.PruneScopedDirectory(path);
            return path;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or UnauthorizedAccessException or UriFormatException)
        { return null; }
    }

    internal readonly record struct VersionSortKey(int Major, int Minor, int Patch, string Raw) : IComparable<VersionSortKey>
    {
        public static VersionSortKey Parse(string raw)
        {
            var cleaned = raw.Trim().TrimStart('v', 'V');
            var main = cleaned.Split('-', '+')[0];
            var parts = main.Split('.');
            return new VersionSortKey(ParsePart(parts, 0), ParsePart(parts, 1), ParsePart(parts, 2), raw);
        }

        public int CompareTo(VersionSortKey other)
        {
            var major = Major.CompareTo(other.Major);
            if (major != 0) return major;
            var minor = Minor.CompareTo(other.Minor);
            if (minor != 0) return minor;
            var patch = Patch.CompareTo(other.Patch);
            if (patch != 0) return patch;
            return string.Compare(Raw, other.Raw, StringComparison.OrdinalIgnoreCase);
        }

        private static int ParsePart(string[] parts, int index)
        {
            if (index >= parts.Length) return 0;
            return int.TryParse(parts[index], out var value) ? value : 0;
        }
    }
}
