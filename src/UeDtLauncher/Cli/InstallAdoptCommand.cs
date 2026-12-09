using System.Runtime.Versioning;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

public static partial class Program
{
    private static async Task<int> RunInstallAdoptAsync(string[] args)
    {
        if (!OperatingSystem.IsLinux()) throw new CliArgumentException("설치 위치 전환은 Linux에서 사용할 수 있습니다.");
        if (args.Length == 0) throw new CliArgumentException(InstallLocationAdoptUsage);
        var (path, versioned, apply, confirmedStopped) = ParseAdoptOptions(args[1..], adoption: true);
        return await AdoptLinuxAsync(args[0], path, versioned, apply, confirmedStopped);
    }

    private static (string Config, bool Versioned, bool Apply, bool ConfirmedStopped) ParseAdoptOptions(string[] args, bool adoption)
    {
        string? config = null, layout = null;
        var apply = false;
        var confirmedStopped = false;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--config" when config is null && index + 1 < args.Length && !args[index + 1].StartsWith("--"):
                    config = args[++index];
                    break;
                case "--layout" when adoption && layout is null && index + 1 < args.Length && args[index + 1] is "simple" or "versioned":
                    layout = args[++index];
                    break;
                case "--apply" when adoption && !apply:
                    apply = true;
                    break;
                case "--confirm-stopped" when adoption && !confirmedStopped:
                    confirmedStopped = true;
                    break;
                default:
                    throw new CliArgumentException(adoption ? InstallLocationAdoptUsage : VerifyInstallUsage);
            }
        }
        if (string.IsNullOrWhiteSpace(config)) throw new CliArgumentException("--config에 런처 설정을 지정하세요.");
        return (Path.GetFullPath(config), layout == "versioned", apply, confirmedStopped);
    }

    [SupportedOSPlatform("linux")]
    private static async Task<int> AdoptLinuxAsync(string folder, string configPath, bool versioned, bool apply,
        bool confirmedStopped)
    {
        using var cancellation = new ConsoleCancellation();
        var token = cancellation.Token;
        var root = folder;
        string? work = null;
        try
        {
            root = LinuxAdoptionPath.Normalize(folder);
            var info = LinuxAdoptionPath.Inspect(root);
            var (location, source) = await ReadAdoptionAsync(configPath, token);
            _ = PortableInstallLocation.CheckAdoptionService(source, versioned, preflight: true);
            var sources = PortableInstallLocation.AdoptionInstallations(source).ToArray();
            var occupied = info.Exists && Directory.EnumerateFileSystemEntries(root).Any();
            PortableInstallLocation.RequireAdoptionIdle(root, sources, confirmedStopped, inspectManualFiles: occupied);
            if (occupied)
            {
                if (sources.Any(candidate => SafePath.IsInside(root, candidate.InstallDir, StringComparison.Ordinal) &&
                    PortableInstallLocation.HasAdoptionEvidence(candidate)))
                    throw new IOException("현재 설치 경로입니다. doctor --verify-install로 설치를 확인해 주세요.");
                location.CheckAdoptionTarget(source, root, versioned);
                return ReportOccupiedAdoptionFolder(root, apply);
            }
            location.CheckAdoptionTarget(source, root, versioned);
            if (!info.Writable) throw new UnauthorizedAccessException("설치 폴더에 쓸 권한이 없습니다.");
            if (!apply)
            {
                var layout = versioned ? "versioned · 서비스 지원" : "simple · 고정 경로 · 서비스 미지원";
                Console.WriteLine($"OK path={AdoptionDisplayPath(root)} · {layout} · {(info.Exists ? "빈 폴더" : "새 폴더")} · 설치하려면 --apply를 추가하세요.");
                ReportAdoptionWorkPaths(root);
                return 0;
            }
            var installed = await location.AdoptAsync(source, root, versioned, confirmedStopped, path => work = path, token);
            Console.WriteLine($"OK path={AdoptionDisplayPath(installed.InstallDir)} version={installed.SelectedRelease!.Version} · 보존한 작업 폴더 {AdoptionDisplayPath(work!)}");
            return 0;
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error))
        {
            var detail = AdoptionFailureDetail(error);
            var retained = work is null ? "" : $" · 보존한 작업 폴더 {AdoptionDisplayPath(work)}";
            Console.Error.WriteLine($"FAIL path={AdoptionDisplayPath(root)} · {detail}{retained}");
            return token.IsCancellationRequested ? 130 : 1;
        }
    }

    [SupportedOSPlatform("linux")]
    private static int ReportOccupiedAdoptionFolder(string root, bool apply)
    {
        Console.WriteLine($"{(apply ? "FAIL" : "OK")} path={AdoptionDisplayPath(root)} · 수동 배포 또는 중단된 작업 파일이 있습니다. 보관하고 폴더를 비운 뒤 같은 명령을 다시 실행하세요.");
        ReportAdoptionWorkPaths(root);
        try
        {
            LinuxAdoptionPath.RequireNoLinksOrReservedEntries(root);
            if (!LinuxAdoptionPath.Inspect(root).Exists) return apply ? 1 : 0;
            var backup = root + ".manual-backup-" + Guid.NewGuid().ToString("N")[..12];
            LinuxAdoptionPath.RequireSafeTarget(backup);
            if (!LinuxAdoptionPath.Inspect(backup).Exists && LinuxFileAccess.CanWriteDirectory(Path.GetDirectoryName(root)!))
                Console.WriteLine($"mv -T --no-clobber -- {LinuxAdoptionPath.Quote(root)} {LinuxAdoptionPath.Quote(backup)}");
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error)) { /* Report the path only when a command cannot be verified. */ }
        return apply ? 1 : 0;
    }

    private static void ReportAdoptionWorkPaths(string root)
    {
        foreach (var work in LinuxAdoptionPath.WorkPaths(root).Take(4))
            Console.WriteLine($"작업 경로 {AdoptionDisplayPath(work)}");
    }

    [SupportedOSPlatform("linux")]
    private static async Task<(PortableInstallLocation Location, LauncherConfig Source)> ReadAdoptionAsync(string path, CancellationToken token)
    {
        var display = await ReadClientDisplayAsync(path, token);
        if (display.IsManagedDeployment || display.TargetPlatform != LauncherBuildInfo.Platform ||
            string.IsNullOrWhiteSpace(display.DistributionServerUrl))
            throw new CliArgumentException("Linux 배포 서버에 등록한 portable 런처 설정을 사용하세요.");
        var project = display.ProjectId ?? "default";
        var context = new LauncherUiOperationContext(false, project, display.Environment, display.Channel,
            display.TargetPlatform, display.VersionPolicy, display.RequestedVersion, null);
        var selection = new ReleaseSelection(project, display.Environment, display.Channel, display.TargetPlatform,
            display.RequestedVersion ?? "preview");
        selection.Validate();
        var location = await PortableInstallLocation.ReadAsync(path, display, context, token);
        return (location, location.ReadAdoptionSource(selection));
    }

    private static async Task<int> VerifyPortableInstallAsync(string[] args)
    {
        using var cancellation = new ConsoleCancellation();
        var token = cancellation.Token;
        string? destination = null, version = null;
        try
        {
            if (!OperatingSystem.IsLinux()) throw new CliArgumentException("설치 검증은 Linux에서 사용할 수 있습니다.");
            if (args.Count(arg => arg == "--verify-install") != 1) throw new CliArgumentException(VerifyInstallUsage);
            var (path, _, _, _) = ParseAdoptOptions(args.Where(arg => arg != "--verify-install").ToArray(), adoption: false);
            var (_, config) = await ReadAdoptionAsync(path, token);
            var track = config.SelectedRelease!;
            destination = config.InstallDir;
            version = config.VersionPolicy == "exact" ? track.Version : null;
            var installed = config.SimpleLayout is { } simple
                ? await PortableInstallAudit.FindSimpleInstallationAsync(simple, track, token)
                : config.VersionPolicy == "latest" ? PortableInstallAudit.FindVersionedInstallation(config, track) : null;
            if (installed is not null)
            {
                config.VersionPolicy = "exact";
                config.RequestedVersion = version = installed.Version;
                if (config.SimpleLayout is null) destination = VersionedReleasePaths.InstallDirectory(config, installed);
            }
            using var http = SecureHttpClientFactory.Create(config);
            await PortableInstallLocation.ResolveAdoptionReleaseAsync(config, http, token);
            destination = config.InstallDir;
            version = config.SelectedRelease!.Version;
            var signed = await ManifestDownloader.DownloadAsync(config, http, cancellationToken: token);
            var issues = await PortableInstallAudit.VerifyAsync(config, signed, token);
            Console.WriteLine($"{(issues.Count == 0 ? "OK" : "FAIL")} path={AdoptionDisplayPath(destination)} version={version}");
            if (issues.Count == 0) return 0;
            foreach (var issue in issues)
            {
                var line = AdoptionSingleLine(issue);
                Console.WriteLine(line);
                if (OperatorTerminalLog.Enabled) OperatorTerminalLog.WriteFailure(DiagnosticRedactor.Redact(line));
            }
            Console.WriteLine("앱을 종료하고 추가 파일을 보관한 뒤 표시된 버전의 설치를 점검해 주세요.");
            return 1;
        }
        catch (Exception error) when (error is CliArgumentException || LauncherUpdateStartup.Expected(error))
        {
            var detail = AdoptionFailureDetail(error);
            Console.WriteLine($"FAIL path={(destination is null ? "-" : AdoptionDisplayPath(destination))} version={version ?? "-"} · {detail}");
            OperatorTerminalLog.WriteFailure(detail);
            return error is CliArgumentException arguments ? arguments.ExitCode : token.IsCancellationRequested ? 130 : 1;
        }
    }

    private static string AdoptionFailureDetail(Exception error)
    {
        var detail = error.Message;
        if (error is PortableAdoptionJournalAccessException)
        {
            var guidance = LauncherGuidance.For(error);
            detail = $"{guidance.Message} {guidance.NextAction}";
        }
        return AdoptionSingleLine(DiagnosticRedactor.Redact(detail));
    }

    private static string AdoptionDisplayPath(string path) => LinuxAdoptionPath.Quote(AdoptionSingleLine(path));
    private static string AdoptionSingleLine(string value) => string.Concat(value.Select(character =>
        char.IsControl(character) || char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.Format
            ? '\uFFFD' : character));
}
