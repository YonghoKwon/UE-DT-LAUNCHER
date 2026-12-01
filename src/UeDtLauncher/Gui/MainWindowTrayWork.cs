namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private enum TrayWorkResult { None, Completed, Cancelled, Failed, Unknown }

    private sealed class TrayWork(string projectName, bool showInstall)
    {
        private int _applying;
        internal string ProjectName { get; } = projectName;
        internal bool ShowInstall { get; set; } = showInstall;
        internal bool Restoring { get; set; }
        internal bool Applying => Volatile.Read(ref _applying) != 0;
        internal void BeginApply() => Volatile.Write(ref _applying, 1);
        internal TrayWorkResult Result { get; set; }
        internal TaskCompletionSource<TrayWorkResult> Finished { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private TrayWork? _trayWork;
    private bool _trayExitPending;
    internal string? TrayWorkLabel { get; private set; }
    internal event Action? TrayWorkChanged;
    internal event Action<string, bool, bool>? TrayWorkEnded;

    internal Action<string> TrayNotificationFailureLogger()
    {
        var logger = _fileLogger;
        return message =>
        {
            System.Diagnostics.Trace.TraceWarning(message);
            logger?.Log(LauncherLogLevel.Warning, "UI", message);
        };
    }

    private void SetTrayWorkLabel(string? label)
    {
        if (TrayWorkLabel == label) return;
        TrayWorkLabel = label;
        TrayWorkChanged?.Invoke();
    }

    private void BeginTrayWork(bool showInstall)
    {
        _trayWork = new(_selectedProject.DisplayName, showInstall);
        SetTrayWorkLabel(showInstall ? $"{_trayWork.ProjectName} · 설치 중" : null);
    }

    private void ShowTrayInstallWork()
    {
        if (_trayWork is not { ShowInstall: false } work) return;
        work.ShowInstall = true;
        SetTrayWorkLabel($"{work.ProjectName} · 설치 중");
    }

    private void ReportTrayWork(TrayWork? work, LauncherProgress progress)
    {
        if (work is null || work.Restoring || work.Result != TrayWorkResult.None) return;
        work.ShowInstall |= progress.Stage is "Download" or "DownloadProgress" or "Apply" or "Backup" or "Package";
        if (!work.ShowInstall) return;
        var status = work.Applying ? "설치 마무리 중" : progress.Stage switch
        {
            "RateLimitWait" => "서버 요청 한도 대기 중",
            "Download" => "다운로드 중",
            "DownloadProgress" when progress is { TotalBytes: > 0, BytesDownloaded: >= 0 } =>
                progress.BytesDownloaded >= progress.TotalBytes ? "파일 검증 중" :
                    $"다운로드 {DownloadDisplay.Percent(progress.BytesDownloaded.Value, progress.TotalBytes.Value)}%",
            "DownloadProgress" => "다운로드 중",
            "Package" => "추가 패키지 준비 및 검증 중",
            _ => null
        };
        if (status is null) return;
        SetTrayWorkLabel($"{work.ProjectName} · {status}");
    }

    private void RecordTrayWorkResult(TrayWorkResult result)
    {
        if (_trayWork is { Result: TrayWorkResult.None } work) work.Result = result;
    }

    private bool ReportUnconfirmedTrayWork(Exception error)
    {
        if (error is not LauncherUiManagedResultUnknownException unknown)
            return false;
        RecordTrayWorkResult(TrayWorkResult.Unknown);
        _readOnlyRecoveryFollowUp = true;
        _presentation.Retry = CurrentContext(LauncherUiOperation.Check);
        var supportId = (unknown.InnerException as AgentOperationException)?.CorrelationId ?? Guid.NewGuid().ToString("N");
        MarkError(new AgentOperationException("operation-outcome-unknown", supportId,
            "설치 작업 결과를 확인하지 못했습니다."), "설치 결과 확인 필요", showDialog: false);
        return true;
    }

    private void FinishTrayWork()
    {
        if (_trayWork is not { } work) return;
        _trayWork = null;
        var result = work.Result;
        var status = result switch
        {
            TrayWorkResult.Completed => "설치 완료",
            TrayWorkResult.Cancelled => "설치 중단",
            TrayWorkResult.Failed => "설치 실패",
            TrayWorkResult.Unknown => "설치 결과 확인 필요",
            _ => null
        };
        var isBackgroundInstall = !IsPresentationVisible && work.ShowInstall && !work.Restoring;
        SetTrayWorkLabel(isBackgroundInstall && status is not null
            ? $"{work.ProjectName} · {status}" : null);
        work.Finished.TrySetResult(result);
        if (isBackgroundInstall && result is TrayWorkResult.Completed or TrayWorkResult.Failed)
            TrayWorkEnded?.Invoke(work.ProjectName, result == TrayWorkResult.Completed,
                result == TrayWorkResult.Completed && !_readOnlyRecoveryFollowUp && _viewModel.PrimaryAction == PrimaryActionKind.Launch);
    }

    private bool CanCancelTrayWork(TrayWork work) =>
        ReferenceEquals(_trayWork, work) && !work.Applying && !work.Restoring && !_presentation.Committing &&
        work.Result == TrayWorkResult.None && _operationCancellation is { IsCancellationRequested: false };

    private async Task<bool> ConfirmExitDuringTrayWorkAsync(TrayWork work)
    {
        _trayNotice?.Close();
        var canCancel = CanCancelTrayWork(work);
        var keepLabel = work.Restoring ? "계속 복원" : work.ShowInstall ? "계속 설치" : "계속 작업";
        var action = canCancel ? work.ShowInstall ? "설치 중단 후 종료" : "작업 중단 후 종료" : "작업이 끝나면 종료";
        var message = canCancel
            ? "작업을 안전하게 중단한 뒤 런처를 종료합니다. 적용이 시작되면 작업이 끝날 때까지 기다립니다."
            : "파일 작업이 안전하게 끝난 뒤 런처를 종료합니다.";
        if (!await ShowConfirmationAsync("완전 종료 확인", Txt(message, 14, false), action, keepLabel, allowHidden: true)) return false;

        foreach (var dialog in _openDialogs.ToArray().Reverse())
            if (dialog.IsVisible) dialog.Close();
        if (canCancel && CanCancelTrayWork(work)) RequestOperationCancellation();
        if (await work.Finished.Task != TrayWorkResult.Unknown) return true;
        return await ShowConfirmationAsync(work.Restoring ? "복원 결과 확인 필요" : "설치 결과 확인 필요",
            Txt("업데이트 서비스의 작업 결과를 확인하지 못했습니다. 서비스에서 작업이 계속될 수 있습니다. 상태를 다시 확인해 주세요.", 14, false),
            "완전 종료", "런처 유지", allowHidden: true);
    }
}
