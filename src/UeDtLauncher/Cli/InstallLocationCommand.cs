using UeDtLauncher.Gui;

namespace UeDtLauncher;

public static partial class Program
{
    private static async Task<int> RunInstallLocationAsync(string[] args)
    {
        var action = args.FirstOrDefault();
        if (action == "adopt") return await RunInstallAdoptAsync(args[1..]);
        if (action is not ("show" or "set"))
            throw new CliArgumentException("install-location show 또는 install-location set <폴더>를 사용하세요.");
        var changeFolder = action == "set";
        var folder = changeFolder ? args.Skip(1).FirstOrDefault() : null;
        if (changeFolder && (string.IsNullOrWhiteSpace(folder) || folder.StartsWith("--", StringComparison.Ordinal)))
            throw new CliArgumentException("install-location set 뒤에 설치 폴더를 지정하세요.");

        for (var index = changeFolder ? 2 : 1; index < args.Length; index++)
        {
            switch (args[index].ToLowerInvariant())
            {
                case "--config":
                case "--layout" when changeFolder:
                case "--output" when !changeFolder:
                    index++;
                    break;
                case "--move-installed" when changeFolder:
                case "--new-install" when changeFolder:
                case "--error-details":
                    break;
                default:
                    throw new CliArgumentException("설치 위치의 옵션은 install-location --help에서 확인하세요.");
            }
        }
        var layout = Get(args, "--layout");
        if (layout is not (null or "short" or "versioned" or "simple"))
            throw new CliArgumentException("설치 구조는 --layout short, versioned, simple 중에서 선택하세요.");
        var configPath = Path.GetFullPath(ClientConfigPath(args));
        using var cancellation = new ConsoleCancellation();
        var token = cancellation.Token;
        var display = await JsonFiles.ReadAsync<LauncherConfig>(configPath, token);
        if (display.IsManagedDeployment)
            throw new CliArgumentException("관리형 설치 위치는 업데이트 서비스에서 관리합니다. 관리자에게 문의하세요.");
        LauncherBuildInfo.RequireClientRegistration(display);
        if (display.TargetPlatform != LauncherBuildInfo.Platform)
            throw new CliArgumentException("현재 PC의 플랫폼과 같은 런처 설정을 사용하세요.");
        var project = display.ProjectId ?? "default";
        ReleaseSidecar.Segment(project);
        var distribution = !string.IsNullOrWhiteSpace(display.DistributionServerUrl);
        if (layout is not null && !distribution)
            throw new CliArgumentException("--layout에는 배포 서버 등록 설정이 필요합니다.");
        var simple = SimpleInstallLayout.Find(display, project, display.TargetPlatform, configPath: configPath);
        var currentLayout = simple is null ? "versioned" : simple.IsShort ? "short" : "simple";
        var configuredRoot = PortableInstallLocation.ConfiguredRoot(display, configPath, project);
        if (!changeFolder)
        {
            await WriteQueryOutputAsync(PrepareQueryOutput(Get(args, "--output"), configPath, display),
                writer => ShowInstallLocation(writer, display, project, configuredRoot, distribution, simple));
            return 0;
        }

        LauncherSlotPaths.Writable(configPath);
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(LauncherSlotPaths.WritableTree(folder!)));
        var move = Has(args, "--move-installed");
        if (Has(args, "--new-install"))
        {
            if (!OperatingSystem.IsWindows() || move || layout is not null)
                throw new CliArgumentException("--new-install은 Windows의 새 설치에만 사용하세요.");
            await SetShortInstallAsync(configPath, display, destination, token);
            return 0;
        }
        var currentRoot = PortableInstallLocations.VersionedTrackRoot(display,
            PortableInstallLocations.ShortKey(project, display.Environment, display.Channel, display.TargetPlatform)) ?? configuredRoot;
        if (!move && layout is null && simple is null &&
            SafePath.FileSystemComparer.Equals(Path.TrimEndingDirectorySeparator(currentRoot), destination))
        {
            Console.WriteLine("현재 설정과 같은 폴더입니다. " + currentRoot);
            return 0;
        }
        ReleaseSelection? exact = null;
        if (move && distribution)
        {
            var selected = await LoadClientConfigAsync(configPath, token, readOnly: true);
            if (simple?.ReadInstallation(simple.Root)?.Release is { } active)
            {
                if (active.ProjectId != project || active.Platform != display.TargetPlatform)
                    throw new InvalidDataException("단순 폴더의 설치 기록과 선택한 프로젝트가 일치하지 않습니다.");
                selected.Environment = active.Environment;
                selected.Channel = active.Channel;
                selected.VersionPolicy = "exact";
                selected.RequestedVersion = active.Version;
            }
            using var http = SecureHttpClientFactory.Create(selected);
            await CatalogResolver.ResolveAsync(selected, http, cancellationToken: token);
            if (!selected.CatalogAuthenticated || selected.SelectedRelease is null)
                throw new InvalidDataException("새 위치에 설치할 서명된 배포를 확인할 수 없습니다.");
            if (simple is not null && selected.SimpleLayout != simple)
                throw new InvalidDataException("배포 트랙의 설치 위치가 다릅니다. 해당 트랙에서 위치를 변경해 주세요.");
            exact = selected.SelectedRelease;
        }
        if (move && layout is not null && layout != currentLayout)
            throw new CliArgumentException("설치 구조 전환과 기존 설치의 재설치를 각각 진행해 주세요.");
        var context = new LauncherUiOperationContext(false, project, exact?.Environment ?? display.Environment, exact?.Channel ?? display.Channel,
            display.TargetPlatform, exact is null ? display.VersionPolicy : "exact", exact?.Version ?? display.RequestedVersion, exact);
        var relocation = await PortableInstallLocation.ReadAsync(configPath, display, context, token);
        if (!move && (layout is not null || simple is not null))
        {
            await relocation.SetLayoutAsync(destination, layout ?? currentLayout, token);
            Console.WriteLine("설치 구조와 위치를 저장했습니다. " + destination);
        }
        else if (move)
        {
            var plan = await relocation.PrepareReinstallAsync(destination, token);
            Console.WriteLine("서명된 배포를 새 위치에 내려받아 검증한 뒤 전환합니다. " + plan.Destination.InstallDirectory);
            var progress = new ConsoleProgressReporter();
            await relocation.ReinstallAsync(plan, progress.Report, token);
            Console.WriteLine("새 설치 위치로 전환했습니다. " + plan.Destination.InstallDirectory);
        }
        else
        {
            var plan = await relocation.PrepareAsync(destination, token);
            relocation.Apply(plan, token);
            Console.WriteLine("설치 위치를 저장했습니다. " + plan.Root);
            if (!SafePath.FileSystemComparer.Equals(plan.Root, plan.InstallDirectory))
                Console.WriteLine("선택한 배포 경로 " + plan.InstallDirectory);
        }
        return 0;
    }

    private static async Task SetShortInstallAsync(string configPath, LauncherConfig display, string folder, CancellationToken token)
    {
        var source = await LoadClientConfigAsync(configPath, token, readOnly: true);
        using var http = SecureHttpClientFactory.Create(source);
        await CatalogResolver.ResolveAsync(source, http, cancellationToken: token);
        var project = source.ProjectId ?? "default";
        var context = new LauncherUiOperationContext(false, project, source.Environment, source.Channel,
            source.TargetPlatform, display.VersionPolicy, display.RequestedVersion, source.SelectedRelease);
        var manifest = await ManifestDownloader.DownloadAsync(source, http, cancellationToken: token);
        InstallPathLengthException? length = null;
        try { InstallPathLength.CheckBeforeDownload(source, manifest); }
        catch (InstallPathLengthException error) { length = error; }
        if (length is null) throw new InvalidOperationException("현재 설치 경로를 사용할 수 있습니다.");
        var edit = await PortableInstallLocation.ReadAsync(configPath, display, context, token);
        var proposal = edit.PrepareShortInstall(source, manifest, folder);
        await edit.ConfirmShortInstallAsync(proposal, token);
        Console.WriteLine("새 설치 위치를 저장했습니다. " + proposal.Destination.InstallDirectory);
    }

    private static void ShowInstallLocation(TextWriter writer, LauncherConfig config, string project, string root,
        bool distribution, SimpleInstallLayout? simple)
    {
        writer.WriteLine("설정의 설치 기본 폴더 " + root);
        var exactSelection = distribution && config.VersionPolicy == "exact" && !string.IsNullOrWhiteSpace(config.RequestedVersion)
            ? new ReleaseSelection(project, config.Environment, config.Channel, config.TargetPlatform, config.RequestedVersion)
            : null;
        exactSelection?.Validate();
        if (simple is not null)
        {
            if (exactSelection is { } selection)
            {
                if (PortableInstallLocations.Find(config, selection.ReleaseId, config.TargetPlatform) is { NewInstallOnly: true } chosen)
                    writer.WriteLine("선택한 배포 경로 " + chosen.InstallDirectory);
                else
                {
                    writer.WriteLine((simple.IsShort ? "짧은 폴더 " : "단순 폴더 ") + simple.Root);
                    writer.WriteLine("직전 설치 폴더 " + simple.Previous);
                }
                return;
            }
            writer.WriteLine((simple.IsShort ? "짧은 폴더 " : "단순 폴더 ") + simple.Root);
            writer.WriteLine("직전 설치 폴더 " + simple.Previous);
        }
        if (!distribution)
        {
            var legacyKey = PortableInstallLocations.LegacyKey(project, config.TargetPlatform);
            if (PortableInstallLocations.Find(config, legacyKey, config.TargetPlatform) is { } location)
                writer.WriteLine("선택한 설치 경로 " + location.InstallDirectory);
            return;
        }

        var trackKey = PortableInstallLocations.ShortKey(project, config.Environment, config.Channel, config.TargetPlatform);
        root = PortableInstallLocations.VersionedTrackRoot(config, trackKey) ?? root;
        if (simple is null) writer.WriteLine("버전별 폴더 " + root);
        var trackPrefix = string.Join('/', project, config.Environment, config.Channel) + "/";
        if (exactSelection is { } selected)
        {
            var exact = PortableInstallLocations.Find(config, selected.ReleaseId, config.TargetPlatform)?.InstallDirectory ??
                SafePath.ResolveInside(root, selected.ReleaseId);
            writer.WriteLine("선택한 배포 경로 " + exact);
            return;
        }
        writer.WriteLine("트랙 " + trackPrefix + config.TargetPlatform);
        if (config.PortableInstallLocations is null) return;
        foreach (var key in config.PortableInstallLocations.Keys
            .Where(value => value.StartsWith(trackPrefix, SafePath.FileSystemComparison) &&
                value.EndsWith("/" + config.TargetPlatform, SafePath.FileSystemComparison))
            .Order(StringComparer.Ordinal))
        {
            if (PortableInstallLocations.Find(config, key, config.TargetPlatform) is { } location &&
                (simple is null || location.NewInstallOnly))
                writer.WriteLine($"배포별 설치 경로 {key} · {location.InstallDirectory}");
        }
    }
}
