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
        CancellationToken cancellationToken, bool includeImages, Action<LauncherProgress>? progress = null)
    {
        if (!config.IsManagedDeployment && string.IsNullOrWhiteSpace(config.CatalogUrl))
        {
            return new CatalogSnapshot { Status = "직접 manifest 모드" };
        }

        DistributionCatalog catalog;
        if (config.IsManagedDeployment)
        {
            var response = await new ManagedAgentClient().SendStreamingAsync("catalog", null,
                value => progress?.Invoke(value.ToLauncherProgress()), cancellationToken: cancellationToken);
            response.ThrowIfFailed();
            if (response.Catalog is null) throw new InvalidDataException("배포 목록을 가져오지 못했습니다.");
            catalog = response.Catalog;
        }
        else
        {
            using var httpClient = SecureHttpClientFactory.Create(config, new DistributionReadRetry(seconds =>
                progress?.Invoke(new("RateLimitWait", DistributionReadRetry.WaitMessage(seconds)))));
            catalog = await CatalogResolver.DownloadCatalogAsync(config, httpClient, cancellationToken: cancellationToken);
        }

        var allowedProjects = new List<CatalogProjectOption>();
        var allowedReleases = new List<CatalogReleaseOption>();

        foreach (var project in catalog.Projects)
        {
            if (string.Equals(project.ProjectId, PortableLauncherUpdate.Project, StringComparison.OrdinalIgnoreCase)) continue;
            var releases = project.Releases
                .Where(release => string.Equals(release.Platform, currentPlatform, StringComparison.OrdinalIgnoreCase))
                .Where(release => release.AllowedClientProfiles.Any(profile => string.Equals(profile, config.ClientProfile, StringComparison.OrdinalIgnoreCase)))
                .Where(release => config.ClientProfile == "developer" || (release.Environment == "prod" && release.Channel == "stable"))
                .ToList();

            if (releases.Count == 0) continue;

            allowedProjects.Add(new CatalogProjectOption
            {
                HeroPath = includeImages ? await LoadImageAsync(project.ProjectId, "hero", project.Hero, config, cancellationToken) : null,
                ThumbnailPath = includeImages ? await LoadImageAsync(project.ProjectId, "thumbnail", project.Thumbnail, config, cancellationToken) : null,
                ProjectId = project.ProjectId,
                DisplayName = string.IsNullOrWhiteSpace(project.DisplayName) ? project.ProjectId : project.DisplayName,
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

    private static async Task<string?> LoadImageAsync(string projectId, string kind, RemoteProjectAsset? asset, LauncherConfig config, CancellationToken token)
    {
        if (asset is null) return null;
        var cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UE-DT Launcher", "images");
        if (!config.IsManagedDeployment) return await ProjectAssetCache.GetAsync(asset, config, cache, token);
        try { return await new ManagedAgentClient().GetProjectAssetAsync(projectId, kind, cache, token); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or OperationCanceledException or UnauthorizedAccessException)
        { return null; } // Never fall back to reading the machine credential in the GUI.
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
