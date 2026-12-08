using System.Runtime.Versioning;
using System.Text.Json;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

public static partial class Program
{
    private static async Task<int> RunInstallAdoptAsync(string[] args)
    {
        if (!OperatingSystem.IsLinux()) throw new CliArgumentException("설치 위치 전환은 Linux에서 사용할 수 있습니다.");
        if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
            throw new CliArgumentException(InstallLocationAdoptUsage);
        var (configPath, layout, apply) = ParseAdoptOptions(args, 1, allowApply: true);
        return await AdoptLinuxAsync(args[0], configPath, layout, apply);
    }

    private static (string Config, string Layout, bool Apply) ParseAdoptOptions(string[] args, int start, bool allowApply)
    {
        string? path = null, layout = null;
        var apply = false;
        for (var index = start; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--config" when path is null && index + 1 < args.Length && !args[index + 1].StartsWith("--"):
                    path = args[++index];
                    break;
                case "--layout" when allowApply && layout is null && index + 1 < args.Length:
                    layout = args[++index];
                    if (layout is not ("simple" or "versioned"))
                        throw new CliArgumentException("--layout은 simple 또는 versioned를 지정하세요.");
                    break;
                case "--apply" when allowApply && !apply:
                    apply = true;
                    break;
                default:
                    throw new CliArgumentException(allowApply ? InstallLocationAdoptUsage : "doctor --verify-install --config <설정>");
            }
        }
        if (string.IsNullOrWhiteSpace(path)) throw new CliArgumentException("--config에 런처 설정을 지정하세요.");
        return (Path.GetFullPath(path), layout ?? "simple", apply);
    }

    [SupportedOSPlatform("linux")]
    private static async Task<int> AdoptLinuxAsync(string folder, string configPath, string layout, bool apply)
    {
        using var cancellation = new ConsoleCancellation();
        var token = cancellation.Token;
        FileLogger? logger = null;
        var root = folder;
        try
        {
            root = LinuxAdoptionPath.Normalize(folder);
            var (config, display) = await ReadAdoptionConfigAsync(configPath, token);
            var selection = LocalAdoptionSelection(config);
            VersionedReleasePaths.Bind(config, selection, forLocationEdit: true);
            var context = new LauncherUiOperationContext(false, selection.ProjectId, selection.Environment, selection.Channel,
                selection.Platform, display.VersionPolicy, display.RequestedVersion, null);
            var relocation = await PortableInstallLocation.ReadAsync(configPath, display, context, token);
            var configuredRoot = config.SimpleLayout?.Root ??
                (VersionedReleasePaths.TrackRoot(config, selection) ?? config.VersionedInstallRoot);
            var configuredDestination = configuredRoot is not null && SafePath.IsInside(root, configuredRoot, StringComparison.Ordinal) ||
                SafePath.IsInside(root, config.InstallDir, StringComparison.Ordinal);
            var interrupted = PortableInstallLocation.InterruptedAdoptionPaths(config, configPath, root, layout, configuredDestination);
            if (interrupted.Count != 0) return WriteCleanupGuidance(root, interrupted);
            var info = LinuxAdoptionPath.Inspect(root);
            var candidates = PortableInstallLocation.AdoptionSources(config, selection).Where(candidate =>
                candidate.SimpleLayout is not null || Directory.Exists(candidate.InstallDir)).ToArray();
            var running = LinuxAdoptionPath.HasRunningApp(root, candidates.Select(candidate => candidate.InstallDir)) ||
                candidates.Any(candidate => RuntimeStore.Observe(candidate).State is RuntimeState.Running or RuntimeState.LaunchPending);
            var nonEmpty = info.Exists && Directory.EnumerateFileSystemEntries(root).Any();
            bool? damaged = null;
            if (nonEmpty)
            {
                var rootCandidates = candidates.Where(candidate => candidate.InstallDir == root ||
                    candidate.SimpleLayout is null &&
                    (VersionedReleasePaths.TrackRoot(candidate, candidate.SelectedRelease!) ?? candidate.VersionedInstallRoot) == root).ToList();
                if (rootCandidates.Count == 0 && (configuredRoot is not null && SafePath.IsInside(root, configuredRoot, StringComparison.Ordinal) ||
                    candidates.Any(candidate => SafePath.IsInside(root, candidate.InstallDir, StringComparison.Ordinal))))
                    damaged = true;
                foreach (var candidate in rootCandidates)
                    if ((damaged = await PortableInstallAudit.CheckManagedAsync(candidate, selection, configured: true, token)).HasValue) break;
                if (!damaged.HasValue &&
                    await PortableInstallAudit.ReadSimpleCandidateAsync(config, root, token) is { } detached)
                    damaged = await PortableInstallAudit.CheckManagedAsync(detached, selection, configured: false, token) ?? true;
            }
            var managed = damaged.HasValue;
            if (!managed) relocation.CheckAdoptionPreview(config, root, layout, selection);
            if (!apply)
            {
                var current = config.SimpleLayout is { } simple ? simple.IsShort ? "short" : "simple" : "versioned";
                var currentPaths = candidates.Select(candidate => candidate.InstallDir).Distinct(StringComparer.Ordinal).ToArray();
                Console.WriteLine("현재 " + current + " · " + (currentPaths.Length == 0
                    ? InstallDisplayPath(VersionedReleasePaths.TrackRoot(config, selection) ?? config.VersionedInstallRoot!)
                    : string.Join(", ", currentPaths.Select(InstallDisplayPath))));
                var state = !info.Exists ? "없음" : !nonEmpty ? "빈 폴더" : managed ? "런처 관리 폴더" : "수동 배포 파일 있음";
                Console.WriteLine($"대상 {InstallDisplayPath(root)} · {state} · 소유자 UID {info.Owner}" +
                    (info.Exists ? "" : $" (상위 폴더 {InstallDisplayPath(info.Anchor)})") +
                    $" · 쓰기 {(info.Writable ? "가능" : "불가")}");
                Console.WriteLine($"앱 {(running ? "실행 중" : "실행 감지 없음")} · service {InstallServiceCompatibility(layout)}");
            }
            if (nonEmpty && !managed)
            {
                // Check the entire manual tree before printing commands for the operator.
                var pending = new Stack<string>();
                pending.Push(root);
                while (pending.TryPop(out var directory))
                    foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                    {
                        token.ThrowIfCancellationRequested();
                        if (SafePath.IsReparsePoint(entry)) throw new IOException("설치 폴더에 링크가 있습니다.");
                        if (Directory.Exists(entry) && LinuxAdoptionPath.IsWorkName(Path.GetFileName(entry)))
                            return WriteCleanupGuidance(root, [entry]);
                        if (Path.GetFileName(entry) == SimpleInstallLayout.Metadata && directory != root &&
                            await PortableInstallAudit.ReadSimpleCandidateAsync(config, directory, token) is not null)
                        {
                            Console.WriteLine("하위에 런처 관리 설치 기록이 있습니다. 해당 설치의 같은 설정으로 run --repair --no-launch를 실행하세요.");
                            return 1;
                        }
                        if (Directory.Exists(entry)) pending.Push(entry);
                    }
                LinuxAdoptionPath.RequireSafeTarget(root);
                LinuxAdoptionPath.RequireNoMount(root);
                var concurrent = PortableInstallLocation.InterruptedAdoptionPaths(config, configPath, root, layout, configuredDestination);
                if (concurrent.Count != 0) return WriteCleanupGuidance(root, concurrent);
                Console.WriteLine("앱(스트리밍)을 멈춘 뒤 이 폴더를 비우세요. 다음 중 하나를 실행하세요.");
                WriteCleanupGuidance(root, [root]);
                if (apply) Console.Error.WriteLine($"FAIL path={InstallDisplayPath(root)} version=- log=-");
                return apply || running ? 1 : 0;
            }
            if (damaged == true)
            {
                Console.WriteLine("런처 관리 폴더가 손상되었습니다. 해당 설치의 같은 설정으로 run --repair --no-launch를 실행하세요.");
                return 1;
            }
            if (running && !managed) throw new IOException("앱이 실행 중입니다. 앱(스트리밍)을 멈춘 뒤 다시 실행하세요.");
            if (!apply) return 0;
            if (managed && !configuredDestination) throw new IOException("이미 런처가 관리하는 설치 폴더입니다.");
            if (!managed && !info.Writable) throw new UnauthorizedAccessException("설치 폴더에 쓸 권한이 없습니다.");
            LauncherSlotPaths.Writable(configPath);
            logger = new FileLogger(config.LogDir, pruneOldLogs: false);
            try
            {
                var result = await relocation.AdoptAsync(root, layout, logger, token);
                var status = result.Already ? " · 이미 전환됨" : "";
                Console.WriteLine($"OK path={InstallDisplayPath(result.Path)} version={result.Version} log={InstallDisplayPath(logger.CurrentLogPath)}{status}");
                return 0;
            }
            catch (PortableInstallLocation.AdoptionInterruptedException)
            {
                var concurrent = PortableInstallLocation.InterruptedAdoptionPaths(config, configPath, root, layout, configuredDestination);
                if (concurrent.Count == 0) throw;
                return WriteCleanupGuidance(root, concurrent);
            }
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error))
        {
            var detail = DiagnosticRedactor.Redact(error.Message);
            logger?.Log(LauncherLogLevel.Error, "Adopt", detail, exception: error);
            var message = " · " + SingleInstallLine(detail) + (apply ? " 같은 명령을 다시 실행하세요." : "");
            Console.Error.WriteLine($"FAIL path={InstallDisplayPath(root)} version=- log={(logger is null ? "-" : InstallDisplayPath(logger.CurrentLogPath))}{message}");
            return token.IsCancellationRequested ? 130 : 1;
        }
    }

    [SupportedOSPlatform("linux")]
    private static int WriteCleanupGuidance(string root, IReadOnlyList<string> directories)
    {
        var suffix = ".manual-backup-" + DateTime.Now.ToString("yyyyMMddHHmmssfff",
            System.Globalization.CultureInfo.InvariantCulture);
        var renames = new List<string>();
        foreach (var path in directories)
        {
            var backup = path != root && SafePath.IsInside(root, path, StringComparison.Ordinal)
                ? Path.Combine(Path.GetDirectoryName(root)!, Path.GetFileName(path) + suffix)
                : path + suffix;
            LinuxAdoptionPath.RequireSafeTarget(path);
            LinuxAdoptionPath.Inspect(path);
            LinuxAdoptionPath.RequireSafeTarget(backup);
            LinuxAdoptionPath.Inspect(backup);
            if (!Directory.Exists(path)) throw new IOException("안내할 폴더의 실제 경로를 확인할 수 없습니다.");
            renames.Add($"mv -T --no-clobber -- {LinuxAdoptionPath.Quote(path)} {LinuxAdoptionPath.Quote(backup)}");
        }
        Console.WriteLine(string.Join(" && ", renames));
        Console.WriteLine("rm -rI --one-file-system --preserve-root=all -- " +
            string.Join(" ", directories.Select(LinuxAdoptionPath.Quote)));
        Console.WriteLine("비운 뒤 같은 명령을 다시 실행하세요.");
        return 1;
    }

    private static async Task<(LauncherConfig Config, LauncherConfig Display)> ReadAdoptionConfigAsync(string path, CancellationToken token)
    {
        var display = await ReadClientDisplayAsync(path, token);
        if (display.IsManagedDeployment || display.TargetPlatform != LauncherBuildInfo.Platform ||
            string.IsNullOrWhiteSpace(display.DistributionServerUrl))
            throw new CliArgumentException("Linux 배포 서버에 등록한 portable 런처 설정을 사용하세요.");
        return (await LoadClientConfigAsync(path, token, readOnly: true), display);
    }

    private static ReleaseSelection LocalAdoptionSelection(LauncherConfig config)
    {
        var project = config.ProjectId ?? "default";
        var release = new ReleaseSelection(project, config.Environment, config.Channel, config.TargetPlatform,
            config.RequestedVersion ?? "preview");
        release.Validate();
        return release;
    }

    private static async Task<int> VerifyPortableInstallAsync(string[] args)
    {
        if (!OperatingSystem.IsLinux()) throw new CliArgumentException("설치 검증은 Linux에서 사용할 수 있습니다.");
        if (args.Count(arg => arg == "--verify-install") != 1)
            throw new CliArgumentException("doctor --verify-install --config <설정>");
        var (path, _, _) = ParseAdoptOptions(args.Where(arg => arg != "--verify-install").ToArray(), 0, allowApply: false);
        using var cancellation = new ConsoleCancellation();
        var token = cancellation.Token;
        var (config, display) = await ReadAdoptionConfigAsync(path, token);
        var layout = SimpleInstallLayout.Find(config, config.ProjectId ?? "default", config.TargetPlatform);
        var selected = LocalAdoptionSelection(config);
        var installed = layout is not null
            ? await PortableInstallAudit.FindSimpleInstallationAsync(layout, selected, token)
            : config.VersionPolicy == "latest" ? PortableInstallAudit.FindVersionedInstallation(config, selected) : null;
        if (installed is not null)
        {
            config.VersionPolicy = "exact";
            config.RequestedVersion = installed.Version;
        }
        using var http = SecureHttpClientFactory.Create(config);
        await CatalogResolver.ResolveAsync(config, http, cancellationToken: token);
        if (!config.CatalogAuthenticated || config.SelectedRelease is null)
            throw new InvalidDataException("검증할 서명 배포를 확인할 수 없습니다.");
        if (!Directory.Exists(config.InstallDir) && !File.Exists(config.InstallStatePath) && !File.Exists(config.InstalledManifestPath))
        {
            Console.WriteLine($"FAIL path={InstallDisplayPath(config.InstallDir)} version={config.SelectedRelease.Version} · 설치 기록 없음");
            return 1;
        }
        var signed = await ManifestDownloader.DownloadAsync(config, http, cancellationToken: token);
        var issues = await PortableInstallAudit.VerifyAsync(config, signed, token);
        Console.WriteLine($"{(issues.Count == 0 ? "OK" : "FAIL")} path={InstallDisplayPath(config.InstallDir)} version={signed.Manifest.Version}");
        if (issues.Count == 0) return 0;
        Console.WriteLine("런처 관리 폴더가 외부에서 바뀌었습니다.");
        Console.WriteLine(display.VersionPolicy == "exact" && display.RequestedVersion == signed.Manifest.Version
            ? "같은 설정으로 run --repair --no-launch를 실행해 다시 설치하세요."
            : $"설정에서 {signed.Manifest.Version} 버전을 정확히 지정한 뒤 run --repair --no-launch를 실행하세요.");
        Console.WriteLine("추가 파일이나 표식 누락으로 설치가 멈추면 앱을 멈추고 별도 파일을 보관한 뒤 다시 실행하세요.");
        foreach (var issue in issues) Console.WriteLine(SingleInstallLine(issue));
        return 1;
    }

    private static string InstallDisplayPath(string path) => LinuxAdoptionPath.Quote(SingleInstallLine(path));
    private static string SingleInstallLine(string value) => string.Concat(value.Select(character =>
        char.IsControl(character) ? ' ' : character));
}
