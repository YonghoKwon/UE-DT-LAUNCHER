using UeDtLauncher.Gui;

namespace UeDtLauncher;

public static partial class Program
{
    private sealed record ClientQueryTrack(string Environment, string Channel, string Platform,
        string? RecommendedVersion, string[] AvailableVersions);
    private sealed record ClientQueryProject(string ProjectId, string DisplayName, ClientQueryTrack[] Tracks);
    private sealed record ClientQueryInstallation(string State, string? InspectedVersion = null,
        string? InstalledVersion = null, string? PreviousInstalledVersion = null, string? ErrorCode = null);

    private static async Task<int> QueryClientAsync(string command, string[] args)
    {
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index].ToLowerInvariant())
            {
                case "--config":
                case "--format":
                case "--output":
                    index++; // Value presence and duplicates were validated before dispatch.
                    break;
                case "--error-details":
                    break;
                default:
                    throw new CliArgumentException($"{command}의 옵션은 --help에서 확인하세요.");
            }
        }

        var format = Get(args, "--format") ?? "text";
        if (format is not ("text" or "json"))
            throw new CliArgumentException("--format에 text 또는 json을 지정하세요.");
        var configPath = Path.GetFullPath(ClientConfigPath(args));
        using var cancel = new ConsoleCancellation();
        var token = cancel.Token;
        var display = await ReadClientDisplayAsync(configPath, token);
        var config = display.IsManagedDeployment ? ManagedClientContext.Create(display) :
            await LoadClientConfigAsync(configPath, token, readOnly: true);
        var platform = LauncherBuildInfo.Platform;
        if (config.TargetPlatform != platform)
            throw new CliArgumentException($"현재 PC의 플랫폼({platform})에 맞는 런처 설정을 사용하세요.");
        var output = PrepareQueryOutput(Get(args, "--output"), configPath, display);
        if (!config.IsManagedDeployment && string.IsNullOrWhiteSpace(config.DistributionServerUrl))
            throw new CliArgumentException("배포 서버가 등록된 설정 또는 관리형 화면 설정을 사용하세요.");
        if (command == "status") ValidateStatusSelection(config);

        void ReportWait(LauncherProgress progress)
        {
            if (format == "text" && progress.Stage is CatalogResolver.BusyWaitStage or "RateLimitWait")
                Console.Error.WriteLine(progress.Message);
        }

        var catalog = await CatalogSnapshotService.LoadAsync(config, platform, token, includeImages: false, progress: ReportWait);
        if (!config.IsManagedDeployment && !config.CatalogAuthenticated)
            throw new System.Security.Cryptography.CryptographicException("A signed Catalog is required.");
        if (command == "list")
        {
            var releasesByProject = catalog.Releases.ToLookup(release => release.ProjectId, StringComparer.Ordinal);
            var projects = catalog.Projects.Select(project => new ClientQueryProject(project.ProjectId, project.DisplayName,
                releasesByProject[project.ProjectId].GroupBy(release => (release.Environment, release.Channel))
                    .OrderBy(track => track.Key.Environment, StringComparer.Ordinal)
                    .ThenBy(track => track.Key.Channel, StringComparer.Ordinal)
                    .Select(group => ToQueryTrack(group.Key.Environment, group.Key.Channel, platform, catalog.SelectionPolicy, group))
                    .ToArray())).ToArray();
            if (format == "json") await WriteQueryJsonAsync(output, new { SchemaVersion = 1, Projects = projects });
            else await WriteQueryOutputAsync(output, writer => PrintClientQueryList(writer, projects));
            return 0;
        }

        var track = ToQueryTrack(config.Environment, config.Channel, platform, catalog.SelectionPolicy,
            catalog.Releases.Where(release => release.ProjectId == config.ProjectId &&
                release.Environment == config.Environment && release.Channel == config.Channel));
        var requested = config.VersionPolicy == "exact" ? config.RequestedVersion : track.RecommendedVersion;
        var selected = track.AvailableVersions.Contains(requested, StringComparer.Ordinal) ? requested : null;
        var inspection = selected ?? track.AvailableVersions.FirstOrDefault();
        var installation = inspection is null ? new ClientQueryInstallation("unverified", ErrorCode: "no-authorized-release") :
            await InspectClientInstallationAsync(config, track, inspection, ReportWait, token);
        var operation = selected is null ? "list" :
            installation.State == "needs-repair" || installation.ErrorCode == "installation-record-missing" ? "run --repair --no-launch" :
            installation.ErrorCode is not null ? "status" : "run";
        var nextCommand = QuoteClientCommand(operation, configPath);
        if (format == "json")
            await WriteQueryJsonAsync(output, new { SchemaVersion = 1, config.ProjectId, Track = track, RequestedVersion = requested,
                SelectedVersion = selected, Installation = installation, NextCommand = nextCommand });
        else await WriteQueryOutputAsync(output, writer => PrintClientQueryStatus(writer, config.ProjectId!, track, selected, installation, nextCommand));
        return inspection is not null && installation.ErrorCode is not null ? 1 : 0;
    }

    private static void ValidateStatusSelection(LauncherConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ProjectId))
            throw new CliArgumentException("status는 설정 파일에서 선택한 프로젝트가 필요합니다. list로 허용 프로젝트를 확인하세요.");
        ReleaseSidecar.Segment(config.ProjectId);
        KnownValues.ValidateReleaseTuple(config.TargetPlatform, config.Environment, config.Channel);
        if (config.VersionPolicy is not ("latest" or "exact") ||
            config.VersionPolicy == "exact" && string.IsNullOrWhiteSpace(config.RequestedVersion))
            throw new CliArgumentException("설정의 versionPolicy와 requestedVersion을 확인하세요.");
        if (config.VersionPolicy == "exact") ReleaseSidecar.Segment(config.RequestedVersion!);
    }

    private static ClientQueryTrack ToQueryTrack(string environment, string channel, string platform,
        string? selectionPolicy, IEnumerable<CatalogReleaseOption> releases)
    {
        var options = releases.ToArray();
        var recommended = CatalogRecommendation.Find(selectionPolicy, options, release => release.IsLatest);
        return new(environment, channel, platform, recommended?.Version,
            options.Select(release => release.Version).Distinct(StringComparer.Ordinal).ToArray());
    }

    private static async Task<ClientQueryInstallation> InspectClientInstallationAsync(LauncherConfig config,
        ClientQueryTrack track, string version, Action<LauncherProgress> progress, CancellationToken token)
    {
        var selection = new ReleaseSelection(config.ProjectId!, track.Environment, track.Channel, track.Platform, version);
        var context = new LauncherUiOperationContext(config.IsManagedDeployment, selection.ProjectId, selection.Environment,
            selection.Channel, selection.Platform, "exact", version, selection);
        try
        {
            var checkedRelease = await LauncherUiOperations.CheckAsync(context, config, progress, token);
            context.Validate(checkedRelease);
            if (!context.Managed && !config.CatalogAuthenticated)
                throw new System.Security.Cryptography.CryptographicException("A signed Catalog is required.");
            var status = checkedRelease.Status;
            var updateAvailable = checkedRelease.Config.SimpleLayout is not null && status.IsInstalled &&
                status.UpdateRequired && status.InstalledVersion != version;
            if (status.AvailableVersion != version || status.IsInstalled && status.InstalledVersion != version && !updateAvailable)
                throw new InvalidDataException("Installation status did not match the authorized release.");
            var previous = status.PreviousInstallation?.Release;
            var previousVersion = previous is not null && (previous with { Version = version }) == selection &&
                track.AvailableVersions.Contains(previous.Version, StringComparer.Ordinal) ? previous.Version : null;
            if (!status.IsInstalled && checkedRelease.Runtime is not { Code: "new-install" })
                return new("unverified", version, PreviousInstalledVersion: previousVersion, ErrorCode:
                    checkedRelease.Runtime is null ? "installation-status-unavailable" : "installation-record-missing");
            return new(!status.IsInstalled ? "not-installed" : updateAvailable ? "update-available" :
                status.UpdateRequired ? "needs-repair" : "installed",
                version, status.InstalledVersion, previousVersion);
        }
        catch (Exception error) when (error is OperationCanceledException
            ? !token.IsCancellationRequested
            : error is TimeoutException || LauncherUpdateStartup.Expected(error))
        {
            return new("unverified", version, ErrorCode: LauncherFailure.Code(error));
        }
    }

    private static void PrintClientQueryList(TextWriter writer, ClientQueryProject[] projects)
    {
        if (projects.Length == 0) writer.WriteLine("이 PC에서 받을 수 있는 프로그램이 없습니다.");
        foreach (var project in projects)
        {
            writer.WriteLine($"{project.DisplayName} ({project.ProjectId})");
            foreach (var track in project.Tracks)
                writer.WriteLine($"  {TrackHeading(track)} · 권장 {track.RecommendedVersion ?? "미지정"} · 받을 수 있는 버전 {string.Join(", ", track.AvailableVersions)}");
        }
    }

    private static void PrintClientQueryStatus(TextWriter writer, string project, ClientQueryTrack track, string? selected,
        ClientQueryInstallation installation, string nextCommand)
    {
        writer.WriteLine($"{project} · {TrackHeading(track)}");
        writer.WriteLine($"권장 버전 {track.RecommendedVersion ?? "미지정"}");
        writer.WriteLine($"선택한 버전 {selected ?? "없음"}");
        writer.WriteLine($"받을 수 있는 버전 {(track.AvailableVersions.Length == 0 ? "없음" : string.Join(", ", track.AvailableVersions))}");
        if (installation.InspectedVersion is not null) writer.WriteLine($"설치 확인 대상 {installation.InspectedVersion}");
        var detail = installation.State switch
        {
            "installed" => $"설치됨 · {installation.InstalledVersion}",
            "needs-repair" => $"파일 확인 필요 · {installation.InstalledVersion}",
            "update-available" => $"업데이트 가능 · 현재 {installation.InstalledVersion}",
            "not-installed" => "미설치",
            _ => installation.ErrorCode == "installation-record-missing"
                ? "설치 상태 확인 필요 (복구 권장)" : "확인하지 못했습니다"
        };
        writer.WriteLine($"설치 상태 {detail}");
        if (installation.PreviousInstalledVersion is not null)
            writer.WriteLine($"이전 설치 기록 {installation.PreviousInstalledVersion}");
        writer.WriteLine($"다음 명령 {nextCommand}");
    }

    private static string TrackHeading(ClientQueryTrack track) =>
        $"{track.Environment}/{track.Channel}/{track.Platform}";

    private static string QuoteClientCommand(string command, string configPath)
    {
        static string Quote(string value) => "'" + value.Replace("'", OperatingSystem.IsWindows() ? "''" : "'\"'\"'") + "'";
        var executable = Environment.ProcessPath ?? (OperatingSystem.IsWindows() ? "UeDtLauncher.exe" : "UeDtLauncher");
        return (OperatingSystem.IsWindows() ? "& " : "") + $"{Quote(executable)} {command} --config {Quote(configPath)}";
    }
}
