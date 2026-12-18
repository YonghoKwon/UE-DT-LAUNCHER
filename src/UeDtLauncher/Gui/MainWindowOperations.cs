using Avalonia.Threading;
namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _operationCancellation;
    private OperationStatus? _resumeOperation;
    private RecommendationChange? _resumeRecommendation;
    private bool? _retainedPartialDownload;
    private bool _pauseAvailable;
    private bool _catalogRetryShown;
    private long _uiProgressGeneration;
    private bool _readOnlyRecoveryFollowUp;

    private void StartCancellableUiOperation(CancellationTokenSource cancellation)
    {
        _operationCancellation=cancellation;
        _pauseAvailable=false;
        _downloadRate.Reset();
        if (_presentation.Kind == LauncherUiOperation.Catalog) return;
        _viewModel.GeneralState=GeneralLauncherState.Working;
        Build();
    }
    private void FinishUiOperation()
    {
        Interlocked.Increment(ref _uiProgressGeneration);
        _operationCancellation=null;
        _running=false;
        FinishTrayWork();
        RecordSelectedCardStatus();
        Build();
    }
    private void RecordCancelledOperation(OperationStatus? operation, bool? retainedPartial = null, RecommendationChange? recommendation = null)
    {
        _resumeOperation=operation;
        _resumeRecommendation=operation?.Selection == recommendation?.Recommended ? recommendation : null;
        _retainedPartialDownload=retainedPartial;
        _viewModel.GeneralState=GeneralLauncherState.RecoverableError;
        _presentation.Complete(CanResumeSelected()
            ? retainedPartial == true
                ? "다운로드를 일시 정지했습니다. 받은 부분부터 이어받을 수 있습니다."
                : "작업을 중단했습니다. 다시 다운로드하면 받던 파일을 처음부터 받을 수 있습니다."
            : "작업을 중단했습니다. 설치 상태를 다시 확인해 주세요.", showCompletion: false);
        if (HasProjectCards)
        {
            _installState = "작업 중단";
            _installDetail = _presentation.Title;
        }
    }
    private bool CanResumeSelected()
    {try{return !_readOnlyRecoveryFollowUp && _viewModel.GeneralState!=GeneralLauncherState.RuntimeBlocked && LauncherUiOperations.CanResume(_resumeOperation,CurrentReleaseSelection());}catch{return false;}}

    private bool ResumeDuplicatesRetry() => _presentation.Retry is { } retry &&
        retry.Operation == (_resumeOperation?.Command == "repair" ? LauncherUiOperation.Repair : LauncherUiOperation.Update) &&
        retry.Selection == _resumeOperation?.Selection && retry == CurrentContext(retry.Operation);
    private async Task ResumeUiOperationAsync()
    {
        if(_running || _trayExitPending || !CanResumeSelected())return;
        var previous=_resumeOperation!;_running=true;
        var history = BeginDeveloperHistory("다운로드 재개");
        var interrupted = _resumeRecommendation;
        BeginOperation(LauncherUiOperation.Check);
        BeginTrayWork(showInstall: true);
        using var cancellation=new CancellationTokenSource();
        try
        {
            var context=CaptureUiOperation(previous.Selection);var config=await RunConfig(false,false);config.UiResumeOperation=previous;
            interrupted ??= CheckedRecommendationFor(context);
            StartCancellableUiOperation(cancellation);
            var progress = CreateUiProgress(history);
            if (!await CanMutateRecommendationAsync(context, interrupted, cancellation.Token, progress))
            {
                history?.Finish(LauncherHistoryResult.Waiting);
                return;
            }
            BeginOperation(LauncherUiOperation.Update); Build();
            var result=await _uiBackend.ExecuteAsync(context,config,previous.Command=="repair",false,progress,_fileLogger,cancellation.Token);
            ValidateUiResult(context, result);
            if (result.Completion != LauncherUiCompletion.Checked) RecordTrayWorkResult(TrayWorkResult.Completed);
            _resumeOperation=null;
            if (_presentation.Committing) ShowInstallationNotice(result);
            if(result.Completion==LauncherUiCompletion.CommittedRefreshRequired)
            {
                history?.Finish(LauncherHistoryResult.Completed, "적용");
                CommittedUiRefreshRequired(failure:result.FollowUpFailure);
                return;
            }
            if(ApplyUiResult(context,result)){_presentation.Complete("다운로드 재개 및 검증 완료");Build();}
            FinishHistoryForObservation(history, result.Runtime);
        }
        catch(LauncherUiCancelledException cancelled){RecordTrayWorkResult(TrayWorkResult.Cancelled);history?.Finish(LauncherHistoryResult.Cancelled);RecordCancelledOperation(cancelled.Operation,cancelled.RetainedPartialDownload,interrupted);}
        catch(OperationCanceledException error)
        {
            if (ReportUnconfirmedTrayWork(error)) { history?.Finish(LauncherHistoryResult.Unknown); return; }
            RecordTrayWorkResult(TrayWorkResult.Cancelled);
            history?.Finish(LauncherHistoryResult.Cancelled);
            RecordCancelledOperation(previous,recommendation:interrupted);
        }
        catch(Exception error)
        {
            if (ReportUnconfirmedTrayWork(error)) { history?.Finish(LauncherHistoryResult.Unknown); return; }
            RecordTrayWorkResult(TrayWorkResult.Failed);
            history?.Finish(LauncherHistoryResult.Failed);
            MarkError(error,"작업 재개 실패");
        }
        finally{FinishUiOperation();}
    }
    private void CommittedUiRefreshRequired(string completedTitle="설치 완료",LauncherUiPostCommitFailure? failure=null)
    {
        RefreshProjectStorage();
        EndCancellableUiPhase();
        _readOnlyRecoveryFollowUp=true;
        _presentation.Retry=CurrentContext(LauncherUiOperation.Check);
        var detail=failure?.Stage switch{"Launch"=>"실행 상태 재확인 필요","Integration"=>"바로가기 상태 재확인 필요",_=>"상태 재확인 필요"};
        if (failure?.Stage == "Integration")
            RecordDeveloperHistory("바로가기", "적용", LauncherHistoryResult.Failed);
        else if (failure?.Stage != "Launch")
            RecordDeveloperHistory("상태 확인", "재확인", failure is null ? LauncherHistoryResult.Unknown : LauncherHistoryResult.Failed);
        MarkError(failure?.Error??new AgentOperationException("status-refresh-required",Guid.NewGuid().ToString("N"),"설치는 완료됐습니다. 설치 상태를 다시 확인해 주세요."),completedTitle+" · "+detail,showDialog:false);
    }
    private void ClearResumeAfterMutation(LauncherUiOperationContext context)
    {
        if(_resumeOperation?.Selection==context.Selection)_resumeOperation=null;
    }
    private LauncherUiOperationContext DisplaySelectionContext() => DisplaySelectionContext(_selectedProject);

    private LauncherUiOperationContext DisplaySelectionContext(ProjectUiConfig project)
    {
        var release=SelectedCatalogRelease(project.ProjectId);
        return new(_config.IsManagedDeployment,project.ProjectId,_config.Environment,_config.Channel,CurrentPlatform,
            _config.VersionPolicy,_config.RequestedVersion,release is null?null:new(release.ProjectId,release.Environment,release.Channel,release.Platform,release.Version));
    }
    private void InvalidateDisplayedInstallation()
    {
        _selectedRuntimeConfig=null;_viewModel.ProjectStatus=null;_readOnlyRecoveryFollowUp=_pendingRelocationResume is not null;_checkedRecommendation=null;
        _viewModel.GeneralState=GeneralLauncherState.Checking;
        _installState="확인 필요";_installDetail="배포 선택이 변경되었습니다. 설치 상태를 확인하고 있습니다.";
        _presentation.Retry=null;
    }
    private void EndCancellableUiPhase(bool rebuild = true)
    {
        Interlocked.Increment(ref _uiProgressGeneration);
        _operationCancellation=null;
        if (rebuild) Build();
    }
    private void BeginReadOnlyFollowUp(string completedTitle)
    {
        EndCancellableUiPhase();
        _readOnlyRecoveryFollowUp=true;
        _presentation.BeginFollowUp(completedTitle+" · 설치 상태 확인 중");
        _presentation.Retry=CurrentContext(LauncherUiOperation.Check);
        Build();
    }
    private void RequestOperationCancellation()
    {
        if (_operationCancellation is null || _operationCancellation.IsCancellationRequested ||
            (!IsDeveloper && (_presentation.Committing || _trayWork?.Applying == true))) return;
        _presentation.DownloadDetails = null;
        SetStatus(_presentation.Kind == LauncherUiOperation.Catalog
            ? "목록 확인을 중단하는 중입니다."
            : "중단 요청 중 · 파일 작업과 안전한 복구가 끝날 때까지 기다려 주세요.");
        _operationCancellation.Cancel(); Build();
    }
    private LauncherUiOperationContext CaptureUiOperation(ReleaseSelection? expected=null)
    {
        var selection=CurrentReleaseSelection();
        if(expected is not null && expected!=selection)throw new InvalidDataException("선택한 배포가 변경되었습니다. 다시 확인해 주세요.");
        return new(_config.IsManagedDeployment,_selectedProject.ProjectId,_config.Environment,_config.Channel,CurrentPlatform,
            _config.VersionPolicy,_config.RequestedVersion,selection);
    }
    private void ValidateUiResult(LauncherUiOperationContext context,LauncherUiOperationResult result)
    {
        if(context!=CaptureUiOperation())throw new InvalidDataException("선택이 변경된 작업 결과를 표시할 수 없습니다.");
        context.Validate(result);
    }
    private Action<LauncherProgress> CreateUiProgress(LauncherHistoryOperation? history = null)
    {
        var generation=Interlocked.Increment(ref _uiProgressGeneration);
        var trayWork = _trayWork;
        return value=>
        {
            // The backend can start applying before its progress reaches the dispatcher.
            if (value.Stage is "Apply" or "Backup" && Interlocked.Read(ref _uiProgressGeneration) == generation)
                trayWork?.BeginApply();
            void Apply()
            {
                if(_running && Interlocked.Read(ref _uiProgressGeneration)==generation &&
                    _operationCancellation?.IsCancellationRequested!=true)
                {
                    history?.Progress(value.Stage);
                    ReportTrayWork(trayWork, value);
                    EngineProgress(value);
                }
            }
            if(Dispatcher.UIThread.CheckAccess())Apply();
            else Dispatcher.UIThread.Post(Apply);
        };
    }
    private static void FinishHistoryForObservation(LauncherHistoryOperation? history, RuntimeObservation? runtime, string? stage = null) =>
        history?.Finish(runtime?.State is RuntimeState.Quiescent or RuntimeState.Running
            ? LauncherHistoryResult.Completed : LauncherHistoryResult.Unknown, stage);

    private bool ApplyUiResult(LauncherUiOperationContext context,LauncherUiOperationResult result)
    {
        ValidateUiResult(context,result);
        if (result.Completion != LauncherUiCompletion.Checked) RefreshProjectStorage();
        TrackRuntime(context, result, foreground: true);
        return ApplyUiResultState(result);
    }

    private bool ApplyUiResultState(LauncherUiOperationResult result)
    {
        _selectedRuntimeConfig=result.Config;_viewModel.ApplyProjectStatus(result.Status);
        if (!SelectedInstallationDamaged) _damageDiagnostic = null;
        _installState=LauncherDashboardViewModel.InstallationLabel(_viewModel.GeneralState);
        _installDetail=result.Status switch
        {
            {IsInstalled:false,PreviousInstallation:{ } previous} when !IsDeveloper=>$"기존 설치 {previous.Release.Version}을 보존하고 새 버전을 설치합니다.",
            {IsInstalled:false}=>"프로젝트를 처음 설치할 수 있습니다.",
            {UpdateRequired:true}=>$"확인이 필요한 파일: 누락 {result.Status.MissingFiles}개, 변경 {result.Status.ChangedFiles}개",
            _=>"설치된 파일이 선택한 배포와 일치합니다."
        };
        var runtimeReady = _viewModel.ApplyRuntimeObservation(result.Runtime);
        if (result.LaunchWarning is not null)
        {
            _installDetail += " " + RuntimeLaunchWarning.Message;
            _presentation.Retry = null;
            _presentation.Complete(RuntimeLaunchWarning.Title);
            if (ShowsProjectCards)
                _projectListNotice = $"{_selectedProject.DisplayName} · {RuntimeLaunchWarning.Title}";
            AppendLog(RuntimeLaunchWarning.Message, false);
            Build();
            return false;
        }
        if(!runtimeReady)
        {
            if (result.Runtime?.State == RuntimeState.Running)
            {
                _presentation.Retry = null;
                if (result.Config.ManagedIntegrationWarning is { } warning)
                {
                    _installDetail += " " + warning;
                    AppendLog(warning, true);
                }
                _presentation.Complete(LauncherDashboardViewModel.RunningLabel, showCompletion: false);
                Build();
            }
            else MarkError(new RuntimeBlockedException(LauncherDashboardViewModel.RequireRuntimeObservation(result.Runtime)),
                "실행 상태 확인", showDialog: false);
            return false;
        }
        if(result.Completion==LauncherUiCompletion.Checked && _pendingRelocationResume is null)_readOnlyRecoveryFollowUp=false;
        return true;
    }
    private async Task RestoreUiPreviewAsync(LauncherUiOperationContext context,LauncherConfig config,RollbackPreview preview)
    {
        var history = BeginDeveloperHistory("백업 복원", "적용");
        LauncherRestoreResult restoration;
        try
        {
            if(context!=CaptureUiOperation())throw new InvalidDataException("선택한 배포가 변경되었습니다.");
            EndCancellableUiPhase();
            if (_trayWork is null) BeginTrayWork(showInstall: false);
            _trayWork!.Restoring = true;
            SetTrayWorkLabel(null);
            restoration=await _restorePreview(config,preview);
        }
        catch
        {
            history?.Finish(LauncherHistoryResult.Failed);
            throw;
        }
        if(restoration.Disposition==LauncherRestoreDisposition.Unknown)
        {
            RecordTrayWorkResult(TrayWorkResult.Unknown);
            history?.Finish(LauncherHistoryResult.Unknown);
            ClearResumeAfterMutation(context);
            _readOnlyRecoveryFollowUp=true;_presentation.Retry=CurrentContext(LauncherUiOperation.Check);
            if(restoration.Error is not null)AppendLog(DiagnosticRedactor.Redact(restoration.Error.ToString()),true);
            MarkError(new AgentOperationException("recovery-outcome-unknown",(restoration.Error as AgentOperationException)?.CorrelationId??Guid.NewGuid().ToString("N"),"백업 복원 결과를 확인하지 못했습니다. 설치 상태를 먼저 확인해 주세요."),"복원 결과 확인 필요",showDialog:false);return;
        }
        RecordTrayWorkResult(TrayWorkResult.Completed);
        history?.Finish(LauncherHistoryResult.Completed);
        RefreshProjectStorage();
        ClearResumeAfterMutation(context);
        _readOnlyRecoveryFollowUp=true;
        _selectedRuntimeConfig=config;
        BeginReadOnlyFollowUp("백업 복원 완료");
        var followUp = BeginDeveloperHistory("상태 확인", "재확인");
        try
        {
            var result=await _uiBackend.CheckAsync(context,config,CreateUiProgress(followUp));
            var ready = ApplyUiResult(context,result);
            FinishHistoryForObservation(followUp, result.Runtime, "재확인");
            if(!ready)return;
            _presentation.Complete("백업 복원 완료");Build();
        }
        catch(Exception ex)
        {
            followUp?.Finish(LauncherHistoryResult.Failed, "재확인");
            _readOnlyRecoveryFollowUp=true;
            _presentation.Retry=CurrentContext(LauncherUiOperation.Check);
            MarkError(ex,"백업 복원 완료 · 상태 재확인 필요",showDialog:false);
        }
    }
}
