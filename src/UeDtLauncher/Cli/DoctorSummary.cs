using UeDtLauncher.Gui;

namespace UeDtLauncher;

public static partial class Program
{
    private sealed record UpdateSummary(string Status, string? ActiveVersion = null, string? PendingVersion = null,
        string? FailedVersion = null);
    private sealed record OperationSummary(string Id, string Phase);

    private static async Task<int> RunDoctorSummaryAsync(string configPath, string format, string? outputPath,
        bool missingConfig, bool useEnrollmentLocation)
    {
        configPath = Path.GetFullPath(configPath);
        var version = LauncherBuildInfo.Version;
        LauncherConfig? display = null;
        string[]? installLocation = null;
        OperationSummary[]? operations = null;
        var operationListIncomplete = false;
        try
        {
            display = await ReadClientDisplayAsync(configPath);
            if (display.TargetPlatform != LauncherBuildInfo.Platform) display = null;
        }
        catch (Exception error) when (error is not PortableConfigurationReadTimeoutException &&
            LauncherUpdateStartup.Expected(error)) { }
        bool? managed = display?.IsManagedDeployment == true ? true : null;
        if (managed is null)
        {
            try { managed = LauncherUpdateStartup.IsManagedRoot(LauncherUpdateStartup.BaseDirectory); }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error)) { }
        }

        var outputUnavailable = false;
        if (managed is null && outputPath is not null)
            Console.Error.WriteLine("관리형 여부를 확인할 수 없어 진단을 파일에 저장하지 못했습니다.");
        var update = ReadUpdateSummary(managed);
        var logDirectory = DiagnosisLogDirectory(configPath, display, useEnrollmentLocation);
        var registration = display is null && missingConfig &&
            EnrollmentWizard.IsRegistrationProfileMissing(LauncherUpdateStartup.BaseDirectory, configPath)
            ? LauncherGuidance.For("enrollment-profile-missing") : null;
        var launcherUpdate = managed == true ? null : await LauncherUpdateDiagnostics.ReadForDoctorAsync(LauncherUpdateStartup.BaseDirectory, configPath);
        if (display is not null && managed == false)
        {
            try
            {
                var project = display.ProjectId ?? "default";
                ReleaseSidecar.Segment(project);
                KnownValues.ValidateReleaseTuple(display.TargetPlatform, display.Environment, display.Channel);
                var root = PortableInstallLocation.ConfiguredRoot(display, configPath, project);
                using var location = new StringWriter();
                ShowInstallLocation(location, display, project, root, !string.IsNullOrWhiteSpace(display.DistributionServerUrl),
                    SimpleInstallLayout.Find(display, project, display.TargetPlatform, configPath: configPath));
                installLocation = location.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error)) { }

            try
            {
                var state = LauncherPaths.ResolveConfigRelative(configPath, display.StateRootDir);
                var registry = new OperationRegistry(Path.Combine(state, "operations"));
                var (visible, incomplete) = registry.InspectUnfinished(RuntimeIdentities.Current());
                operations = visible.Select(status => new OperationSummary(status.Id, status.Phase)).ToArray();
                operationListIncomplete = incomplete;
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error)) { }
        }

        void Render(TextWriter writer, string? savedReportPath)
        {
            if (format == "json")
            {
                writer.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                {
                    SchemaVersion = 1, Version = version, ConfigPath = configPath, ConfigReadable = display is not null,
                    LogDirectory = logDirectory, SavedReportPath = savedReportPath,
                    RegistrationMessage = registration?.Message, RegistrationNextAction = registration?.NextAction,
                    Managed = managed, Update = update, LauncherUpdate = launcherUpdate, InstallLocation = installLocation,
                    UnfinishedOperations = operations, OperationListIncomplete = operationListIncomplete
                }, JsonFiles.Options));
            }
            else
            {
                writer.WriteLine("런처 버전 " + version);
                writer.WriteLine("설정 경로 " + configPath);
                if (display is null) writer.WriteLine(registration?.Message ?? "이 PC의 런처 설정을 확인해 주세요.");
                if (registration is not null) writer.WriteLine(registration.NextAction);
                if (logDirectory is not null) writer.WriteLine("로그 폴더 " + logDirectory);
                if (savedReportPath is not null) writer.WriteLine("저장한 파일 " + savedReportPath);
                writer.WriteLine("런처 자동 업데이트 " + (update.Status switch
                {
                    "managed" => "관리자가 진행합니다.",
                    "management-unverified" => "관리형 여부를 확인할 수 없습니다.",
                    "storage-limited" => "저장 공간 한도에 도달했습니다.",
                    "trial" => "새 버전 시작을 확인 중입니다.",
                    "pending" => "다음 시작 때 적용합니다.",
                    "failed" => "새 버전 적용에 실패했습니다.",
                    "active" => "새 버전을 적용했습니다.",
                    "no-record" => "저장된 결과가 없습니다.",
                    _ => "결과를 읽을 수 없습니다."
                }));
                if (update.ActiveVersion is not null) writer.WriteLine("적용된 버전 " + update.ActiveVersion);
                if (update.PendingVersion is not null) writer.WriteLine("대기 중인 버전 " + update.PendingVersion);
                if (update.FailedVersion is not null) writer.WriteLine("최근 실패 버전 " + update.FailedVersion);
                if (launcherUpdate?.FormatPathFailure() is { } failure) writer.WriteLine(failure);
                if (installLocation is not null)
                    foreach (var line in installLocation) writer.WriteLine(line);
                else writer.WriteLine(managed == true ? "설치 위치는 업데이트 서비스에서 관리합니다." : "설치 위치를 확인할 수 없습니다.");

                if (operations is null) writer.WriteLine("미완료 작업을 확인할 수 없습니다.");
                else
                {
                    writer.WriteLine("미완료 작업 " + operations.Length + "건");
                    foreach (var operation in operations)
                        writer.WriteLine($"  {operation.Id} · {OperationPhaseLabel(operation.Phase)}");
                    if (operationListIncomplete) writer.WriteLine("일부 작업 기록을 읽을 수 없습니다.");
                }
            }
        }

        try
        {
            await WriteDoctorReportAsync(managed is null ? null : outputPath, configPath, display, format, missingConfig,
                Render, allowDefault: managed is not null);
        }
        catch (Exception error) when (outputPath is not null && error is not CliArgumentException &&
            LauncherUpdateStartup.Expected(error))
        {
            Console.Error.WriteLine("보호 경로를 확인하거나 파일에 저장하지 못했습니다. 쓰기 가능한 기존 폴더를 지정하세요.");
            Render(format == "json" ? MachineStdout() : Console.Out, null);
            outputUnavailable = true;
        }

        var failure = outputUnavailable ? "diagnostics-output-unavailable: 진단을 파일에 저장하지 못했습니다." :
            display is null ? "configuration-invalid: 런처 설정을 읽거나 검증할 수 없습니다." :
            managed is null ? "management-unverified: 관리형 여부를 확인할 수 없습니다." :
            update.Status == "unavailable" ? "update-state-unavailable: 업데이트 상태를 읽을 수 없습니다." :
            managed == false && installLocation is null ? "install-location-unavailable: 설치 위치를 확인할 수 없습니다." :
            managed == false && (operations is null || operationListIncomplete)
                ? "operation-state-unavailable: 미완료 작업 기록을 모두 읽을 수 없습니다." : null;
        if (failure is null) return 0;
        OperatorTerminalLog.WriteFailure(failure);
        return 1;
    }

    private static UpdateSummary ReadUpdateSummary(bool? managed)
    {
        if (managed is null) return new("management-unverified");
        if (managed == true) return new("managed");
        try
        {
            var update = new PortableLauncherUpdate(LauncherUpdateStartup.BaseDirectory, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
            var state = update.ReadState();
            var failed = state.Failures?.LastOrDefault()?.Slot.Version;
            var status = state.StorageLimited ? "storage-limited" : state.Trial is not null ? "trial" :
                state.Pending is not null ? "pending" : state.Active is null && failed is null ? "no-record" :
                failed is not null && (state.Active is null || Version.Parse(failed) > Version.Parse(state.Active.Version)) ? "failed" : "active";
            return new(status, state.Active?.Version, state.Pending?.Version, failed);
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error)) { return new("unavailable"); }
    }

    private static string OperationPhaseLabel(string phase) => phase switch
    {
        "Pending" => "대기",
        "Downloading" => "다운로드 중",
        "Applying" => "적용 중",
        "Cancelling" => "취소 중",
        "Cancelled" => "취소됨",
        "Failed" => "실패",
        "Interrupted" => "중단됨",
        _ => "확인 필요"
    };
}
