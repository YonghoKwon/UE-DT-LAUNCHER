using System.Text;
using System.Text.Json;

namespace UeDtLauncher.Distribution;

internal static partial class ServerOverview
{
    internal const string Help = "overview [--section disk|projects|keys|clients|releases] [--format text|json] [--output 새-파일] --config server.json";

    internal static async Task<int> RunAsync(DistributionSettings settings, string configPath, string[] args, TextWriter output,
        TextWriter error, bool interactive)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var index = 0; index < args.Length; index++)
        {
            var flag = args[index];
            if (flag == "--error-details") continue;
            if (flag is not ("--section" or "--format" or "--output") || index + 1 == args.Length ||
                string.IsNullOrWhiteSpace(args[index + 1]) || args[index + 1].StartsWith("--", StringComparison.Ordinal) ||
                !options.TryAdd(flag, args[++index]))
                return BadArguments();
        }
        var section = options.GetValueOrDefault("--section");
        var format = options.GetValueOrDefault("--format", "text");
        if ((section is not null && !Sections.Contains(section, StringComparer.Ordinal)) || format is not ("text" or "json"))
            return BadArguments();
        var path = options.GetValueOrDefault("--output");

        using var cancel = new CancellationTokenSource();
        void Cancel(object? sender, ConsoleCancelEventArgs eventArgs)
        {
            eventArgs.Cancel = true;
            cancel.Cancel();
        }
        Console.CancelKeyPress += Cancel;
        try
        {
            if (interactive && (section is null or "disk")) error.WriteLine("저장 공간을 확인하고 있습니다. 중단하려면 Ctrl+C를 누르세요.");
            var report = await ReadAsync(settings, section, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            using var buffer = new StringWriter();
            if (format == "json") buffer.WriteLine(JsonSerializer.Serialize(report, JsonFiles.Options));
            else WriteText(buffer, report);
            if (path is null) await output.WriteAsync(buffer.ToString());
            else await SaveAsync(settings, configPath, path, buffer.ToString(), cancel.Token);
            return 0;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            error.WriteLine("상태 조회를 중단했습니다.");
            return 130;
        }
        finally { Console.CancelKeyPress -= Cancel; }

        int BadArguments()
        {
            error.WriteLine("조회 옵션을 확인하세요.");
            error.WriteLine(Help);
            return 2;
        }
    }

    private static void CheckExportPath(DistributionSettings settings, string configPath, string path)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var protectedDirectories = new[] { DiskRoot(settings.Root), AppContext.BaseDirectory,
            Path.GetDirectoryName(Path.GetFullPath(configPath))!,
            Path.GetDirectoryName(Path.GetFullPath(settings.SigningKeyPath))!,
            Path.GetDirectoryName(Path.GetFullPath(settings.PolicyPath))! };
        if (protectedDirectories.SelectMany(directory => new[] { directory, ResolveDirectory(directory) })
            .Any(directory => path.StartsWith(Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar, comparison) ||
                string.Equals(path, Path.TrimEndingDirectorySeparator(directory), comparison)))
            throw new ReleaseMaintenanceException("overview-output-path", "설정·키·저장소 밖의 새 파일을 선택하세요.");
    }

    private static string ResolveDirectory(string path)
    {
        var root = Path.GetPathRoot(path)!;
        var current = root;
        foreach (var part in path[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = new DirectoryInfo(Path.Combine(current, part));
            current = next.LinkTarget is null ? next.FullName : next.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
        }
        return current;
    }

    private static async Task SaveAsync(DistributionSettings settings, string configPath, string requested, string contents,
        CancellationToken token)
    {
        var path = Path.GetFullPath(requested);
        if (OperatingSystem.IsWindows() && (path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path[Path.GetPathRoot(path)!.Length..].Contains(':')))
            throw new ReleaseMaintenanceException("overview-output-path", "드라이브의 일반 파일 경로를 선택하세요.");
        var parent = Path.GetDirectoryName(path)!;
        using var directory = EnrollmentDirectory.Open(parent);
        var name = Path.GetFileName(path);
        var resolvedParent = OperatingSystem.IsLinux()
            ? new DirectoryInfo(directory.PathOnHandle).ResolveLinkTarget(returnFinalTarget: true)!.FullName : parent;
        CheckExportPath(settings, configPath, path);
        CheckExportPath(settings, configPath, Path.Combine(resolvedParent, name));
        var target = directory.Entry(name);
        if (Path.Exists(target))
            throw new ReleaseMaintenanceException("overview-output-exists", "같은 이름의 파일이 있습니다. 새 파일 이름을 입력하세요.");
        var temporary = directory.Entry(".overview-" + Guid.NewGuid().ToString("N") + ".tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
        if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var created = false;
        try
        {
            await using (var stream = new FileStream(temporary, options))
            {
                created = true;
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                await writer.WriteAsync(contents.AsMemory(), token);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, target, overwrite: false);
            created = false;
        }
        finally { if (created) File.Delete(temporary); }
    }

    internal static void WriteText(TextWriter output, IReadOnlyDictionary<string, SectionResult> report)
    {
        foreach (var result in report.Values)
        {
            switch (result.Data)
            {
                case DiskView disk:
                    output.WriteLine("[디스크]");
                    output.WriteLine($"{HumanText.Safe(disk.Root)} | 파일 합계 {HumanText.Size(disk.LogicalBytes)}");
                    OperationsConsoleTables.Disk(output, disk.Capacity);
                    OperationsConsoleTables.StorageAreas(output, disk.Directories);
                    output.WriteLine("프로젝트 / 트랙 | 크기");
                    foreach (var project in disk.Projects)
                    {
                        Row(output, project.ProjectId, HumanText.Size(project.Bytes));
                        foreach (var track in project.Tracks) Row(output, "  " + track.Track, HumanText.Size(track.Bytes));
                    }
                    break;
                case ProjectView[] projects:
                    output.WriteLine("[프로젝트]");
                    output.WriteLine("프로젝트 / 환경/채널/플랫폼 | 권장 버전 | 보관 / 상한 | 최근 게시 UTC");
                    foreach (var project in projects)
                    {
                        Row(output, project.ProjectId);
                        foreach (var track in project.Tracks)
                            Row(output, "  " + track.Track.Split('/', 2)[1], track.RecommendedVersion ?? "—",
                                $"{track.Published} / {(project.MaxReleasesPerTrack == 0 ? "제한 없음" : project.MaxReleasesPerTrack.ToString())}",
                                Date(track.LatestPublishedAtUtc));
                    }
                    break;
                case KeyView keys:
                    output.WriteLine("[키]");
                    output.WriteLine("서명 키 ID | 서명 파일 | 공개키 파일 | 공개키 SHA-256");
                    Row(output, keys.KeyId, Exists(keys.SigningFileExists), Exists(keys.PublicFileExists), keys.PublicKeySha256 ?? "—");
                    output.WriteLine("배포 신뢰 키 ID | 공개키 SHA-256");
                    foreach (var key in keys.TrustedKeys) Row(output, key.KeyId, key.Sha256);
                    output.WriteLine($"PC 키 유효 {keys.ValidDeviceKeys} · 폐기 {keys.RevokedDeviceKeys} · 만료 {keys.ExpiredDeviceKeys} | 토큰 {keys.Tokens}");
                    break;
                case ClientView[] clients:
                    output.WriteLine("[등록 PC]");
                    output.WriteLine("PC ID / 키 | 허용 주소 | 트랙 | 런처 | 업로드 | 상태 | 마지막 접속 UTC");
                    foreach (var client in clients)
                    {
                        var tracks = client.Grants.Select(grant => ClientEnrollment.ClientGrantTrack(grant) +
                            (grant.Versions.Count == 0 ? "" : $" ({string.Join(",", grant.Versions)})"));
                        Row(output, client.ClientId, string.Join(",", client.Addresses), string.Join(", ", tracks),
                            Exists(client.HasLauncherTrack), client.HasUploadPermission ? "허용" : "없음",
                            client.Revoked ? "폐기" : "등록", Date(client.LastAccessAtUtc));
                        foreach (var key in client.Keys)
                            Row(output, "  " + (key.KeyId ?? "키 없음"), "", "", "", key.HasUploadPermission ? "허용" : "없음",
                                key.State switch { "valid" => "유효", "revoked" => "폐기", "expired" => "만료", _ => "키 없음" });
                    }
                    break;
                case ReleaseView releases:
                    output.WriteLine("[접수·게시]");
                    output.WriteLine("최근 작업 ID | 상태 | 변경 UTC | 릴리스 ID");
                    foreach (var job in releases.Recent)
                        Row(output, job.JobId, OperationsConsoleTables.State(job.State), Date(job.UpdatedAtUtc), job.ReleaseId ?? "—");
                    break;
            }
            output.WriteLine($"판정 · {result.Verdict} | {result.Summary}");
            output.WriteLine();
        }
    }

    private static void Row(TextWriter output, params string[] cells) =>
        output.WriteLine(string.Join(" | ", cells.Select(HumanText.Safe)));

    private static string Date(DateTimeOffset? value) => value?.UtcDateTime.ToString("u") ?? "—";
    private static string Exists(bool present) => present ? "있음" : "없음";
}
