using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static partial class ServerOverview
{
    internal const string RolloutHelp = "overview --rollout-check --expect <버전> [--clients 'ID 목록(공백 또는 쉼표)'] [--active <게시 경로>] --config server.json";

    internal static async Task<int> CheckServingPublishAsync(string configPath, string[] args, TextWriter output)
    {
        if (args is not ["--service-check", "--active", var publish] || string.IsNullOrWhiteSpace(publish))
        {
            output.WriteLine("overview --service-check --active <게시 경로> --config server.json");
            return 2;
        }
        var settings = await JsonFiles.ReadAsync<DistributionSettings>(configPath);
        var active = ResolveActivePublish(publish);
        var directory = Path.Combine(active, "server-linux-x64");
        var failure = await RolloutServiceIdentity.CheckAsync(settings, directory, ReadPublishVersion(directory));
        if (failure is null && ResolveActivePublish(publish) != active) failure = "활성 게시 경로 변경";
        output.WriteLine(failure is null ? "✅ 실행 서비스와 활성 게시본 일치" : "❌ " + failure);
        return failure is null ? 0 : 1;
    }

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
        var selection = options.GetValueOrDefault("--clients");
        var ids = selection is null ? null : Regex.Split(selection.Trim(), @"\s*,\s*|\s+");
        if (ids is not null)
        {
            try { foreach (var id in ids) ReleaseSidecar.Segment(id); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException) { return BadArguments(); }
            if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length) return BadArguments();
        }
        using var log = new StringWriter();
        var failures = new List<string>();
        var warnings = new List<string>();
        try
        {
            var settings = await JsonFiles.ReadAsync<DistributionSettings>(configPath);
            await WriteRolloutReportAsync(settings, expected, ids, options.GetValueOrDefault("--active"), log, failures, warnings);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            log.WriteLine($"조회 실패 · {ex.GetType().Name} · 서버 설정과 저장소, 진행 중인 PC 변경을 확인하세요.");
            failures.Add("설정·저장소 조회 실패");
        }
        try
        {
            var path = WriteRolloutLog(log.ToString());
            var verdict = failures.Count == 0 ? "✅" : "❌";
            var reason = failures.Count == 0
                ? (warnings.Count == 0 ? "" : " · 주의: " + string.Join(", ", warnings.Distinct(StringComparer.Ordinal)))
                : " · " + string.Join(", ", failures.Distinct(StringComparer.Ordinal));
            output.WriteLine($"{verdict} 반영 점검 {expected}{reason} · 로그 {path}");
            return failures.Count == 0 ? 0 : 1;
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

    private static async Task WriteRolloutReportAsync(DistributionSettings settings, string expected,
        string[]? ids, string? active, TextWriter log, List<string> failures, List<string> warnings)
    {
        var publish = active is null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(active));
        var activeTarget = publish is null ? null : ResolveActivePublish(publish);
        var serverDirectory = activeTarget is null ? AppContext.BaseDirectory : Path.Combine(activeTarget, "server-linux-x64");
        var build = activeTarget is null
            ? typeof(ServerOverview).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split(['+', '-'], 2)[0]
            : ReadPublishVersion(serverDirectory);
        var service = await RolloutServiceIdentity.CheckAsync(settings, serverDirectory, build);
        log.WriteLine(service is null ? "배포 서비스 | 실행 서비스와 활성 게시본 일치 | 통과" : $"배포 서비스 | {service} | 실패");
        if (service is not null) failures.Add(service);
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        using var lease = DistributionMaintenanceLease.Acquire(store.Root, false, create: false, openExistingLock: true);
        ClientEnrollment.RequireNoClientPolicyChange(store.Root);
        var snapshot = store.Authority.ReadSnapshot();
        var audit = snapshot.Store.ReadAudit(snapshot).ToArray();
        var now = DateTimeOffset.UtcNow;
        var inventory = CredentialAuthority.ClientInventory(snapshot, audit);
        var rows = await ClientEnrollment.ListClientsAsync(settings, inventory, audit, now);
        var catalog = store.Catalog.Snapshot(snapshot);
        if (!catalog.Ready)
        {
            log.WriteLine("권위 Catalog 준비 상태 | 실패");
            failures.Add("Catalog 준비 안 됨");
        }
        log.WriteLine($"서버 버전 | {build} | 목표 {expected} | {(build == expected ? "통과" : "실패")}");
        if (build != expected) failures.Add("서버 버전 불일치");
        foreach (var platform in new[] { "windows-x64", "linux-x64" })
        {
            var track = EnrollmentInputs.LauncherTrack.Replace(':', '/') + "/" + platform;
            var recommended = ReleasePromotions.Inspect(catalog, track).RecommendedRelease;
            var version = catalog.Releases.FirstOrDefault(release => release.ReleaseId == recommended)?.Metadata.Version;
            log.WriteLine($"{platform} 권장판 | {version ?? "없음"} | {(version == expected ? "통과" : "실패")}");
            if (version != expected) failures.Add($"{platform} 권장판 불일치");
        }
        log.WriteLine("ID | 런처 권한 | 목표 버전 허용 | 마지막 접속 UTC | 판정");
        var clients = rows.DistinctBy(row => row.ClientId).ToDictionary(row => row.ClientId, StringComparer.Ordinal);
        var selected = ids ?? clients.Values.Where(row => !row.ClientRevoked).Select(row => row.ClientId).ToArray();
        if (selected.Length == 0)
        {
            if (ids is not null)
            {
                log.WriteLine("지정한 등록 PC 0대 | 실패");
                failures.Add("확인할 수 없는 등록 ID");
            }
            else
            {
                log.WriteLine("활성 등록 PC 0대 | 주의 (신규·시험 서버)");
                warnings.Add("활성 등록 PC 0대");
            }
        }
        var keys = inventory.Keys.ToLookup(key => key.ClientId, StringComparer.Ordinal);
        var tokens = inventory.Tokens.ToLookup(token => token.Client, StringComparer.Ordinal);
        foreach (var id in selected)
        {
            if (!clients.TryGetValue(id, out var row) || row.ClientRevoked)
            {
                log.WriteLine($"{HumanText.Safe(id)} | 없음 | 아니요 | — | {(row is null ? "미등록" : "관리자 검토 대상 · 현재 확인 대상 아님")}");
                failures.Add("확인할 수 없는 등록 ID");
                continue;
            }
            var grants = row.Grants.Where(grant => ClientEnrollment.ClientGrantTrack(grant) == EnrollmentInputs.LauncherTrack).ToArray();
            var allowed = grants.Any(grant => grant.Versions.Count == 0 || grant.Versions.Contains(expected, StringComparer.Ordinal));
            var issues = new List<string>();
            if (!allowed) issues.Add("대상 버전 권한 없음");
            if (row.Addresses.Count == 0) issues.Add("허용 주소 없음");
            if (settings.AuthenticationMode == "request-signature-v1" &&
                !keys[id].Any(key => DistributionDeviceKeys.IsActive(key, now) && ValidRolloutDeviceKey(key)))
                issues.Add("유효한 서명 키 없음");
            if (settings.AuthenticationMode == "bearer" &&
                !tokens[id].Any(token => !token.Revoked && !CredentialLifecycle.IsExpired(token.ExpiresAtUtc, token.Expired, now)))
                issues.Add("유효한 토큰 없음");
            var status = issues.Count == 0 ? "통과" : "실패 · " + string.Join(", ", issues);
            if (ClientEnrollment.IsStale(row, now)) status += " · 관리자 검토 대상: 30일 이상 접속 없음";
            else if (row.LastAccessAtUtc is null) status += " · 관리자 검토 대상: 접속 이력 미확인";
            log.WriteLine($"{HumanText.Safe(id)} | {(grants.Length > 0 ? "있음" : "없음")} | {(allowed ? "예" : "아니요")} | " +
                $"{row.LastAccessAtUtc?.ToUniversalTime().ToString("O") ?? "미확인"} | {status}");
            failures.AddRange(issues);
        }
        ClientEnrollment.RequireNoClientPolicyChange(store.Root);
        if (store.Authority.ReadSnapshot().Head.HeadSha256 != snapshot.Head.HeadSha256)
        {
            log.WriteLine("조회 중 저장소 상태가 바뀌었습니다. 반영 점검을 다시 실행하세요.");
            failures.Add("저장소 상태 변경");
        }
        if (publish is not null && ResolveActivePublish(publish) != activeTarget)
        {
            log.WriteLine("조회 중 활성 게시 경로가 바뀌었습니다. 반영 점검을 다시 실행하세요.");
            failures.Add("활성 게시 경로 변경");
        }
    }

    private static string? ReadPublishVersion(string directory) =>
        FileVersionInfo.GetVersionInfo(Path.Combine(directory, "UeDtLauncher.DistributionServer.dll")).ProductVersion?.Split(['+', '-'], 2)[0];

    private static bool ValidRolloutDeviceKey(RegisteredDeviceKey key)
    {
        try { DeviceCredentials.ValidatePublic(new(1, key.KeyId, key.PublicKeyPem)); return true; }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException or CryptographicException) { return false; }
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
