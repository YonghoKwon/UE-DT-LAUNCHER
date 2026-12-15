namespace UeDtLauncher;

public sealed record LauncherGuidance(string Message, string NextAction, string Owner)
{
    public static LauncherGuidance For(Exception error) => For(error, includeLocalPath: false);

    internal static LauncherGuidance For(Exception error, bool includeLocalPath)
    {
        var code = LauncherFailure.Code(error);
        if (includeLocalPath)
            for (Exception? current = error; current is not null; current = current.InnerException)
                if (current is CredentialPathAdvice advice)
                    return new(LocalCredentialText(advice.Message), LocalCredentialText(advice.NextAction), "user");
        if (code is "install-path-too-long" or "install-path-conflict")
        {
            for (Exception? current = error; current is not null; current = current.InnerException)
            {
                if (current is InstallPathLengthException length)
                    return new(includeLocalPath ? DiagnosticRedactor.RedactLocalPath(length.Cause) : DiagnosticRedactor.Redact(length.Cause),
                        length.NextAction, "user");
                if (current is InstallPathConflictException conflict)
                    return new(includeLocalPath ? DiagnosticRedactor.RedactLocalPath(conflict.Cause) : DiagnosticRedactor.Redact(conflict.Cause),
                        conflict.NextAction, "user");
            }
        }
        var guidance = For(code);
        if (error is PackageInputException package)
            return guidance with
            {
                Message = includeLocalPath
                    ? $"{HumanText.Safe(package.Path)} · {HumanText.Safe(package.OperatorCause)}"
                    : guidance.Message
            };
        if (error is CatalogTimeoutException catalog)
            return guidance with { Message = catalog.Message, NextAction = "연결 상태를 확인하고 잠시 뒤 다시 시도해 주세요.", Owner = "user" };
        if (DeviceAuthenticationDiagnostics.IdentityFrom(error) is { } identity)
        {
            if (code == "authentication-failed")
                guidance = guidance with { NextAction = $"서버에 이 PC(이름 {identity.CredentialName}, 키 ID {identity.KeyId})가 등록됐는지 관리자에게 확인해 주세요." };
            else if (code == "credential-name-mismatch" && identity.StoredName is not null)
                guidance = guidance with { NextAction = $"이 PC의 저장된 이름({identity.StoredName})과 설정 이름({identity.CredentialName})을 관리자에게 알려 주세요. 관리자가 등록 정보를 대조한 뒤 설정을 수정합니다." };
        }
        return HttpFailures.RetryAfter(error) is { } seconds
            ? guidance with { NextAction = $"{seconds}초 이후 다시 시도해 주세요. " + guidance.NextAction }
            : guidance;
    }

    // These strings contain verified local paths. Preserve the shell quoting of the chmod command.
    private static string LocalCredentialText(string value) =>
        string.Concat(value.Select(character => char.IsControl(character) ? ' ' : character));

