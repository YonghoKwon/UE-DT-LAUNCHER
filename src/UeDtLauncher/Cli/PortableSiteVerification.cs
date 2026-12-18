using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

public static partial class Program
{
    internal static bool ValidUpdateBuild(string version, string commit) =>
        Version.TryParse(version, out var parsed) && parsed.Build >= 0 && parsed.Revision < 0 &&
        parsed.ToString() == version && Regex.IsMatch(commit, @"\A[a-f0-9]{40}\z");

    private static bool MatchesUpdateBuild(string version, string commit) =>
        LauncherBuildInfo.Version == version + "+" + commit;

    private static async Task<int> RunUpdateCheckAsync(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            MachineStdout().WriteLine("update-check [--slot-only] --expect <버전> --commit <커밋> --config <설정>");
            return 0;
        }

        var slotOnly = args.FirstOrDefault() == "--slot-only";
        if (slotOnly) args = args[1..];
        var result = args switch
        {
            ["--expect", var version, "--commit", var commit, "--config", var configPath] =>
                await VerifyCurrentUpdateAsync(configPath, version, commit, slotOnly),
            ["--config", var configPath] when OperatingSystem.IsLinux() =>
                await VerifyLinuxPreparationAsync(configPath),
            _ => new UpdateCheckResult(2)
        };
        if (OperatingSystem.IsWindows() && _powerShellLineOutput)
        {
            MachineStdout().WriteLine(System.Text.Json.JsonSerializer.Serialize(new
            {
                rc = result.ExitCode, stage = result.Stage, build = LauncherBuildInfo.Version,
                slot = result.Slot, doctor = result.Doctor, nextAction = result.NextAction,
                supportId = result.SupportId, log = result.LogPath
            }));
        }
        else
        {
            if (OperatingSystem.IsLinux() && result.LogPath != "-" && result.ExitCode is >= 3 and <= 6)
            {
                Console.Error.WriteLine(result.LinuxFailureMessage ?? (result.ExitCode switch
                {
                    3 => "등록 설정을 확인하지 못했습니다. 이 PC의 등록 설정을 확인한 뒤 다시 실행하세요.",
                    4 => "런처 또는 설정 경로를 확인하지 못했습니다. 로그에서 경로와 폴더 권한을 확인하세요.",
                    5 => "활성 런처를 확인하지 못했습니다. 로그를 확인하고 기본 런처에서 다시 시작하세요.",
                    _ => "온라인 점검을 통과하지 못했습니다. 서버 연결과 등록 설정을 확인한 뒤 다시 실행하세요."
                }));
            }
            var target = result.Slot == "base" ? "base" : "active";
            MachineStdout().WriteLine(result.ExitCode == 0
                ? $"OK {target}={result.CheckedVersion ?? "-"} doctor={result.Doctor} log={result.LogPath}"
                : $"FAIL stage={result.Stage} rc={result.ExitCode} log={result.LogPath}");
        }
        return result.ExitCode;
    }

    [SupportedOSPlatform("linux")]
    private static async Task<UpdateCheckResult> VerifyLinuxPreparationAsync(string configPath)
    {
        var target = Path.Combine(LinuxFileAccess.AccountHome(), "bin", "uedt-linux");
        try
        {
            var expected = Convert.ToHexString(SHA256.HashData(ReadEmbeddedLinuxCliScript()));
            if (PortableUninstallFiles.Attributes(target) is not null &&
                string.Equals(ReadLinuxCliDigest(target), expected, StringComparison.OrdinalIgnoreCase))
                return await VerifyCurrentUpdateAsync(Path.GetFullPath(configPath), normalizeLegacyRegistration: true);
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        {
            Console.Error.WriteLine(error.Message);
        }
        var configDirectory = Path.GetDirectoryName(Path.GetFullPath(configPath));
        if (!string.IsNullOrWhiteSpace(configDirectory))
        {
            try
            {
                if (LinuxFileAccess.InspectPathIdentity(configDirectory) is { } dirInfo &&
                    (dirInfo.Uid != LinuxFileAccess.EffectiveUserId || (dirInfo.Mode & 0x612) != 0))
                {
                    Console.Error.WriteLine($"설정 폴더({configDirectory})가 공용·공유 권한이거나 이 사용자 전용 폴더로 확인되지 않아 권한을 자동으로 바꾸지 않았고, 짧은 명령(~/bin/uedt-linux) 설치·확인을 건너뛰었습니다.");
                    Console.Error.WriteLine("시스템 관리자와 폴더 공유 여부를 확인한 뒤, 이 사용자 전용 폴더로 설정을 옮기거나 권한을 조정하고 다시 실행하세요.");
                }
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
        }
        Console.Error.WriteLine($"현재 게시본의 짧은 명령을 확인하지 못했습니다: {target}");
        return new(4);
    }

    internal sealed record UpdateCheckResult(int ExitCode, string Slot = "unverified", string Doctor = "skipped",
        string? CheckedVersion = null, string? NextAction = null, string? SupportId = null, string LogPath = "-",
        string? LinuxFailureMessage = null)
    {
        internal string Stage => ExitCode switch
        {
            0 => "complete", 2 => "input", 3 => "config", 4 => "path", 5 => "active", 6 => "doctor", _ => "log"
        };
    }

    internal static async Task<UpdateCheckResult> VerifyCurrentUpdateAsync(string configPath, string? version = null, string? commit = null,
        bool slotOnly = false, CancellationToken cancellationToken = default, bool normalizeLegacyRegistration = false,
        bool waitForStartupLock = false)
    {
        // The UI has no operator-supplied expectation. Signed slot data and the
        // Windows placement receipt are checked independently by the verifier.
        var runningBuild = LauncherBuildInfo.Version.Split('+', 2);
        version ??= runningBuild[0];
        commit ??= runningBuild.Length == 2 ? runningBuild[1] : "";
        if (!Path.IsPathFullyQualified(configPath) || !ValidUpdateBuild(version, commit) ||
            Environment.ProcessPath is not { } executable)
            return new(2);

        var slot = LauncherSlotPaths.Find(Path.GetDirectoryName(executable)!);
        var windowsBase = slot is null && OperatingSystem.IsWindows() && !slotOnly;
        if (!windowsBase && !MatchesUpdateBuild(version, commit)) return new(2);

        var id = Guid.NewGuid().ToString("N");
        var logPath = "-";
        var slotState = "unverified";
        var online = "skipped";
        string? action = null;
        string? linuxFailureMessage = null;
        try
        {
            var directory = CreateUpdateCheckLogDirectory(id);
            logPath = Path.Combine(directory, "verify.log");
            var logOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read };
            if (OperatingSystem.IsLinux()) logOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var log = new StreamWriter(OperatingSystem.IsWindows() ? WindowsPortableStorage.CreatePrivateLog(logPath) :
                new FileStream(logPath, logOptions));
            await log.WriteLineAsync($"update-check utc={DateTimeOffset.UtcNow:O} build={LauncherBuildInfo.Version} supportId={id}");
            var bootstrap = slot is null ? executable : Path.Combine(slot.Bootstrap, Path.GetFileName(executable));
            var rc = slot is not null || windowsBase
                ? await CheckPortableSiteAsync(bootstrap, configPath, version, commit, true, log, executable,
                    slotOnly, cancellationToken: cancellationToken,
                    slotStatus: state => slotState = state, doctorStatus: (state, next) => (online, action) = (state, next),
                    normalizeLegacyRegistration: normalizeLegacyRegistration,
                    linuxFailureMessage: message => linuxFailureMessage = message, waitForStartupLock: waitForStartupLock)
                : 5;
            if (slot is null && rc == 5 && slotState != "absent")
                await log.WriteLineAsync("확인된 활성 슬롯에서 실행하세요.");
            await log.WriteLineAsync($"update-check rc={rc} slot={slotState} doctor={online}");
            return new(rc, slotState, online, slotState is "verified" or "base" ? version : null, action, id, logPath,
                linuxFailureMessage);
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error))
        {
            CliErrors.Write(Console.Error, error);
            return new(7, slotState, online, SupportId: id, LogPath: logPath);
        }
    }

    private static string CreateUpdateCheckLogDirectory(string id)
    {
        var basePath = OperatingSystem.IsWindows() ? Environment.SpecialFolder.LocalApplicationData : Environment.SpecialFolder.UserProfile;
        var root = Environment.GetFolderPath(basePath);
        if (!Path.IsPathFullyQualified(root)) throw new IOException("The update log root is unavailable.");
        if (OperatingSystem.IsLinux())
        {
            var existing = Path.Combine(root, "uedt-update-logs");
            // Older launchers could create this parent with the login umask.
            // Keep those support logs intact and use a private parent for new output.
            var legacyMode = Directory.Exists(existing) &&
                (LinuxFileAccess.InspectDirectory(existing).Mode & 0x12) != 0;
            root = legacyMode ? Path.Combine(root, "uedt-private-update-logs") : existing;
        }
        var directory = Path.Combine(root, "uedt-update-" + id);
        LauncherSlotPaths.CheckWrite(directory);
        ProtectedCredentialFile.CheckAncestors(directory);
        if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(directory);
        else if (OperatingSystem.IsLinux()) LinuxFileAccess.CreatePrivateDirectory(directory);
        return directory;
    }

    private static async Task<int> VerifyPortableSiteAsync(string[] args, bool verify)
    {
        if (args is not [var bootstrap, var configPath, var version, var commit] ||
            !Path.IsPathFullyQualified(bootstrap) || !Path.IsPathFullyQualified(configPath) ||
            !ValidUpdateBuild(version, commit) || !MatchesUpdateBuild(version, commit) ||
            LauncherBuildInfo.Edition != LauncherEdition.General)
            return 2;

        var rc = await CheckPortableSiteAsync(bootstrap, configPath, version, commit, verify, Console.Error);
        if (rc == 0 && verify) MachineStdout().WriteLine($"active={version} doctor=ok");
        return rc;
    }

    private static async Task<int> CheckPortableSiteAsync(string bootstrap, string configPath, string version,
        string commit, bool verify, TextWriter diagnostics, string? invokedExecutable = null, bool slotOnly = false,
        CancellationToken cancellationToken = default, Action<string>? slotStatus = null,
        Action<string, string?>? doctorStatus = null, bool normalizeLegacyRegistration = false,
        Action<string>? linuxFailureMessage = null, bool waitForStartupLock = false)
    {
        var stage = 3;
        try
        {
            var root = Path.GetDirectoryName(Path.GetFullPath(bootstrap))!;
            var update = new PortableLauncherUpdate(root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
            if (!string.Equals(Path.GetFileName(bootstrap), update.ExecutableName, StringComparison.Ordinal) ||
                !File.Exists(bootstrap) || LauncherSlotPaths.Find(root) is not null || LauncherUpdateStartup.IsManagedRoot(root))
                return stage;
            if (invokedExecutable is not null && OperatingSystem.IsLinux())
            {
                stage = 4;
                CheckLinuxUpdatePath(bootstrap, configPath, normalizeLegacyRegistration);
                stage = 3;
            }
            if (OperatingSystem.IsWindows()) stage = 4;
            using var registration = OperatingSystem.IsWindows()
                ? WindowsPortableStorage.OpenUpdateRegistration(configPath) : null;
            stage = 3;
            var config = await LoadClientConfigAsync(configPath, cancellationToken, readOnly: true);
            LauncherBuildInfo.RequireGuiRegistration(config);
            if (!PortableLauncherUpdate.Eligible(config) || config.TargetPlatform != LauncherBuildInfo.Platform)
                return stage;
            if (OperatingSystem.IsWindows())
            {
                stage = 4;
                var failures = update.InspectWindowsUpdateFolders();
                if (failures.Length != 0)
                {
                    var firstLaunchRegistration = !slotOnly && invokedExecutable is not null &&
                        SafePath.FileSystemComparer.Equals(invokedExecutable, bootstrap) &&
                        EnrollmentWizard.IsWindowsUserConfiguration(configPath, root) && WindowsFirstLaunch.IsKnown(configPath);
                    if (firstLaunchRegistration) WindowsFirstLaunch.ValidateLocation(root, bootstrap);
                    var reason = LauncherUpdateFolderFailure.Format(failures);
                    diagnostics.WriteLine(firstLaunchRegistration ? WindowsFirstLaunch.FormatLocationFailure(root, reason) : reason);
                    return stage;
                }
            }
            if (invokedExecutable is not null) stage = 4;
            using var paths = update.BindProtectedPaths(config, configPath);
            if (!verify) return 0;
            stage = 5;
            var lockWait = System.Diagnostics.Stopwatch.StartNew();
            SingleInstanceLock? lease;
            while (!update.TryLock(out lease))
            {
                if (!waitForStartupLock || lockWait.Elapsed >= TimeSpan.FromSeconds(5))
                {
                    diagnostics.WriteLine("런처 갱신을 다른 프로세스가 확인 중입니다.");
                    linuxFailureMessage?.Invoke("다른 런처 업데이트가 진행 중입니다. 끝난 뒤 같은 명령을 다시 실행하세요.");
                    return stage;
                }
                await Task.Delay(75, cancellationToken);
            }
            using (lease)
            {
                var state = update.ReadState();
                var active = state.Active;
                var noSlotHistory = OperatingSystem.IsWindows() && active is null && state.Pending is null &&
                    state.Trial is null && update.HasNoSlotHistory();
                var buildMatches = MatchesUpdateBuild(version, commit);
                if (!noSlotHistory && !buildMatches) return 2;
                if (state.Pending is not null || state.Trial is not null)
                {
                    diagnostics.WriteLine("대기 또는 시험 슬롯이 남아 있습니다. 기본 런처를 다시 시작해 확인하세요.");
                    return stage;
                }
                var freshBase = OperatingSystem.IsWindows() && noSlotHistory && !slotOnly && invokedExecutable is not null &&
                    SafePath.FileSystemComparer.Equals(invokedExecutable, bootstrap) && buildMatches &&
                    MatchesApprovedWindowsBase(bootstrap, configPath, version, commit);
                if (noSlotHistory && !freshBase)
                {
                    slotStatus?.Invoke("absent");
                    diagnostics.WriteLine("활성 슬롯이 없습니다. 승인 ZIP으로 배치한 기본 런처와 등록 바로가기를 확인하세요.");
                    return stage;
                }
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                deadline.CancelAfter(TimeSpan.FromMinutes(5));
                if (!freshBase)
                {
                    if (active is null || active.Version != version)
                    {
                        diagnostics.WriteLine($"활성 버전이 승인 버전 {version}과 다릅니다.");
                        return stage;
                    }
                    if (!update.IsCommitted(state.AcceptedAttempt ?? "", active) ||
                        invokedExecutable is not null && !SafePath.FileSystemComparer.Equals(invokedExecutable, update.Executable(active)))
                    {
                        diagnostics.WriteLine("활성 슬롯의 승인 기록 또는 실행 파일이 일치하지 않습니다.");
                        return stage;
                    }
                    var build = await update.VerifySlotAsync(config, active, deadline.Token);
                    if (build.Commit != commit)
                    {
                        diagnostics.WriteLine("활성 슬롯의 커밋이 승인 커밋과 다릅니다.");
                        return stage;
                    }
                }
                slotStatus?.Invoke(freshBase ? "base" : "verified");
                if (slotOnly) return 0;

                stage = 6;
                doctorStatus?.Invoke("failed", "서버 연결과 등록 설정을 확인한 뒤 다시 시도하세요.");
                var report = await LauncherDoctor.RunAsync(configPath, online: true, cancellationToken: deadline.Token);
                var connected = report.Checks.Any(check => check.Name == "catalog-online" && check.Success);
                var next = report.Checks.FirstOrDefault(check => !check.Success && check.NextAction is not null)?.NextAction;
                if (!report.Healthy || !connected)
                {
                    doctorStatus?.Invoke(connected ? "attention" : "failed", next is null
                        ? "서버 연결과 등록 설정을 확인한 뒤 다시 시도하세요." : DiagnosticRedactor.Redact(next));
                    diagnostics.WriteLine(DoctorPresentation.FormatText(report));
                    return stage;
                }
                doctorStatus?.Invoke("ok", null);
                var final = update.ReadState();
                if (final.Active != active ||
                    final.AcceptedAttempt != state.AcceptedAttempt || final.Pending is not null || final.Trial is not null ||
                    freshBase && !update.HasNoSlotHistory())
                {
                    slotStatus?.Invoke("unverified");
                    diagnostics.WriteLine("온라인 점검 중 활성 슬롯 또는 준비 상태가 바뀌었습니다.");
                    return 5;
                }
                return 0;
            }
        }
        catch (LauncherUpdateAncestorException error)
        {
            diagnostics.WriteLine(error.Message);
            return stage;
        }
        catch (WindowsFirstLaunchLocationException error)
        {
            slotStatus?.Invoke("absent");
            diagnostics.WriteLine(error.Message);
            return stage;
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error) || error is System.Security.SecurityException)
        {
            CliErrors.Write(diagnostics, error);
            return stage;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool MatchesApprovedWindowsBase(string bootstrap, string configPath, string version, string commit)
    {
        var root = Path.GetDirectoryName(bootstrap)!;
        if (!EnrollmentWizard.IsWindowsUserConfiguration(configPath, root)) return false;
        WindowsFirstLaunch.ValidateLocation(root, bootstrap);
        try
        {
            return WindowsFirstLaunch.MatchesApproval(bootstrap, configPath, version, commit);
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error) || error is System.Security.SecurityException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("linux")]
    private static void CheckLinuxUpdatePath(string bootstrap, string configPath, bool normalizeLegacyRegistration)
    {
        var owner = RuntimeIdentities.Current().Owner;
        var uid = uint.Parse(owner, CultureInfo.InvariantCulture);
        foreach (var (path, allowRoot) in new[] { (bootstrap, true), (configPath, false) })
        {
            var file = new FileInfo(path);
            var folder = file.Directory!;
            for (var entry = folder; entry is not null; entry = entry.Parent)
            {
                var actual = RuntimeIdentities.DirectoryOwner(entry.FullName);
                var mode = File.GetUnixFileMode(entry.FullName);
                var writes = mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite);
                if (writes != 0 && !(entry != folder && actual == "0" && (mode & UnixFileMode.StickyBit) != 0))
                {
                    var bits = writes == UnixFileMode.OtherWrite ? "o-w" : writes == UnixFileMode.GroupWrite ? "g-w" : "go-w";
                    var quoted = "'" + entry.FullName.Replace("'", "'\\''") + "'";
                    var command = $"chmod {bits} -- {quoted}";
                    throw new LauncherUpdateAncestorException($"공유 쓰기 폴더 {quoted} · {(actual == owner ? command : "관리자에게 요청: " + command)}");
                }
                if (actual != owner && actual != "0")
                    throw new UnauthorizedAccessException($"업데이트 폴더의 소유자를 확인하세요 · {entry.FullName}");
            }
            using var stream = LinuxFileAccess.OpenRegularRead(file.FullName);
            var snapshot = LinuxFileAccess.InspectSnapshot(stream.SafeFileHandle);
            var identity = snapshot.Identity;
            if (snapshot.Links != 1 || (identity.Uid != uid && !(allowRoot && identity.Uid == 0)))
                throw new UnauthorizedAccessException($"설정과 런처 파일의 소유권과 권한을 확인하세요 · {file.FullName}");
            const uint sharedWrite = (uint)(UnixFileMode.GroupWrite | UnixFileMode.OtherWrite);
            if ((identity.Mode & sharedWrite) == 0) continue;
            if (allowRoot || !normalizeLegacyRegistration || snapshot.Size > 1024 * 1024)
                throw new UnauthorizedAccessException($"설정과 런처 파일의 소유권과 권한을 확인하세요 · {file.FullName}");

            // v1.2.0 enroll finish could leave this registration group-writable under umask 0002.
            var registration = JsonSerializer.Deserialize<LauncherConfig>(stream, JsonFiles.Options);
            if (registration is null || !PortableLauncherUpdate.Eligible(registration) ||
                snapshot != LinuxFileAccess.InspectSnapshot(stream.SafeFileHandle))
                throw new UnauthorizedAccessException($"기존 portable 등록 설정을 확인하세요 · {file.FullName}");
            LauncherBuildInfo.RequireClientRegistration(registration);
            LinuxFileAccess.SetMode(stream.SafeFileHandle, identity.Mode & ~sharedWrite);
            Console.Out.WriteLine($"등록 설정 쓰기 권한 정리 · {file.FullName}");
        }
    }

    private sealed class LauncherUpdateAncestorException(string message) : IOException(message);
}
