namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private enum TrayWorkResult { None, Completed, Cancelled, Failed, Unknown, ExitTimedOut }

    private sealed class TrayWork(string projectName, bool showInstall)
    {
        private int _applying;
        internal string ProjectName { get; } = projectName;
        internal bool ShowInstall { get; set; } = showInstall;
        internal bool OfferLaunch { get; init; } = true;
        internal bool Restoring { get; set; }
        internal bool WaitingForExit { get; set; }
        internal bool Applying => Volatile.Read(ref _applying) != 0;
        internal void BeginApply() => Volatile.Write(ref _applying, 1);
        internal TrayWorkResult Result { get; set; }
        internal TaskCompletionSource<TrayWorkResult>? ExitWait { get; set; }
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

    private void BeginTrayWork(bool showInstall, string? automaticProject = null)
    {
        _trayWork = new(automaticProject ?? _selectedProject.DisplayName, showInstall) { OfferLaunch = automaticProject is null };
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
        if (work is null || work.Restoring || work.WaitingForExit || work.Result != TrayWorkResult.None) return;
        work.ShowInstall |= progress.Stage is "Download" or "DownloadProgress" or "Apply" or "Backup" or "Package";
        if (!work.ShowInstall) return;
        var status = work.Applying ? "설치 마무리 중" : progress.Stage switch
        {
            "RateLimitWait" => progress.RetryAfterSeconds is { } seconds
                ? $"서버 대기 (429) · 약 {seconds}초"
                : "서버 요청 한도 대기 중",
            "Verify" => "파일 검증 및 설치 준비 중",
            "Download" => "다운로드 중",
            "Retry" => "다운로드 재시도 중",
            "DownloadProgress" when DownloadDisplay.TryGetCounts(progress, out var received, out var total) =>
                received == total ? "파일 검증 중" : $"다운로드 {DownloadDisplay.Percent(received, total)}%",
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
        work.ExitWait?.TrySetResult(result);
        if (isBackgroundInstall && result is TrayWorkResult.Completed or TrayWorkResult.Failed)
            TrayWorkEnded?.Invoke(work.ProjectName, result == TrayWorkResult.Completed,
                result == TrayWorkResult.Completed && work.OfferLaunch && !_readOnlyRecoveryFollowUp &&
                _viewModel.PrimaryAction == PrimaryActionKind.Launch);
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
        var result = work.Result;
        if (ReferenceEquals(_trayWork, work))
        {
            var cancelling = canCancel && CanCancelTrayWork(work);
            var wait = new TaskCompletionSource<TrayWorkResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            work.ExitWait = wait;
            work.WaitingForExit = true;
            using var deadline = _trayClock.CreateTimer(_ => wait.TrySetResult(TrayWorkResult.ExitTimedOut), null,
                TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan);
            try
            {
                var waiting = cancelling ? "설치를 중단하고 준비 파일을 정리하고 있습니다." : "파일 작업이 끝나기를 기다리고 있습니다.";
                SetTrayWorkLabel($"{work.ProjectName} · {waiting}");
                SetStatus(waiting);
                AppendLog(waiting);
                if (cancelling) RequestOperationCancellation();
                result = await wait.Task;
                if (result == TrayWorkResult.ExitTimedOut)
                {
                    var reason = cancelling
                        ? "30초 안에 설치 중단과 파일 정리가 끝나지 않았습니다. 런처를 유지합니다."
                        : "30초 안에 적용 또는 복원이 끝나지 않았습니다. 런처를 유지합니다.";
                    SetStatus(reason);
                    SetTrayWorkLabel($"{work.ProjectName} · {reason}");
                    AppendLog(reason, true);
                    await ShowConfirmationAsync("종료 대기 시간 초과", Txt(reason, 14, false),
                        "확인", "닫기", allowHidden: true);
                    return false;
                }
            }
            finally
            {
                work.ExitWait = null;
                work.WaitingForExit = false;
            }
        }
        if (result != TrayWorkResult.Unknown) return true;
        return await ShowConfirmationAsync(work.Restoring ? "복원 결과 확인 필요" : "설치 결과 확인 필요",
            Txt("업데이트 서비스의 작업 결과를 확인하지 못했습니다. 서비스에서 작업이 계속될 수 있습니다. 상태를 다시 확인해 주세요.", 14, false),
            "완전 종료", "런처 유지", allowHidden: true);
    }
}
