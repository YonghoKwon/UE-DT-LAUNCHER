using System.Diagnostics;
using System.Reflection;
using System.Text;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static partial class ServerOverview
{
    internal const string RolloutHelp = "overview --rollout-check --expect <버전> [--clients id,id...] [--active <게시 경로>] --config server.json";

    internal static async Task<int> CheckRolloutAsync(string configPath, string[] args, TextWriter output, TextWriter error)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var mode = false;
        for (var index = 0; index < args.Length; index++)
        {
            var flag = args[index];
            if (flag == "--rollout-check" && !mode) { mode = true; continue; }
            if (flag is not ("--expect" or "--clients" or "--active") || index + 1 >= args.Length ||
                string.IsNullOrWhiteSpace(args[index + 1]) || args[index + 1].StartsWith("--", StringComparison.Ordinal) ||
                !options.TryAdd(flag, args[++index])) return BadArguments();
        }
        if (!options.TryGetValue("--expect", out var expected) ||
            !Version.TryParse(expected, out var parsed) || parsed.Build < 0 || parsed.Revision >= 0 ||
            expected != parsed.ToString()) return BadArguments();
        var ids = options.GetValueOrDefault("--clients")?.Split(',', StringSplitOptions.TrimEntries);
        if (ids is not null)
        {
            try { foreach (var id in ids) ReleaseSidecar.Segment(id); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { return BadArguments(); }
            if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) return BadArguments();
        }
        using var log = new StringWriter();
        bool healthy;
        try
        {
            var settings = await JsonFiles.ReadAsync<DistributionSettings>(configPath);
            healthy = await WriteRolloutReportAsync(settings, expected, ids, options.GetValueOrDefault("--active"), log);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            log.WriteLine($"조회 실패 · {ex.GetType().Name} · 서버 설정과 저장소, 진행 중인 PC 변경을 확인하세요.");
            healthy = false;
        }
        try
        {
            var path = WriteRolloutLog(log.ToString());
            output.WriteLine($"{(healthy ? "✅" : "❌")} 반영 점검 {expected} · 로그 {path}");
            return healthy ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            error.WriteLine("❌ 반영 점검 · 홈의 ~/uedt-update-logs/checks 폴더를 확인하세요.");
            return 1;
        }

        int BadArguments()
        {
            error.WriteLine("❌ 반영 점검 · " + RolloutHelp);
            return 2;
        }
    }

    private static async Task<bool> WriteRolloutReportAsync(DistributionSettings settings, string expected,
        string[]? ids, string? active, TextWriter log)
    {
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        using var lease = DistributionMaintenanceLease.Acquire(store.Root, false, create: false, openExistingLock: true);
        ClientEnrollment.RequireNoClientPolicyChange(store.Root);
        var snapshot = store.Authority.ReadSnapshot();
        var audit = snapshot.Store.ReadAudit(snapshot).ToArray();
        var now = DateTimeOffset.UtcNow;
        var rows = await ClientEnrollment.ListClientsAsync(settings, CredentialAuthority.ClientInventory(snapshot, audit), audit, now);
        var catalog = store.Catalog.Snapshot(snapshot);
        var publish = active is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(active));
        var activeTarget = publish is null ? null : ResolveActivePublish(publish);
        var informationalVersion = activeTarget is null
            ? typeof(ServerOverview).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            : FileVersionInfo.GetVersionInfo(Path.Combine(activeTarget, "server-linux-x64", "UeDtLauncher.DistributionServer.dll")).ProductVersion;
        var build = informationalVersion?.Split(['+', '-'], 2)[0];
        var healthy = build == expected;
        log.WriteLine($"서버 버전 | {build} | 목표 {expected} | {(healthy ? "통과" : "실패")}");
        foreach (var platform in new[] { "windows-x64", "linux-x64" })
        {
            var track = EnrollmentInputs.LauncherTrack.Replace(':', '/') + "/" + platform;
            var recommended = ReleasePromotions.Inspect(catalog, track).RecommendedRelease;
            var version = catalog.Releases.FirstOrDefault(release => release.ReleaseId == recommended)?.Metadata.Version;
            log.WriteLine($"{platform} 권장판 | {version ?? "없음"} | {(version == expected ? "통과" : "실패")}");
            healthy &= version == expected;
        }
        log.WriteLine("ID | 런처 권한 | 목표 버전 허용 | 마지막 접속 UTC | 판정");
        var clients = rows.DistinctBy(row => row.ClientId).ToDictionary(row => row.ClientId, StringComparer.Ordinal);
        var selected = ids ?? clients.Values.Where(row => !row.ClientRevoked).Select(row => row.ClientId).ToArray();
        foreach (var id in selected)
        {
            if (!clients.TryGetValue(id, out var row) || row.ClientRevoked)
            {
                log.WriteLine($"{HumanText.Safe(id)} | 없음 | 아니요 | — | {(row is null ? "미등록" : "폐기")}");
                healthy = false;
                continue;
            }
            var grants = row.Grants.Where(grant => ClientEnrollment.ClientGrantTrack(grant) == EnrollmentInputs.LauncherTrack).ToArray();
            var allowed = grants.Any(grant => grant.Versions.Count == 0 || grant.Versions.Contains(expected, StringComparer.Ordinal));
            var status = allowed ? "통과" : "실패";
            if (ClientEnrollment.IsStale(row, now)) status += " · 주의: 30일 이상 접속 없음";
            log.WriteLine($"{HumanText.Safe(id)} | {(grants.Length > 0 ? "있음" : "없음")} | {(allowed ? "예" : "아니요")} | " +
                $"{row.LastAccessAtUtc?.ToUniversalTime().ToString("O") ?? "미확인"} | {status}");
            healthy &= allowed;
        }
        ClientEnrollment.RequireNoClientPolicyChange(store.Root);
        if (store.Authority.ReadSnapshot().Head.HeadSha256 != snapshot.Head.HeadSha256)
        {
            log.WriteLine("조회 중 저장소 상태가 바뀌었습니다. 반영 점검을 다시 실행하세요.");
            healthy = false;
        }
        if (publish is not null && ResolveActivePublish(publish) != activeTarget)
        {
            log.WriteLine("조회 중 활성 게시 경로가 바뀌었습니다. 반영 점검을 다시 실행하세요.");
            healthy = false;
        }
        return healthy;
    }

    private static string ResolveActivePublish(string publish)
    {
        var directory = new DirectoryInfo(publish);
        return directory.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? directory.FullName;
    }

    private static string WriteRolloutLog(string contents)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home)) throw new IOException("The operator home is unavailable.");
        var path = SafePath.ResolveInsideChecked(home, "uedt-update-logs/checks");
        if (OperatingSystem.IsLinux()) Directory.CreateDirectory(path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        else Directory.CreateDirectory(path);
        using var folder = EnrollmentDirectory.Open(path);
        var name = $"uedt-overview.{DateTime.UtcNow:yyyyMMddHHmmss}.{Guid.NewGuid():N}.log";
        var temporary = folder.Entry("." + name + ".tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var created = false;
        try
        {
            using (var stream = new FileStream(temporary, options))
            {
                created = true;
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                writer.Write(contents);
            }
            File.Move(temporary, folder.Entry(name), overwrite: false);
            created = false;
        }
        finally { if (created) File.Delete(temporary); }
        return "~/uedt-update-logs/checks/" + name;
    }
}
