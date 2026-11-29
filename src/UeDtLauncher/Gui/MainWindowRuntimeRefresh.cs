namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private static readonly TimeSpan RuntimeReadInterval = TimeSpan.FromSeconds(1);
    private readonly Dictionary<LauncherUiOperationContext, RuntimeWatch> _runtimeWatches = new();
    private bool _runtimeReadInProgress;

    private sealed class RuntimeWatch(LauncherConfig displayConfig, string path, LauncherUiOperationResult result)
    {
        internal LauncherConfig DisplayConfig { get; } = displayConfig;
        internal string Path { get; } = path;
        internal LauncherUiOperationResult Result { get; set; } = result;
        internal LauncherConfig? ForegroundConfig { get; set; }
        internal Task? SupervisorExited => Result.SupervisorExited;
    }

    private static LauncherUiOperationContext RuntimeTarget(LauncherUiOperationContext context) =>
        context.Selection is { } selection ? context with { VersionPolicy = "exact", RequestedVersion = selection.Version } : context;

    private static bool RuntimeNeedsRefresh(RuntimeObservation? observation) =>
        observation?.State is RuntimeState.Running or RuntimeState.LaunchPending;

    private void TrackRuntime(LauncherUiOperationContext context, LauncherUiOperationResult result, bool foreground = false)
    {
        if (_windowClosed || result.Runtime is null) return;
        var target = RuntimeTarget(context);
        if (!RuntimeNeedsRefresh(result.Runtime))
        {
            if (_runtimeWatches.Remove(target)) SetTrayStatus(TrayStatus);
            return;
        }

        if (_runtimeWatches.TryGetValue(target, out var existing) && WatchScopeMatches(existing) &&
            RuntimeNeedsRefresh(existing.Result.Runtime) &&
            (result.SupervisorExited is null || ReferenceEquals(result.SupervisorExited, existing.SupervisorExited)))
        {
            existing.Result = result with { SupervisorExited = existing.SupervisorExited };
            if (foreground) existing.ForegroundConfig = result.Config;
        }
        else
        {
            var watch = new RuntimeWatch(_config, ConfigPath, result)
                { ForegroundConfig = foreground ? result.Config : null };
            _runtimeWatches[target] = watch;
            _ = RefreshWhenRuntimeEndsAsync(target, watch, _trayLifetime.Token);
        }
        if (foreground) SetTrayStatus(TrayStatus);
    }

    private bool WatchScopeMatches(RuntimeWatch watch) => !_windowClosed &&
        ReferenceEquals(_config, watch.DisplayConfig) && ConfigPath == watch.Path;

    private async Task RefreshWhenRuntimeEndsAsync(LauncherUiOperationContext target, RuntimeWatch watch, CancellationToken token)
    {
        bool IsCurrent() => WatchScopeMatches(watch) && _runtimeWatches.TryGetValue(target, out var latest) &&
            ReferenceEquals(latest, watch);

        try
        {
            // A completed task also catches an exit that occurred before the first Running snapshot reached the UI.
            await Task.Yield();
            if (watch.SupervisorExited is { } exited) await exited.WaitAsync(token);
            else await Task.Delay(RuntimeReadInterval, token);

            while (IsCurrent() && !token.IsCancellationRequested)
            {
                if (!_running && !_runtimeReadInProgress && _trayCheck is null && !_agentStatusRefreshing)
                {
                    var generation = Interlocked.Read(ref _uiProgressGeneration);
                    var foreground = watch.ForegroundConfig;
                    var observed = await ReadWatchedRuntimeAsync(target, watch.Result.Config, token);
                    if (!IsCurrent()) break;
                    if (!_running && generation == Interlocked.Read(ref _uiProgressGeneration) &&
                        observed is not null && !RuntimeNeedsRefresh(observed))
                    {
                        watch.Result = watch.Result with { Runtime = observed };
                        if (observed.State == RuntimeState.Quiescent) _runtimeWatches.Remove(target);
                        ApplyRuntimeRefresh(target, watch, foreground, observed);
                        return;
                    }
                }
                await Task.Delay(RuntimeReadInterval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            if (_runtimeWatches.TryGetValue(target, out var latest) && ReferenceEquals(latest, watch) && !WatchScopeMatches(watch))
                _runtimeWatches.Remove(target);
        }
    }

    private async Task<RuntimeObservation?> ReadWatchedRuntimeAsync(LauncherUiOperationContext target,
        LauncherConfig config, CancellationToken token)
    {
        _runtimeReadInProgress = true;
        var request = ReadAsync();
        if (target.Managed) _managedTrayQuery = request;
        try { return await request; }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // Keep the mutation controls blocked until the owning store or Agent answers.
            return null;
        }
        finally
        {
            if (ReferenceEquals(_managedTrayQuery, request)) _managedTrayQuery = null;
            _runtimeReadInProgress = false;
            DispatchPendingTrayCheck();
        }

        async Task<RuntimeObservation?> ReadAsync() => await _uiBackend.ReadTrackedRuntimeAsync(target, config, token);
    }

    private void ApplyRuntimeRefresh(LauncherUiOperationContext target, RuntimeWatch watch,
        LauncherConfig? foreground, RuntimeObservation observation)
    {
        var project = _viewModel.ProjectsForProfile().FirstOrDefault(item => item.ProjectId == target.ProjectId);
        if (project is not null && RuntimeTarget(DisplaySelectionContext(project)) == target)
        {
            if (foreground is not null && ReferenceEquals(_selectedRuntimeConfig, foreground) &&
                _viewModel.GeneralState == GeneralLauncherState.RuntimeBlocked && _viewModel.ProjectStatus is { } status &&
                RuntimeTarget(DisplaySelectionContext()) == target)
            {
                var current = new LauncherUiOperationResult(foreground, foreground.SelectedRelease, status, observation,
                    LauncherUiCompletion.Completed);
                if (ApplyUiResultState(current)) _presentation.Complete(_installState, showCompletion: false);
                RecordSelectedCardStatus();
                Build();
            }
            else if (_projectCardStatuses.TryGetValue(project.ProjectId, out var card) &&
                RuntimeTarget(card.Context) == target && card.State == GeneralLauncherState.RuntimeBlocked)
            {
                var installed = watch.Result.Status;
                var state = observation.State == RuntimeState.Quiescent
                    ? LauncherDashboardViewModel.InstallationState(installed, developer: false)
                    : GeneralLauncherState.RuntimeBlocked;
                var change = RecommendationChange.Find(card.Context.VersionPolicy, SelectedCatalogRelease(project.ProjectId), installed);
                _projectCardStatuses[project.ProjectId] = card with
                {
                    State = state,
                    Label = state == GeneralLauncherState.RuntimeBlocked
                        ? LauncherDashboardViewModel.RuntimeLabel(observation.State) : LauncherDashboardViewModel.InstallationLabel(state),
                    Action = CardAction(state, installed, change is not null && !RecommendationExplained(change)),
                    Guidance = null
                };
                if (_projectCardsView?.Items.TryGetValue(project.ProjectId, out var item) == true) UpdateProjectCard(project, item);
            }
        }
        SetTrayStatus(TrayStatus);
    }

    private TrayProjectStatus PresentTrayRuntime(TrayProjectStatus project)
    {
        var ready = project.UnblockedStatus ?? project.Status;
        if (project.Target is { } target && _runtimeWatches.TryGetValue(RuntimeTarget(target), out var watch) &&
            WatchScopeMatches(watch) && watch.Result.Runtime is { } runtime && runtime.State != RuntimeState.Quiescent)
            return project with { Status = LauncherDashboardViewModel.RuntimeLabel(runtime.State), UnblockedStatus = ready };
        return project.UnblockedStatus is null ? project : project with { Status = ready, UnblockedStatus = null };
    }
}
