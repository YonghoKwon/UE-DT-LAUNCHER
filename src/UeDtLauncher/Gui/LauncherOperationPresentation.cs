using System.Collections.ObjectModel;
namespace UeDtLauncher.Gui;

public enum LauncherUiOperation { None, Check, Catalog, Update, Repair, Launch, Troubleshoot, Rollback, ClearStaging, PruneBackups }
public sealed record LauncherRetryContext(LauncherUiOperation Operation, string ProjectId, string Environment, string Channel, string? Version, ReleaseSelection? Selection = null);
internal sealed record LauncherPresentationSnapshot(string Title,double? Percent,LauncherUiOperation Kind,string? ErrorCode,string? SupportId,string Stage,LauncherRetryContext? Retry);

public sealed class LauncherOperationPresentation
{
    public string Title { get; set; } = "상태를 확인하고 있습니다";
    public double? Percent { get; set; }
    public LauncherUiOperation Kind { get; private set; }
    public string? ErrorCode { get; set; }
    public string? SupportId { get; set; }
    public string CurrentStage { get; private set; } = "확인";
    internal bool Committing { get; private set; }
    internal bool ShowCompletion { get; private set; }
    internal string? InstallationNotice { get; set; }
    internal string? DownloadDetails { get; set; }
    internal bool WaitingForServer { get; set; }
    public string Announcement => WaitingForServer || ErrorCode is not null || Percent == 100 || Kind == LauncherUiOperation.None
        ? Title : CurrentStage switch
        {
            "재확인" => Title,
            "파일 준비" => "다운로드 중",
            "검증" => "다운로드한 파일 검증 중",
            "적용" => "설치 마무리 중",
            "복구" => "파일을 복구하고 있습니다.",
            "실행" => "프로그램을 실행하고 있습니다.",
            _ => "배포와 설치 상태를 확인하고 있습니다."
        };
    public ObservableCollection<string> Logs { get; } = [];
    public LauncherRetryContext? Retry { get; set; }
    public static LauncherUiOperation RetryOperation(LauncherRetryContext? failed, LauncherRetryContext current, bool runtimeBlocked = false) =>
        runtimeBlocked ? LauncherUiOperation.Check : failed is null ? LauncherUiOperation.None : failed == current ? failed.Operation : LauncherUiOperation.Check;
    public void Begin(LauncherUiOperation operation)
    {
        Kind = operation; Percent = null; CurrentStage = "확인"; ErrorCode = SupportId = null;
        ShowCompletion = Committing = false;
        InstallationNotice = DownloadDetails = null;
        WaitingForServer = false;
        Title = operation == LauncherUiOperation.Rollback ? "백업 복원 중" : "작업을 확인하고 있습니다";
    }
    internal LauncherPresentationSnapshot Capture() => new(Title,Percent,Kind,ErrorCode,SupportId,CurrentStage,Retry);
    internal void Restore(LauncherPresentationSnapshot value)
    {
        Title=value.Title;Percent=value.Percent;Kind=value.Kind;ErrorCode=value.ErrorCode;
        SupportId=value.SupportId;CurrentStage=value.Stage;Retry=value.Retry;
    }
    internal void BeginFollowUp(string title)
    {
        DownloadDetails=null;WaitingForServer=false;
        Kind=LauncherUiOperation.Check;Percent=null;CurrentStage="재확인";ShowCompletion=Committing=false;
        ErrorCode=SupportId=null;Title=title;
    }
    public void Stage(string stage)
    {
        DownloadDetails = null;
        WaitingForServer = false;
        // Metadata is read before download AND written after apply. Never infer completion by enum order.
        if (stage is "Apply" or "Backup" or "Rollback") CurrentStage = "적용";
        else if (stage == "Launch") CurrentStage = "실행";
        else if (stage is "Download" or "DownloadProgress" or "Retry" && !Committing) CurrentStage = "파일 준비";
        else if (stage is "Verify" or "Package" && !Committing) CurrentStage = "검증";
        else if (stage is "Recovery" or "Repair") CurrentStage = "복구";
        if (stage is "Apply" or "Backup") Committing = true;
    }
    public void Complete(string title, bool showCompletion = true)
    {
        DownloadDetails = null;
        WaitingForServer = false;
        Title = title; Percent = 100; CurrentStage = "완료"; ErrorCode = SupportId = null;
        Committing = false;
        ShowCompletion = showCompletion && Kind is not (LauncherUiOperation.None or LauncherUiOperation.Check or LauncherUiOperation.Catalog);
    }

    internal string DownloadSteps => CurrentStage switch
    {
        "파일 준비" => "● 다운로드  ○ 검증  ○ 설치  ○ 완료",
        "검증" => "✓ 다운로드  ● 검증  ○ 설치  ○ 완료",
        "적용" or "실행" => "✓ 다운로드  ✓ 검증  ● 설치  ○ 완료",
        "완료" => "✓ 다운로드  ✓ 검증  ✓ 설치  ● 완료",
        _ => "○ 다운로드  ○ 검증  ○ 설치  ○ 완료"
    };

    internal void VerifyingDownloads() => CurrentStage = "검증";
    public void Append(string text)
    {
        Logs.Add(DiagnosticRedactor.Redact(text));
        while (Logs.Count > 500) Logs.RemoveAt(0);
    }
    public string LogText => string.Join(Environment.NewLine, Logs);
    public static string GeneralProgress(string stage) => stage switch
    {
        "Catalog" => "허용된 배포를 확인하고 있습니다.",
        "Manifest" or "Plan" => "파일 정보를 확인하고 있습니다.",
        "Download" or "DownloadProgress" => "다운로드 중",
        "Verify" => "파일 검증 및 설치 준비 중",
        "Package" => "추가 패키지 준비 및 검증 중",
        "Apply" or "Backup" => "설치 마무리 중",
        "Recovery" or "Repair" => "파일을 복구하고 있습니다.",
        "Rollback" => "선택한 설치의 백업을 복원하고 있습니다.",
        "Retry" => "같은 작업을 다시 시도하고 있습니다.",
        "Launch" => "프로그램을 실행하고 있습니다.",
        "Complete" => "작업이 완료되었습니다.",
        _ => "작업을 진행하고 있습니다."
    };
}