    public static LauncherGuidance For(string code) => code switch
    {
        PackageInputException.Code => new("패키지 파일을 처리하지 못했습니다.",
            "표시된 경로와 원인을 확인한 뒤 원본 ZIP 또는 UE 패키징 폴더로 다시 시도하세요.", "user"),
        "no-promoted-release" => new("관리자가 실행 버전을 지정하지 않았습니다.", "관리자에게 해당 프로젝트의 추천 버전 승격을 요청해 주세요.", "admin"),
        "no-authorized-release" => new("현재 PC와 선택 조건에서 받을 수 있는 배포가 없습니다.", "관리자에게 배포 승인 여부와 PC별 허용 목록을 확인해 달라고 요청해 주세요.", "admin"),
        "service-unavailable" => new("업데이트 서비스에 연결할 수 없습니다.", "관리자에게 업데이트 서비스 실행 상태를 확인해 달라고 요청한 뒤 다시 확인해 주세요.", "admin"),
        "server-unavailable" => new("배포 서버에 연결할 수 없습니다.", "네트워크를 확인하고 다시 시도해 주세요. 계속되면 관리자에게 문의해 주세요.", "user"),
        "rate-limited" => new("배포 서버의 요청 한도에 도달했습니다.", "잠시 후 다시 시도하고, 반복되면 관리자에게 요청 한도 확인을 요청해 주세요.", "user"),
        "stale-challenge" => new("PC 인증 요청을 갱신한 뒤에도 확인하지 못했습니다.", "관리자에게 PC 시계·서버 재시작·프록시 상태 확인을 요청해 주세요.", "admin"),
        "storage-failed" => new("필요한 파일을 읽거나 저장할 수 없습니다.", "설정 파일의 존재 여부와 저장 공간을 확인하고, 반복되면 관리자에게 문의해 주세요.", "user"),
        "install-path-conflict" => new("다른 설치와 폴더가 겹칩니다.", "한쪽 설치 위치를 바꾸세요.", "user"),
        "launcher-slot-write" => new("런처 자체 업데이트 슬롯 안에는 저장할 수 없습니다.", "기본 런처 폴더나 다른 위치를 지정하세요.", "user"),
        "file-access-denied" => new("필요한 파일에 접근할 권한이 없습니다.", "관리자에게 파일 소유자와 접근 권한을 확인해 달라고 요청해 주세요.", "admin"),
        "authentication-failed" or "credential" => new("PC 인증을 확인할 수 없습니다.", "관리자에게 인증키 등록·폐기·접근 권한을 확인해 달라고 요청해 주세요.", "admin"),
        "credential-name-mismatch" => new("이 PC의 저장된 등록 이름과 설정 이름이 다릅니다.", "관리자에게 등록 이름과 런처 설정을 대조해 달라고 요청해 주세요.", "admin"),
        "credential-missing" => new("현재 실행 계정에서 설정된 이름의 인증키를 찾을 수 없습니다.", "이 계정에서 등록을 시작하고 관리자에게 승인을 요청해 주세요.", "user"),
        "credential-access-denied" => new("현재 계정이 PC 인증키를 읽을 수 없습니다.", "이 계정에서 등록했는지 확인하고, 같은 계정의 키라면 관리자에게 자격 저장소 소유자와 읽기 권한 확인을 요청해 주세요.", "admin"),
        "configuration-access-denied" => new("현재 계정이 런처 설정 파일을 읽을 수 없습니다.", "바로가기가 이 계정의 설정을 가리키는지 확인하고 관리자에게 설정 파일과 상위 폴더의 읽기 권한 확인을 요청해 주세요.", "admin"),
        "configuration-lock-timeout" => new("런처 설정 잠금 대기 시간(10초)을 초과했습니다.",
            "설정을 사용 중인 작업이 끝난 뒤 다시 조회해 주세요.", "user"),
        "adoption-journal-access-denied" => new("현재 계정에서 설치 전환 기록을 읽을 수 없습니다.",
            "설정을 전환한 계정으로 다시 확인하세요. 계속 안 되면 " + PortableAdoptionJournalAccessException.ReinstallAdvice, "user"),
        "signing-key-mismatch" => new("배포 서명 키 ID에 맞는 공개키를 확인할 수 없습니다.", "관리자에게 배포 서명 키 ID와 함께 받은 공개키를 확인해 달라고 요청해 주세요.", "admin"),
        "access-denied" => new("이 PC에 허용되지 않은 배포입니다.", "관리자에게 PC 주소와 선택 배포의 접근 권한을 확인해 달라고 요청해 주세요.", "admin"),
        "integrity-failed" or "signing-keys" => new("업데이트 보안 검증에 실패했습니다.", "검증을 끄지 말고 관리자에게 공개키와 배포 파일 확인을 요청해 주세요.", "admin"),
        "enrollment-profile-missing" => new("등록 프로필(company-enrollment.json)이 없습니다 — 관리자에게 받아 런처 EXE와 같은 폴더에 두고 다시 실행하세요.",
            "관리자는 배포 서버의 enrollment-profile 명령으로 등록 프로필을 다시 만들 수 있습니다.", "admin"),
        "configuration-invalid" or "not-configured" => new("런처 설정이 필요합니다. 관리자에게 문의해 주세요.", "관리자가 설정을 확인한 뒤 다시 확인을 눌러 주세요.", "admin"),
        "client-upgrade-required" => new("업데이트 서비스의 상세 진단을 지원하지 않습니다.", "관리자에게 런처와 업데이트 서비스를 함께 갱신해 달라고 요청해 주세요.", "admin"),
        "diagnostic-response-invalid" => new("업데이트 서비스의 진단 응답을 확인할 수 없습니다.", "관리자에게 서비스 점검을 요청한 뒤 진단을 다시 실행해 주세요.", "admin"),
        "runtime-data-unavailable" => new("프로그램 저장 경로를 준비할 수 없습니다.", "관리자에게 저장 경로 설정과 폴더 권한 확인을 요청해 주세요.", "admin"),
        _ => new("검사를 완료하지 못했습니다.", "지원 ID와 검사 코드를 관리자에게 전달해 주세요.", "admin")
    };
}
