namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private async Task LaunchInstalledAsync(ReleaseSelection? expectedSelection = null, Action? onStateChanged = null)
    {
        if (_running || _trayExitPending || _readOnlyRecoveryFollowUp || !HasProject) return;
        var displayedVersion = _viewModel.ProjectStatus?.InstalledVersion;
        var refreshSelection = false;
        _running = true;
        SetBusy(true);
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        try
        {
            var context = CaptureUiOperation(expectedSelection);
            BeginOperation(LauncherUiOperation.Launch);
            BeginTrayWork(showInstall: false);
            StartCancellableUiOperation(cancellation);
            if (context.Managed) await WaitForManagedTrayQueryAsync(token);

            if (UsesDistributionServer)
            {
                if (!await RefreshCatalog(false, suppressDialog: true, readOnly: true, cancellationToken: token) || !HasProject) return;
                token.ThrowIfCancellationRequested();
                if (DisplaySelectionContext() != context)
                {
                    refreshSelection = true;
                    onStateChanged?.Invoke();
                    return;
                }
            }

            var config = await RunProjectConfig(_selectedProject, context, readOnly: true, token: token);
            var progress = CreateUiProgress();
            var installation = await _uiBackend.CheckAsync(context, config, progress, token);
            if (!ApplyUiResult(context, installation))
            {
                onStateChanged?.Invoke();
                return;
            }
            if (!installation.Status.IsInstalled || installation.Status.UpdateRequired || (context.Selection is null &&
                (string.IsNullOrWhiteSpace(displayedVersion) ||
                 !string.Equals(displayedVersion, installation.Status.InstalledVersion, StringComparison.OrdinalIgnoreCase))))
            {
                onStateChanged?.Invoke();
                _presentation.Complete(_installState, showCompletion: false);
                return;
            }

            var recommendation = RecommendationChange.Find(context.VersionPolicy, SelectedCatalogRelease(), installation.Status);
            if (!await CanMutateRecommendationAsync(context, recommendation, token, progress))
            {
                onStateChanged?.Invoke();
                return;
            }
            if (_cardOperation && CardAction(_viewModel.GeneralState, installation.Status,
                recommendation is not null && !RecommendationExplained(recommendation)) != "실행")
            {
                onStateChanged?.Invoke();
                _presentation.Complete(_installState, showCompletion: false);
                return;
            }
            token.ThrowIfCancellationRequested();
            EndCancellableUiPhase();
            var started = await _uiBackend.LaunchInstalledAsync(context, installation, token);
            _presentation.Complete("프로그램 실행을 요청했습니다.");
            ApplyUiResult(context, started);
        }
        catch (OperationCanceledException)
        {
            _viewModel.GeneralState = GeneralLauncherState.RecoverableError;
            _presentation.Retry = CurrentContext(LauncherUiOperation.Check);
            _presentation.Complete("실행 요청을 취소했습니다. 상태를 다시 확인해 주세요.", showCompletion: false);
        }
        catch (Exception error)
        {
            MarkError(error, "실행 실패");
        }
        finally
        {
            FinishUiOperation();
            if (refreshSelection && !_trayExitPending) await RefreshAuthorizedSelectionAsync(suppressDialog: true);
        }
    }
}
