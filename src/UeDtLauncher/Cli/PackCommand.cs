using System.Text.Json;
using System.Text.RegularExpressions;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

public static partial class Program
{
    private sealed record PackProject(string Id, string Name);

    private static async Task<int> PackAsync(string[] args)
    {
        if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
            throw new CliArgumentException("pack 뒤에 ZIP 또는 폴더 하나를 지정하세요.");
        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--project-profile":
                case "--config":
                    i++;
                    break;
                case "--error-details":
                    break;
                default:
                    throw new CliArgumentException("pack에는 ZIP 또는 폴더 하나만 지정하세요. 옵션은 pack --help에서 확인하세요.");
            }
        }

        if (Console.IsInputRedirected)
            throw new CliArgumentException("터미널에서 직접 실행하고 Enter를 눌러 확인하세요.");
        using var cancel = new ConsoleCancellation();
        var token = cancel.Token;
        var source = args[0];
        try
        {
            // The Unix Console reader echoes through Console.Out even when stdout is a file.
            // Reading the terminal device leaves echo on the terminal and JSON on stdout.
            using var terminalInput = OperatingSystem.IsLinux() ? new StreamReader("/dev/stdin", Console.InputEncoding) : null;
            return await PackageInputException.RunAsync(PackageInputPath(args, "--source", source),
                () => PackInteractiveAsync(source, Get(args, "--project-profile"), Get(args, "--config"),
                    prompt => ReadPackLineAsync(terminalInput ?? Console.In, prompt, token), token));
        }
        catch (OperationCanceledException)
        {
            Console.Error.WriteLine("패키지 만들기를 취소했습니다.");
            return 1;
        }
    }

    internal static async Task<int> PackInteractiveAsync(string source, string? profile, string? config,
        Func<string, Task<string>> read, CancellationToken token)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        var parent = Path.GetDirectoryName(source);
        if (parent is null || !Directory.Exists(source) &&
            (!File.Exists(source) || !source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("읽을 수 있는 ZIP 파일 또는 UE 패키징 폴더를 지정하세요.");

        var preference = Path.Combine(Path.GetDirectoryName(LauncherUiPreferences.DefaultPath)!, "pack-project.json");
        List<string> options = [];
        if (profile is not null)
        {
            options.AddRange(["--project-profile", profile]);
        }
        else
        {
            var projects = await ReadPackProjectsAsync(config, token);
            var project = await ChoosePackProjectAsync(projects, await ReadLastPackProjectAsync(preference, token), read);
            options.AddRange(["--project-id", project.Id, "--display-name", project.Name]);
        }
        var version = await ReadPackSegmentAsync("버전 (예: 1.2.3)", read);
        options.AddRange(["--version", version]);
        var input = await PackageInputException.RunAsync(profile ?? source,
            () => ReleaseMetadataInput.ReadAsync(options.ToArray(), detectPackage: true, requireDetection: true));
        // A profile supplies project details and paths. The package build determines the FTP track.
        input = input with { Detection = input.Detection! with { BuildTracks = null } };
        var release = input.Metadata;
        if (!IsPackProjectId(release.ProjectId))
            throw new InvalidDataException("3D 앱 프로젝트 ID를 지정하세요. 런처 ID는 사용할 수 없습니다.");

        var scan = new PackProgress();
        var plan = await PublishPackageArchive.PrepareAsync(source, release, null, input.Detection, token, scan);
        var stem = PackStem(release);
        var destination = Path.Combine(parent, stem);
        LauncherSlotPaths.WritableTree(destination);
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException($"결과 폴더가 이미 있습니다. '{destination}' · 이전 파일을 다른 곳에 보관하세요.");

        Console.Error.WriteLine($"{HumanText.Safe(release.DisplayName)} ({release.ProjectId}) · {version} · {release.Platform}");
        Console.Error.WriteLine($"{release.Build} · {release.Environment}/{release.Channel} · 파일 {plan.Files}개 · {HumanText.Size(plan.ExpandedBytes)}");
        Console.Error.WriteLine($"원본 경로 {DiagnosticRedactor.RedactLocalPath(source)}");
        Console.Error.WriteLine($"결과 폴더 {HumanText.Safe(destination)}");
        WriteDuplicateSummary(plan);
        if ((await read("파일 2개 만들기 · Enter로 확인")).Length != 0) throw new OperationCanceledException(token);
        token.ThrowIfCancellationRequested();

        await WriteDetectedPackageAsync(source, destination, input, plan, stem, new PackProgress(), token);
        await SaveLastPackProjectAsync(preference, release.ProjectId);
        const string command = "uedt-server app add";
        var sidecarFile = stem + ".release.json";
        var hash = release.PackageSha256;
        Console.Error.WriteLine($"FTP로 올릴 파일 2개 · {release.PackageFile} / {sidecarFile}");
        Console.Error.WriteLine($"SHA-256 {hash[..8]}…{hash[^8..]}");
        Console.Error.WriteLine(command);
        MachineStdout().WriteLine(JsonSerializer.Serialize(new
        {
            OutputDirectory = destination, release.ReleaseId, release.PackageFile, SidecarFile = sidecarFile,
            release.PackageSize, release.PackageSha256, ServerCommand = command, DuplicateFiles = plan.DuplicateFiles
        }, JsonFiles.Options));
        return 0;
    }

    internal static string PackStem(ReleaseSidecar release)
    {
        var stem = $"{release.ProjectId}-{release.Version}-{release.Platform}";
        if (stem.Length + ".release.json".Length > 255)
            throw new InvalidDataException("결과 파일 이름이 255자를 넘습니다. 더 짧은 버전을 입력하세요.");
        ReleaseSidecar.Relative(stem + ".release.json");
        return stem;
    }

    private static async Task<PackProject[]> ReadPackProjectsAsync(string? configPath, CancellationToken token)
    {
        try
        {
            var startup = LauncherStartupOptions.Discover(configPath is null ? [] : ["--config", configPath],
                baseDirectory: LauncherUpdateStartup.BaseDirectory);
            if (!startup.ConfigExists)
            {
                Console.Error.WriteLine("등록 설정이 없습니다. 프로젝트를 직접 입력하세요.");
                return [];
            }
            var display = await ReadClientDisplayAsync(startup.ConfigPath, token);
            var config = display.IsManagedDeployment ? ManagedClientContext.Create(display) :
                await LoadClientConfigAsync(startup.ConfigPath, token, readOnly: true);
            if (!config.IsManagedDeployment && string.IsNullOrWhiteSpace(config.DistributionServerUrl))
            {
                Console.Error.WriteLine("배포 서버 등록이 없습니다. 프로젝트를 직접 입력하세요.");
                return [];
            }
            var catalog = await CatalogSnapshotService.ReadCatalogAsync(config, token, requireSigned: true);
            var projects = catalog.Projects.Where(project => IsPackProjectId(project.ProjectId) &&
                    project.Releases.Any(release => CatalogSnapshotService.IsAllowed(config, release)))
                .OrderBy(project => project.ProjectId, StringComparer.Ordinal)
                .Select(project => new PackProject(project.ProjectId,
                    string.IsNullOrWhiteSpace(project.DisplayName) ? project.ProjectId : project.DisplayName)).ToArray();
            if (projects.Length == 0) Console.Error.WriteLine("허용된 앱이 없습니다. 프로젝트를 직접 입력하세요.");
            return projects;
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            (LauncherUpdateStartup.Expected(error) || error is TimeoutException or AgentOperationException))
        {
            var message = LauncherFailure.Code(error) switch
            {
                "integrity-failed" or "signing-key-mismatch" => "배포 목록의 서명을 확인하지 못했습니다.",
                "server-unavailable" or "timeout" or "service-unavailable" => "배포 서버 또는 업데이트 서비스에 연결하지 못했습니다.",
                "authentication-failed" or "access-denied" => "PC 등록 또는 목록 권한을 확인하지 못했습니다.",
                _ => "등록 설정이나 배포 목록을 읽지 못했습니다."
            };
            Console.Error.WriteLine(message + " 프로젝트를 직접 입력하세요.");
            return [];
        }
    }

    private static async Task<PackProject> ChoosePackProjectAsync(PackProject[] projects, string? last,
        Func<string, Task<string>> read)
    {
        var defaultIndex = Array.FindIndex(projects, project => project.Id == last);
        for (var i = 0; i < projects.Length; i++)
            Console.Error.WriteLine($"{i + 1}. {HumanText.Safe(projects[i].Name)} ({projects[i].Id})");
        var direct = projects.Length + 1;
        Console.Error.WriteLine($"{direct}. 직접 입력");
        Console.Error.WriteLine($"{direct + 1}. 새 프로젝트");
        while (true)
        {
            var choice = (await read(defaultIndex < 0 ? "프로젝트 번호" : $"프로젝트 번호 (Enter · {projects[defaultIndex].Id})")).Trim();
            if (choice.Length == 0 && defaultIndex >= 0) return projects[defaultIndex];
            if (!int.TryParse(choice, out var number) || number < 1 || number > direct + 1) continue;
            if (number < direct) return projects[number - 1];
            var id = await ReadPackSegmentAsync("프로젝트 ID", read, project: true, newProject: number > direct);
            while (true)
            {
                var name = (await read(number > direct ? "표시 이름" : $"표시 이름 (Enter · {id})")).Trim();
                if (name.Length == 0 && number == direct) return new(id, id);
                if (name.Length is > 0 and <= 128 && !name.Any(char.IsControl)) return new(id, name);
                Console.Error.WriteLine("표시 이름을 1~128자로 입력하세요.");
            }
        }
    }

    private static bool IsPackProjectId(string? id) =>
        id is not null && !id.Equals(PortableLauncherUpdate.Project, StringComparison.OrdinalIgnoreCase) && IsReleaseSegment(id);

    private static bool IsReleaseSegment(string value)
    {
        try { ReleaseSidecar.Segment(value); return true; }
        catch (InvalidDataException) { return false; }
    }

    private static async Task<string> ReadPackSegmentAsync(string prompt, Func<string, Task<string>> read,
        bool project = false, bool newProject = false)
    {
        while (true)
        {
            var value = (await read(prompt)).Trim();
            if ((project ? IsPackProjectId(value) : IsReleaseSegment(value)) &&
                (!newProject || Regex.IsMatch(value, @"\A[A-Za-z0-9][A-Za-z0-9-]*\z"))) return value;
            Console.Error.WriteLine(newProject ? "영문·숫자로 시작하고 영문·숫자·하이픈만 사용하세요."
                : "영문·숫자로 시작하고 영문·숫자·점·밑줄·하이픈을 사용하세요. (최대 128자)");
        }
    }

    private static async Task<string> ReadPackLineAsync(TextReader input, string prompt, CancellationToken token)
    {
        Console.Error.Write(prompt + "> ");
        Console.Error.Flush();
        var value = await Task.Run(input.ReadLine, token).WaitAsync(token);
        return value ?? throw new OperationCanceledException(token);
    }

    private static async Task<string?> ReadLastPackProjectAsync(string path, CancellationToken token)
    {
        try
        {
            using var file = File.OpenRead(path);
            return file.Length <= 1024 ? await JsonSerializer.DeserializeAsync<string>(file, cancellationToken: token) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static async Task SaveLastPackProjectAsync(string path, string id)
    {
        try { await JsonFiles.WriteAsync(path, id); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine("마지막 프로젝트를 기억하지 못했습니다.");
        }
    }
}
