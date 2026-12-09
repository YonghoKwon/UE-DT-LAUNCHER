namespace UeDtLauncher.Gui;
public sealed record LauncherUiError(string Code,string Message,string SupportId,string Detail)
{
    public static LauncherUiError From(Exception error)
    {
        var code=error is LauncherConfigActivationException ? "configuration-activation-failed" : LauncherFailure.Code(error);
        string? id=null;
        for(Exception? e=error;e is not null;e=e.InnerException)
        {
            if(e is AgentOperationException a)id=a.CorrelationId;
            if(e is RuntimeLaunchFailedException launch)id=launch.AttemptId;
            id ??= e.Data["CorrelationId"] as string;
            if (code == "storage-failed" && (e is IOException or AgentOperationException) &&
                (e.HResult == unchecked((int)0x80070070) || e.HResult == unchecked((int)0x80070027) ||
                 e.Message.StartsWith("Not enough free disk space on ", StringComparison.Ordinal))) code = "disk-full";
        }
        var message=code switch
        {
            "rate-limited" or "stale-challenge" or "authentication-failed" or "credential" or
                "credential-name-mismatch" or "credential-missing" or "credential-access-denied" or
                "configuration-access-denied" or "configuration-lock-timeout" or "adoption-journal-access-denied" or
                "signing-key-mismatch" or "install-path-too-long" or "install-path-conflict" or "launcher-slot-write" => GuidedMessage(error),
            "no-authorized-release" => "아직 공개된 버전이 없습니다. 담당자가 공개하면 표시됩니다.",
            "server-unavailable" => "서버에 연결할 수 없습니다. 사내망 연결을 확인한 뒤 다시 확인을 누르세요.",
            "disk-full" => "설치할 공간이 부족합니다. 드라이브를 정리한 뒤 다시 시도하세요.",
            "no-promoted-release" or "service-unavailable" or "access-denied" or "integrity-failed" or "runtime-data-unavailable" or "client-upgrade-required" or "diagnostic-response-invalid"=>LauncherGuidance.For(code).Message + " " + LauncherGuidance.For(code).NextAction,
            "file-access-denied"=>"파일 접근 권한을 확인해 주세요. 실행 중인 프로그램은 먼저 종료해 주세요.",
            "storage-failed"=>"파일을 처리할 수 없습니다. 저장 공간과 파일 사용 여부를 확인해 주세요.",
            "timeout"=>"연결 또는 작업 대기 시간이 초과됐습니다. 연결 상태를 확인한 뒤 같은 작업을 다시 시도해 주세요.",
            "enrollment-profile-missing" => LauncherGuidance.For("enrollment-profile-missing").Message,
            "not-configured" or "configuration-invalid"=>"런처 설정이 필요합니다. 관리자에게 문의해 주세요.",
            "configuration-activation-failed"=>"지정한 설정으로 창을 열지 못했습니다. 알림 영역에서 완전 종료한 뒤 원하는 바로가기를 다시 열어 주세요.",
            "runtime-blocked"=>(error.GetBaseException() as RuntimeBlockedException)?.Observation.State == RuntimeState.Running
                ? "실행 중—프로그램을 종료한 뒤 다시 시도해 주세요."
                : "실행 상태 확인이 필요합니다. 관리자 점검 후 다시 시도해 주세요.",
            "runtime-launch-failed" => error.GetBaseException().Message,
            "no-backup"=>"복원할 수 있는 백업이 없습니다.",
            "backup-preview-changed"=>"백업 정보가 변경됐습니다. 복원할 백업을 다시 확인해 주세요.",
            "status-refresh-required"=>"파일 작업은 완료됐습니다. 현재 설치 상태를 다시 확인해 주세요.",
            "recovery-outcome-unknown"=>"백업 복원 결과를 확인하지 못했습니다. 설치 상태를 먼저 확인해 주세요.",
            "operation-outcome-unknown"=>"업데이트 서비스에서 작업이 계속될 수 있습니다. 설치 상태를 먼저 확인해 주세요.",
            "maintenance-partial"=>"일부 파일을 정리하지 못했습니다. 사용 중인 파일과 접근 권한을 확인한 뒤 정리를 다시 시도해 주세요.",
            _=>"작업을 완료하지 못했습니다. 다시 확인하거나 지원 ID와 함께 관리자에게 문의해 주세요."
        };
        var detail = code is "file-access-denied" or "configuration-access-denied" or "credential-access-denied"
            ? message : DiagnosticRedactor.Redact(error.ToString());
        return new(IsSupportTag(code) ? code : "unknown",message,IsSupportTag(id) ? id! : Guid.NewGuid().ToString("N"),detail);
    }

    private static string GuidedMessage(Exception error)
    {
        var guidance = LauncherGuidance.For(error, includeLocalPath: true);
        return guidance.Message + " " + guidance.NextAction;
    }

    internal static bool IsSupportTag(string? value) => value is { Length: > 0 and <= 64 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
