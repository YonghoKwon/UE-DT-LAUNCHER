using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow : Window
{
    private async Task ExecutePrimaryActionAsync()
    {
        if (_running) return;
        if (_readOnlyRecoveryFollowUp) { await RefreshInstallStatusAsync(); return; }
        if (_configurationError is not null)
        {
            _agentStatusTimer.Stop(); _selectedRuntimeConfig = null; _viewModel.ProjectStatus = null; _catalog = new();
            _presentation.ErrorCode = null; _presentation.SupportId = null; _presentation.Retry = null;
            LoadConfig(); Build();
            await RebindUserLoggerAsync();
            if (_configurationError is not null) return;
            StartStatusPolling();
            _startupInitialized = false; await InitializeStartupAsync(); return;
        }
        if (!IsDeveloper && _viewModel.GeneralState == GeneralLauncherState.UpdateAvailable)
        {
            if (SelectedInstallationDamaged) { await TroubleshootAsync(); return; }
            if (LowerRecommendation() is { } recommendation && !RecommendationExplained(recommendation))
            {
                _explainedRecommendation = recommendation.Recommended;
                Build();
                return;
            }
        }
        switch (_viewModel.PrimaryAction)
        {
            case PrimaryActionKind.Install:
            case PrimaryActionKind.Update:
                await RunAsync(false, false);
                break;
            case PrimaryActionKind.Launch:
                await LaunchInstalledAsync();
                break;
            case PrimaryActionKind.RetryCheck:
                await RefreshAgentStatusAsync();
                if (await RefreshCatalog(false, suppressDialog: true) && HasProject)
                    await RefreshAuthorizedSelectionAsync();
                break;
        }
    }

    private async Task<bool> RefreshCatalog(bool rebuild, bool suppressDialog = false, bool readOnly = false,
        CancellationToken cancellationToken = default)
    {
        var requested = DisplaySelectionContext();
        var visualsChanged = false;
        var obsoleteImages = false;
        var recoveringCatalog = !IsDeveloper && CatalogFailed;
        var ownsBusy = !_running;
        var previousCatalogState = _catalogState;
        var history = BeginDeveloperHistory("배포 목록");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _projectCardLifetime.Token);
        var token = linked.Token;
        if (ownsBusy)
        {
            BeginOperation(LauncherUiOperation.Catalog);
            _running = true;
            StartCancellableUiOperation(linked);
            SetBusy(true);
        }
        try
        {
            _catalogState = "카탈로그 확인 중...";
            if (rebuild) Build();
            var catalogConfig = await RunProjectConfig(_selectedProject, requested, readOnly: readOnly, token: token);
            var catalog = _catalogLoader is null
                ? await CatalogSnapshotService.LoadAsync(catalogConfig, CurrentPlatform, token,
                    includeImages: !_releasePresentation || _presentationWindow is not null, progress: CreateUiProgress(history),
                    cacheProfile: ConfigPath + "|" + catalogConfig.ClientProfile)
                : await _catalogLoader(catalogConfig, CurrentPlatform, token);
            token.ThrowIfCancellationRequested();
            if (_windowClosed) return false;
            if (requested != DisplaySelectionContext()) throw new InvalidDataException("배포 선택이 변경되었습니다. 상태를 다시 확인해 주세요.");
            _catalog = catalog;
            _presentation.ErrorCode = null; _presentation.SupportId = null;
            _catalogState = _catalog.Status;
            if (ownsBusy && _presentation.WaitingForServer)
                _presentation.Complete(_catalogState, showCompletion: false);
            visualsChanged = MergeCatalogProjects(out obsoleteImages);
            if (HasProject && requested != DisplaySelectionContext()) InvalidateDisplayedInstallation();
            UpdateReleaseNotes();
            history?.Finish(HasProject ? LauncherHistoryResult.Completed : LauncherHistoryResult.Waiting);
            return true;
        }
        catch (OperationCanceledException) when (_projectCardLifetime.IsCancellationRequested)
        {
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            history?.Finish(LauncherHistoryResult.Cancelled);
            _catalogState = previousCatalogState;
            _presentation.Stage("Catalog");
            SetStatus("목록 확인을 중단했습니다.");
            return false;
        }
        catch (Exception ex)
        {
            history?.Finish(LauncherHistoryResult.Failed);
            _catalogState = "카탈로그 오류";
            MarkError(ex, "카탈로그 확인 실패", showDialog: !suppressDialog);
            return false;
        }
        finally
        {
            var retryShown = ownsBusy && _catalogRetryShown;
            if (ownsBusy)
            {
                _running = false;
                _catalogRetryShown = false;
                EndCancellableUiPhase(rebuild: false);
                SetBusy(false);
            }
            if (obsoleteImages && (!_releasePresentation || _presentationWindow is not null))
            {
                PresentationWindow.Content = null;
                DisposeProjectBitmaps();
            }
            if (retryShown || visualsChanged || rebuild || recoveringCatalog || !HasProject || ShowsProjectCards != (_projectCardsView is not null)) Build();
        }
    }

    private bool MergeCatalogProjects(out bool obsoleteImages)
    {
        var changed = false;
        obsoleteImages = false;
        var previous = _viewModel.ProjectsForProfile().Select(project => project.ProjectId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var previousSelection = _selectedProject.ProjectId;
        if (UsesDistributionServer)
        {
            var authorized = _catalog.Projects.Select(project => project.ProjectId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            obsoleteImages = _config.Projects.Any(project => !authorized.Contains(project.ProjectId) &&
                (project.HeroPath is not null || project.ThumbnailPath is not null));
            changed = _config.Projects.RemoveAll(project => !authorized.Contains(project.ProjectId)) != 0;
        }
        foreach (var cp in _catalog.Projects)
        {
            _localProjectVisuals.TryGetValue(cp.ProjectId, out var local);
            var name = cp.UsesProjectIdAsName || string.IsNullOrWhiteSpace(cp.DisplayName)
                ? local.DisplayName ?? cp.ProjectId : cp.DisplayName;
            var hero = cp.HeroPath ?? local.HeroPath;
            var thumbnail = cp.ThumbnailPath ?? local.ThumbnailPath;
            var configured = _config.Projects.FirstOrDefault(p => string.Equals(p.ProjectId, cp.ProjectId, StringComparison.OrdinalIgnoreCase));
            if (configured is not null)
            {
                if (UsesDistributionServer && (configured.DisplayName != name || configured.HeroPath != hero || configured.ThumbnailPath != thumbnail))
                {
                    obsoleteImages |= (configured.HeroPath is not null && configured.HeroPath != hero) ||
                        (configured.ThumbnailPath is not null && configured.ThumbnailPath != thumbnail);
                    (configured.DisplayName, configured.HeroPath, configured.ThumbnailPath) = (name, hero, thumbnail);
                    changed = true;
                }
                continue;
            }
            _config.Projects.Add(new ProjectUiConfig { ProjectId = cp.ProjectId, DisplayName = name, Description = "카탈로그에서 발견된 프로젝트입니다.", Status = $"릴리스 {cp.ReleaseCount}개", InstallPath = $"apps/{cp.ProjectId}", Technology = CurrentPlatform, SortOrder = 100, VisibleToProfiles = new List<string> { _config.ClientProfile }, HeroPath = hero, ThumbnailPath = thumbnail });
            changed = true;
        }
        if (_config.Projects.Count > 0) SelectProject();
        else
        {
            _selectedRuntimeConfig = null; _viewModel.ProjectStatus = null; _resumeOperation = null;
            _selectedProject = new ProjectUiConfig { ProjectId = "unavailable", DisplayName = "사용 가능한 프로젝트가 없습니다" };
            _viewModel.GeneralState = GeneralLauncherState.RecoverableError;
            _presentation.Title = "이 PC에 허용된 배포가 없습니다"; _presentation.Percent = null;
            _installState = "허용된 배포 없음";
            _installDetail = "배포가 필요한 경우 관리자에게 문의해 주세요.";
            if (IsDeveloper) _presentation.Complete("이 PC에 허용된 배포가 없습니다. 관리자에게 문의해 주세요.", showCompletion: false);
        }
        if (!IsDeveloper && UsesDistributionServer)
            UpdateProjectCardCatalog(previous, previousSelection);
        return changed;
    }

    private IEnumerable<CatalogReleaseOption> MatchingReleases() => MatchingReleases(_selectedProject.ProjectId);

    private IEnumerable<CatalogReleaseOption> MatchingReleases(string projectId) => _catalog.Releases.Where(r => r.ProjectId.Equals(projectId, StringComparison.OrdinalIgnoreCase) && r.Platform.Equals(CurrentPlatform, StringComparison.OrdinalIgnoreCase) && r.Environment.Equals(_config.Environment, StringComparison.OrdinalIgnoreCase) && r.Channel.Equals(_config.Channel, StringComparison.OrdinalIgnoreCase));

    private void UpdateReleaseNotes()
    {
        var release = SelectedCatalogRelease();
        _releaseNotes = string.IsNullOrWhiteSpace(release?.Notes) ? _selectedProject.Description ?? "릴리스 노트가 없습니다." : release.Notes!;
    }

    private Task<LauncherConfig> RunConfig(bool repair, bool launch) =>
        RunProjectConfig(_selectedProject, DisplaySelectionContext(), repair, launch);

    private async Task<LauncherConfig> RunProjectConfig(ProjectUiConfig project, LauncherUiOperationContext context,
        bool repair = false, bool launch = false, bool readOnly = false, CancellationToken token = default)
    {
        if (_configurationError is CliArgumentException registration) throw registration;
        var runtimePath = ConfigPath;
        var installPath = UsesDistributionServer ? null : project.InstallPath;
        var c = _config.IsManagedDeployment ? ManagedClientContext.Create(_config)
            : readOnly ? await _readOnlyRuntimeConfigLoader(runtimePath, token) : await _runtimeConfigLoader(runtimePath);
        c.ProjectId = context.ProjectId; c.Environment = context.Environment; c.Channel = context.Channel; c.TargetPlatform = context.Platform; c.VersionPolicy = context.VersionPolicy; c.RequestedVersion = context.RequestedVersion; c.RepairMode = repair; c.LaunchAfterUpdate = launch;
        c.ClientProfile = _viewModel.EffectiveProfile;
        c.ConfirmSimpleFiles = ConfirmSimpleFolderFilesAsync;
        c.SelfUpdate = null;
        if (!c.IsManagedDeployment) LauncherPaths.ResolveInPlace(c, runtimePath, installPath);
        else if (!readOnly) await WaitForManagedTrayQueryAsync(token);
        return c;
    }

    private ReleaseSelection? CurrentReleaseSelection()
    {
        if (!UsesDistributionServer) return null;
        var release = SelectedCatalogRelease();
        if (release is null && _config.VersionPolicy != "exact" && _catalog.SelectionPolicy == CatalogRecommendation.ExplicitPolicy) throw new NoPromotedReleaseException();
        if (release is null) throw new InvalidOperationException("허용된 배포 버전을 먼저 선택해 주세요.");
        return new(release.ProjectId, release.Environment, release.Channel, release.Platform, release.Version);
    }

    private CatalogReleaseOption? SelectedCatalogRelease() => SelectedCatalogRelease(_selectedProject.ProjectId);

    private CatalogReleaseOption? SelectedCatalogRelease(string projectId) => _config.VersionPolicy == "exact"
        ? MatchingReleases(projectId).FirstOrDefault(r => r.Version.Equals(_config.RequestedVersion, StringComparison.OrdinalIgnoreCase))
        : CatalogRecommendation.Find(_catalog.SelectionPolicy, MatchingReleases(projectId), r => r.IsLatest);

    private void AwaitPromotion()
    {
        _selectedRuntimeConfig = null; _viewModel.ProjectStatus = null;
        _viewModel.GeneralState = GeneralLauncherState.AwaitingPromotion;
        _installState = "실행 버전 지정 대기"; _installDetail = "관리자가 실행 버전을 지정하지 않았습니다.";
        _presentation.ErrorCode = null; _presentation.SupportId = null; _presentation.Retry = null;
        _presentation.Complete(_installDetail, showCompletion: false); Build();
    }

    private async Task RunAsync(bool repair, bool launch, ReleaseSelection? expectedSelection = null)
    {
        if (_running || _trayExitPending) return;
        if (_readOnlyRecoveryFollowUp) { await RefreshInstallStatusAsync(); return; }
        var stateBeforeOperation = _viewModel.GeneralState;
        _running = true; SetBusy(true);
        var operation = launch ? LauncherUiOperation.Launch : repair ? LauncherUiOperation.Repair : LauncherUiOperation.Update;
        var history = BeginDeveloperHistory(launch ? "실행" : repair ? "복구" : "업데이트");
        var installationTitle = _viewModel.GeneralState == GeneralLauncherState.NotInstalled ||
            _viewModel.ProjectStatus is { IsInstalled: false, PreviousInstallation: null } ? "설치 완료" : "업데이트 완료";
        using var operationCancellation = new CancellationTokenSource();
        RecommendationChange? recommendation = null;
        try
        {
            var context = CaptureUiOperation(expectedSelection);
            if (IsDeveloper && launch && !await ConfirmDevLaunch(context))
            {
                history?.Finish(LauncherHistoryResult.Cancelled);
                return;
            }
            recommendation = CheckedRecommendationFor(context);
            BeginOperation(operation);
            BeginTrayWork(showInstall: !launch || _viewModel.GeneralState != GeneralLauncherState.Ready);
            Progress(0); StartCancellableUiOperation(operationCancellation);
            var config = await RunProjectConfig(_selectedProject, DisplaySelectionContext(), repair, launch,
                token: operationCancellation.Token);
            var progress = CreateUiProgress(history);
            if (!await CanMutateRecommendationAsync(context, null, operationCancellation.Token, progress))
            {
                history?.Finish(LauncherHistoryResult.Waiting);
                return;
            }
            LauncherUiOperationResult result;
            try
            {
                result = await _uiBackend.ExecuteAsync(context, config, repair, launch, progress, _fileLogger, operationCancellation.Token);
            }
            catch (InstallPathLengthException error) when (OperatingSystem.IsWindows() && !repair && !context.Managed &&
                error.VerifiedManifest is not null)
            {
                var proposal = await ChooseShortInstallAsync(context, config, error, operationCancellation.Token);
                if (proposal is null)
                {
                    RecordTrayWorkResult(TrayWorkResult.Cancelled);
                    history?.Finish(LauncherHistoryResult.Cancelled);
                    RecordCancelledOperation(null);
                    return;
                }
                config = await RunProjectConfig(_selectedProject, DisplaySelectionContext(), repair, launch,
                    token: operationCancellation.Token);
                if (!await CanMutateRecommendationAsync(context, null, operationCancellation.Token, progress))
                {
                    history?.Finish(LauncherHistoryResult.Waiting);
                    return;
                }
                config.ExpectedResumeManifestSha256 = ResumeCache.Digest(proposal.Manifest.Json);
                config.ExpectedNewInstallDirectory = proposal.Destination.InstallDirectory;
                result = await _uiBackend.ExecuteAsync(context, config, repair, launch, progress, _fileLogger, operationCancellation.Token);
            }
            ValidateUiResult(context, result);
            if (result.Completion != LauncherUiCompletion.Checked) RecordTrayWorkResult(TrayWorkResult.Completed);
            _resumeOperation = null;
            if (_presentation.Committing || result.Completion == LauncherUiCompletion.CommittedLaunchSkipped) ShowInstallationNotice(result);
            if (result.Completion == LauncherUiCompletion.CommittedRefreshRequired)
            {
                if (launch) RecordDeveloperHistory("설치", "적용", LauncherHistoryResult.Completed);
                var outcome = !launch ? LauncherHistoryResult.Completed : result.FollowUpFailure?.Stage == "Launch"
                    ? LauncherHistoryResult.Failed : LauncherHistoryResult.Unknown;
                history?.Finish(outcome, launch ? "실행" : null);
                CommittedUiRefreshRequired(!IsDeveloper && !repair && !launch ? installationTitle : "설치 완료",
                    result.FollowUpFailure);
                return;
            }
            _presentation.Complete(result.Completion == LauncherUiCompletion.CommittedLaunchSkipped
                ? (!IsDeveloper && !repair && !launch ? installationTitle : "설치 완료 · 프로그램 실행은 생략했습니다.")
                : launch ? "실행 준비 완료" : repair ? "파일 복구 완료" : IsDeveloper ? "업데이트 확인 완료" : installationTitle);
            var ready = ApplyUiResult(context, result);
            if (launch && result.Completion == LauncherUiCompletion.CommittedLaunchSkipped)
            {
                RecordDeveloperHistory("설치", "적용", LauncherHistoryResult.Completed);
                history?.Finish(LauncherHistoryResult.Skipped, "실행");
            }
            else FinishHistoryForObservation(history, result.Runtime, launch ? "실행" : null);
            if (ready) Build();
        }
        catch (RetainedAppFilesConflict conflict)
        {
            RecordTrayWorkResult(TrayWorkResult.Failed);
            history?.Finish(LauncherHistoryResult.Failed);
            _viewModel.GeneralState = stateBeforeOperation;
            _presentation.Complete(conflict.Message, showCompletion: false);
            await ShowRetainedAppFilesConflictAsync(conflict);
        }
        catch (LauncherUiCancelledException cancelled) { RecordTrayWorkResult(TrayWorkResult.Cancelled); history?.Finish(LauncherHistoryResult.Cancelled); RecordCancelledOperation(cancelled.Operation,cancelled.RetainedPartialDownload,recommendation); }
        catch (OperationCanceledException error)
        {
            if (ReportUnconfirmedTrayWork(error)) { history?.Finish(LauncherHistoryResult.Unknown); return; }
            RecordTrayWorkResult(TrayWorkResult.Cancelled);
            history?.Finish(LauncherHistoryResult.Cancelled);
            RecordCancelledOperation(null);
        }
        catch (Exception ex)
        {
            if (ReportUnconfirmedTrayWork(ex)) { history?.Finish(LauncherHistoryResult.Unknown); return; }
            RecordTrayWorkResult(TrayWorkResult.Failed);
            history?.Finish(ex is NoPromotedReleaseException ? LauncherHistoryResult.Waiting : LauncherHistoryResult.Failed);
            MarkError(ex);
        }
        finally { FinishUiOperation(); }
    }

    private Task RefreshInstallStatusAsync(bool suppressDialog = false) =>
        RefreshInstallStatusCoreAsync(suppressDialog);

    private async Task RefreshInstallStatusCoreAsync(bool suppressDialog, CatalogReleaseOption? focusVersionAfterCheck = null)
    {
        if (_running) return;
        if (await RefreshPendingRelocationResumeAsync()) return;
        if (!HasProject) { await RefreshCatalog(true, suppressDialog: true); return; }
        if (NeedsDeveloperVersion)
        {
            _installDetail = SelectDeveloperVersionGuidance;
            Build();
            return;
        }
        var history = BeginDeveloperHistory("상태 확인");
        if (_catalog.SelectionPolicy == CatalogRecommendation.ExplicitPolicy && _config.VersionPolicy != "exact" && SelectedCatalogRelease() is null)
        { history?.Finish(LauncherHistoryResult.Waiting); AwaitPromotion(); return; }
        _running = true; SetBusy(true);
        _checkedRecommendation = null;
        string? focusAfterCheck = null;
        try
        {
            var context = CaptureUiOperation();
            BeginOperation(LauncherUiOperation.Check); _viewModel.GeneralState = GeneralLauncherState.Checking; Progress(0); Build();
            var progress = CreateUiProgress(history);
            var result = await _uiBackend.CheckAsync(context, await RunConfig(false, false), progress);
            ValidateUiResult(context, result);
            var change = !IsDeveloper
                ? RecommendationChange.Find(context.VersionPolicy, SelectedCatalogRelease(), result.Status)
                : null;
            var priorRuntime = change is not null && result.Runtime?.State == RuntimeState.Quiescent
                ? await ObservePreviousRecommendationRuntimeAsync(_selectedProject, context, change, progress: progress)
                : null;
            focusAfterCheck = FocusAfterDeveloperVersionCheck(focusVersionAfterCheck);
            if (ApplyUiResult(context, result) && (change is null || !ApplyPreviousRuntimeBlock(priorRuntime)))
            { _presentation.Complete(_installState); Build(); }
            FinishHistoryForObservation(history, result.Runtime);
            _checkedRecommendation = change;
        }
        catch (Exception ex)
        {
            focusAfterCheck ??= FocusAfterDeveloperVersionCheck(focusVersionAfterCheck);
            history?.Finish(LauncherHistoryResult.Failed);
            MarkError(ex, "상태 확인 실패", showDialog: !suppressDialog);
        }
        finally
        {
            if (focusAfterCheck is not null) _workspaceFocus = focusAfterCheck;
            FinishUiOperation();
        }
        if (!_showStartupSkeleton && _checkedRecommendation is not null) OfferRecommendationChange();
    }

    private async Task TroubleshootAsync()
    {
        if (_running || _trayExitPending) return;
        if (_pendingRelocationResume is { RepairRequired: true })
        { await RefreshPendingRelocationResumeAsync(repair: true); return; }
        if (_readOnlyRecoveryFollowUp) { await RefreshInstallStatusAsync(); return; }
        _running = true; SetBusy(true);
        var history = BeginDeveloperHistory("문제 해결");
        LauncherHistoryOperation? followUp = null;
        BeginOperation(LauncherUiOperation.Troubleshoot);
        LauncherUiOperationContext? context = null;
        LauncherConfig? config = null;
        LauncherUiOperationResult? checkedResult = null;
        var repairAttempted = false;
        var repairCommitted = false;
        using var cancellation = new CancellationTokenSource();
        try
        {
            if (UsesDistributionServer && _catalog.Releases.Count == 0)
            {
                if (!await RefreshCatalog(false, suppressDialog: true) || !HasProject)
                {
                    history?.Finish(LauncherHistoryResult.Waiting);
                    return;
                }
            }
            context = CaptureUiOperation(); _presentation.Retry = CurrentContext(LauncherUiOperation.Troubleshoot); config = await RunConfig(false, false);
            BeginOperation(LauncherUiOperation.Troubleshoot);
            BeginTrayWork(showInstall: false);
            Progress(0); StartCancellableUiOperation(cancellation);
            checkedResult = await _uiBackend.CheckAsync(context, config, CreateUiProgress(history), cancellation.Token);
            ValidateUiResult(context, checkedResult); _viewModel.RequireRuntimeQuiescent(checkedResult.Runtime);
            var action = LauncherUiOperations.TroubleshootAction(checkedResult.Status);
            if (action == LauncherTroubleshootAction.Repair && config.SimpleLayout is { } simple &&
                simple.ReadInstallation(simple.Root)?.Release != context.Selection)
                action = LauncherTroubleshootAction.OfferInstall;
            if (action == LauncherTroubleshootAction.Repair)
            {
                repairAttempted = true;
                ShowTrayInstallWork();
                config.SimpleSourceMatch = SimpleInstallSourceMatch.Exact;
                var repaired = await _uiBackend.ExecuteAsync(context, config, true, false, CreateUiProgress(history), _fileLogger, cancellation.Token);
                ValidateUiResult(context, repaired);
                RefreshProjectStorage();
                if (repaired.Completion != LauncherUiCompletion.Checked) RecordTrayWorkResult(TrayWorkResult.Completed);
                repairCommitted = true; ClearResumeAfterMutation(context);
                history?.Finish(LauncherHistoryResult.Completed, "복구");
                if (repaired.Completion == LauncherUiCompletion.CommittedRefreshRequired || cancellation.IsCancellationRequested) { CommittedUiRefreshRequired("파일 복구 완료", repaired.FollowUpFailure); return; }
                followUp = BeginDeveloperHistory("상태 확인", "재확인");
                BeginReadOnlyFollowUp("파일 복구 완료");
                _viewModel.RequireRuntimeQuiescent(repaired.Runtime);
                checkedResult = await _uiBackend.CheckAsync(context, config, CreateUiProgress(followUp));
                if (checkedResult.Status.UpdateRequired) throw new InvalidDataException("파일 복구 후 검증을 완료하지 못했습니다.");
            }
            if (ApplyUiResult(context, checkedResult))
            {
                _presentation.Complete(action == LauncherTroubleshootAction.OfferInstall ? "확인 완료 · 설치/업데이트가 필요합니다." : repairAttempted ? "파일 복구 완료" : "설치 상태 점검 완료", showCompletion: repairAttempted);
                Build();
            }
            FinishHistoryForObservation(repairCommitted ? followUp : history, checkedResult.Runtime);
        }
        catch (Exception ex)
        {
            if (repairCommitted)
            {
                followUp?.Finish(LauncherHistoryResult.Failed, "재확인");
                _readOnlyRecoveryFollowUp = true;
                _presentation.Retry = CurrentContext(LauncherUiOperation.Check);
                MarkError(ex, "파일 복구 완료 · 상태 재확인 필요", showDialog: false);
                return;
            }
            if (ex is not LauncherUiCancelledException && ReportUnconfirmedTrayWork(ex))
            { history?.Finish(LauncherHistoryResult.Unknown); return; }
            history?.Finish(ex is OperationCanceledException ? LauncherHistoryResult.Cancelled : LauncherHistoryResult.Failed);
            var offer = LauncherDashboardViewModel.CanOfferRecoveryRollback(repairAttempted, checkedResult?.Status.HasBackup == true, ex);
            if (ex is LauncherUiCancelledException cancelled) { RecordTrayWorkResult(TrayWorkResult.Cancelled); RecordCancelledOperation(cancelled.Operation,cancelled.RetainedPartialDownload); return; }
            if (ex is OperationCanceledException) { RecordTrayWorkResult(TrayWorkResult.Cancelled); RecordCancelledOperation(null); return; }
            if (offer && context is not null && config is not null)
            {
                EndCancellableUiPhase();
                try
                {
                    var preview = context.Managed ? await _managedRollbackPreview(config) : await Task.Run(() => BackupManager.ReadSelectionPreviewAsync(config));
                    if (preview is { CanRestore: true } && await ConfirmPreviewAsync(preview)) await RestoreUiPreviewAsync(context, config, preview);
                    else { RecordTrayWorkResult(TrayWorkResult.Failed); MarkError(ex, "문제 해결 실패"); }
                }
                catch (Exception rollbackError) { RecordTrayWorkResult(TrayWorkResult.Failed); MarkError(rollbackError, "문제 해결 실패"); }
            }
            else { RecordTrayWorkResult(TrayWorkResult.Failed); MarkError(ex, "문제 해결 실패"); }
        }
        finally { FinishUiOperation(); }
    }

    private Task RollbackLatestAsync() => RollbackLatestWithOwnerAsync(null);

    private async Task RollbackLatestWithOwnerAsync(Window? owner)
    {
        if (_running || _trayExitPending) return;
        if (_readOnlyRecoveryFollowUp) { await RefreshInstallStatusAsync(); return; }
        var previousPresentation = _presentation.Capture();
        var previousState = _viewModel.GeneralState;
        _running = true; SetBusy(true);
        var applying = false;
        try
        {
            var context = CaptureUiOperation();
            _presentation.Retry = CurrentContext(LauncherUiOperation.Rollback);
            var config = await RunConfig(false, false); context.Pin(config);
            if (context.Selection is not null)
            {
                if (context.Managed) ManagedClientContext.Bind(config, context.Selection);
                else VersionedReleasePaths.Bind(config, context.Selection);
            }
            var preview = config.IsManagedDeployment
                ? await _managedRollbackPreview(config)
                : await Task.Run(() => BackupManager.ReadSelectionPreviewAsync(config));
            if (preview is null || !preview.CanRestore)
            { _presentation.Retry = CurrentContext(LauncherUiOperation.Check); SetStatus("복원할 수 있는 백업 정보를 확인해 주세요."); return; }
            if (!await ConfirmPreviewAsync(preview, owner))
            { _presentation.Restore(previousPresentation); _viewModel.GeneralState = previousState; return; }
            BeginOperation(LauncherUiOperation.Rollback);
            applying = true;
            await RestoreUiPreviewAsync(context, config, preview);
        }
        catch (Exception ex)
        {
            if (!applying) RecordDeveloperHistory("백업 복원", "준비", LauncherHistoryResult.Failed);
            RecordTrayWorkResult(TrayWorkResult.Failed);
            MarkError(ex, "백업 복원 실패");
        }
        finally { FinishUiOperation(); }
    }

    private Task<bool> ConfirmRollback(string backupName, BackupInfo? info, Window? owner = null)
    {
        return ShowConfirmationAsync("백업 복원 확인", new StackPanel
        {
            Spacing = 12,
            Children ={
            Txt("선택한 설치의 백업 시점으로 복원합니다.",16,true),
            KeyValue("백업",backupName),KeyValue("현재 버전",info?.NewVersion??"기록 없음"),
            KeyValue("복원 상태",info?.PreviousVersion??"기록 없음"),
            Muted("다른 버전의 설치 경로로 전환하는 작업이 아닙니다. 설치 전 상태 백업은 선택 설치 파일을 제거할 수 있습니다.",14)}
        }, "백업 복원", ownerOverride: owner);
    }
    private Task<bool> ConfirmDevLaunch(LauncherUiOperationContext context)
    {
        return ShowConfirmationAsync("개발자 배포 실행 확인", new StackPanel
        {
            Spacing = 12,
            Children ={
            KeyValue("프로젝트",context.ProjectId),KeyValue("환경",context.Environment),KeyValue("채널",context.Channel),
            KeyValue("버전",context.Selection?.Version ?? context.RequestedVersion ?? "직접 Manifest"),KeyValue("OS",context.Platform)}
        }, "선택 버전 실행");
    }


}
