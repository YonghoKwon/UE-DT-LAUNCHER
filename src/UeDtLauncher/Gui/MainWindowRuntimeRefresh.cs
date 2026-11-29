namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private static readonly TimeSpan RuntimeReadInterval = TimeSpan.FromSeconds(1);
    private readonly Dictionary<LauncherUiOperationContext, RuntimeWatch> _runtimeWatches = new();
    private bool _runtimeReadInProgress;

    private sealed class RuntimeWatch(LauncherConfig displayConfig, string path, LauncherConfig config,
        RuntimeObservation observation, Task? supervisorExited)
    {
        internal LauncherConfig DisplayConfig { get; } = displayConfig;
        internal string Path { get; } = path;
        internal LauncherConfig Config { get; set; } = config;
        internal RuntimeObservation Observation { get; set; } = observation;
        internal ManagedProjectStatus? Installation { get; set; }
        internal LauncherConfig? ForegroundConfig { get; set; }
        internal Task? SupervisorExited { get; } = supervisorExited;
        internal TaskCompletionSource Reconcile { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal HashSet<LauncherUiOperationContext> BlockedRecommendations { get; } = [];
    }

    private static LauncherUiOperationContext RuntimeTarget(LauncherUiOperationContext context, string? version = null)
    {
        var exact = context.Selection?.Version ?? version ?? context.RequestedVersion;
        return exact is null ? context : context with { VersionPolicy = "exact", RequestedVersion = exact };
    }

    private LauncherUiOperationContext DisplayRuntimeTarget(ProjectUiConfig project)
    {
        var context = DisplaySelectionContext(project);
        if (!UsesDistributionServer) context = context with { Selection = null };
        return RuntimeTarget(context, SelectedCatalogRelease(project.ProjectId)?.Version ??
            (project == _selectedProject ? _viewModel.ProjectStatus?.AvailableVersion : null));
    }

    private static bool RuntimeNeedsRefresh(RuntimeObservation? observation) =>
        observation?.State is RuntimeState.Running or RuntimeState.LaunchPending;

    private void TrackRuntime(LauncherUiOperationContext context, LauncherUiOperationResult result, bool foreground = false)
        => TrackRuntimeCore(RuntimeTarget(context, result.Status.AvailableVersion), result.Config, result.Runtime,
            result.SupervisorExited, result.Status, foreground, blockedRecommendation: null);

    private void TrackPreviousRuntime(LauncherUiOperationContext previous, LauncherConfig config, RuntimeObservation? observation,
        LauncherUiOperationContext recommended) =>
        TrackRuntimeCore(RuntimeTarget(previous), config, observation, null, null, false, RuntimeTarget(recommended));

    private void TrackRuntimeCore(LauncherUiOperationContext target, LauncherConfig config, RuntimeObservation? observation,
        Task? supervisorExited, ManagedProjectStatus? installation, bool foreground, LauncherUiOperationContext? blockedRecommendation)
    {
        if (_windowClosed || observation is null) return;
        if (_runtimeWatches.TryGetValue(target, out var existing) && !WatchScopeMatches(existing))
            existing = null;
        if (!RuntimeNeedsRefresh(observation))
        {
            if (observation.State == RuntimeState.Quiescent && blockedRecommendation is not null &&
                existing?.BlockedRecommendations.Remove(blockedRecommendation) == true &&
                existing.BlockedRecommendations.Count == 0 &&
                (existing.ForegroundConfig is null || DisplayRuntimeTarget(_selectedProject) != target))
            {
                // The explicit recommendation check is already applying this result to its own view.
                _runtimeWatches.Remove(target);
                SetTrayStatus(TrayStatus);
                return;
            }
            // A side read must not cancel the foreground reconciliation. Wake the watch and
            // recheck after the side operation releases the UI/Agent gate.
            if (existing is not null && RuntimeNeedsRefresh(existing.Observation) &&
                (!foreground || existing.BlockedRecommendations.Count != 0))
            {
                existing.Reconcile.TrySetResult();
                return;
            }
            if (observation.State == RuntimeState.Quiescent)
                _runtimeWatches.Remove(target);
            else
                _runtimeWatches[target] = new(_config, ConfigPath, config, observation, supervisorExited: null);
            SetTrayStatus(TrayStatus);
            return;
        }

        RuntimeWatch watch;
        if (existing is not null && RuntimeNeedsRefresh(existing.Observation) &&
            (supervisorExited is null || ReferenceEquals(supervisorExited, existing.SupervisorExited)))
        {
            watch = existing;
            watch.Config = config;
            watch.Observation = observation;
        }
        else
        {
            watch = new RuntimeWatch(_config, ConfigPath, config, observation, supervisorExited);
            if (existing is not null) watch.BlockedRecommendations.UnionWith(existing.BlockedRecommendations);
            _runtimeWatches[target] = watch;
            _ = RefreshWhenRuntimeEndsAsync(target, watch, _trayLifetime.Token);
        }
        if (foreground) watch.ForegroundConfig = config;
        if (installation is not null) watch.Installation = installation;
        if (blockedRecommendation is not null) watch.BlockedRecommendations.Add(blockedRecommendation);
        if (foreground || blockedRecommendation is not null) SetTrayStatus(TrayStatus);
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
            await Task.WhenAny(watch.SupervisorExited ?? Task.Delay(RuntimeReadInterval, token),
                watch.Reconcile.Task).WaitAsync(token);

            while (IsCurrent() && !token.IsCancellationRequested)
            {
                if (!_running && !_runtimeReadInProgress && _trayCheck is null && !_agentStatusRefreshing)
                {
                    var generation = Interlocked.Read(ref _uiProgressGeneration);
                    var foreground = watch.ForegroundConfig;
                    var observed = await ReadWatchedRuntimeAsync(target, watch.Config, token);
                    if (!IsCurrent()) break;
                    if (!_running && generation == Interlocked.Read(ref _uiProgressGeneration) &&
                        observed is not null && !RuntimeNeedsRefresh(observed))
                    {
                        watch.Observation = observed;
                        if (observed.State == RuntimeState.Quiescent) _runtimeWatches.Remove(target);
                        ApplyRuntimeRefresh(target, watch, foreground, observed);
                        if (observed.State == RuntimeState.Quiescent)
                            await RecheckRecommendationsAsync(watch);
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

    private async Task RecheckRecommendationsAsync(RuntimeWatch watch)
    {
        if (!WatchScopeMatches(watch) || _running || watch.BlockedRecommendations.Count == 0) return;
        if (_viewModel.GeneralState == GeneralLauncherState.RuntimeBlocked &&
            watch.BlockedRecommendations.Contains(DisplayRuntimeTarget(_selectedProject)))
            await RefreshInstallStatusAsync(suppressDialog: true);
        if (!WatchScopeMatches(watch) || _running || !HasProjectCards) return;

        var removed = false;
        foreach (var (project, card) in _projectCardStatuses.ToArray())
            if (card.State == GeneralLauncherState.RuntimeBlocked &&
                watch.BlockedRecommendations.Contains(RuntimeTarget(card.Context)))
                removed |= _projectCardStatuses.Remove(project);
        if (removed) await RefreshProjectCardsAsync(pendingOnly: true);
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
        if (project is not null && DisplayRuntimeTarget(project) == target)
        {
            if (foreground is not null && ReferenceEquals(_selectedRuntimeConfig, foreground) &&
                _viewModel.GeneralState == GeneralLauncherState.RuntimeBlocked && _viewModel.ProjectStatus is { } status &&
                DisplayRuntimeTarget(_selectedProject) == target)
            {
                var current = new LauncherUiOperationResult(foreground, foreground.SelectedRelease, status, observation,
                    LauncherUiCompletion.Completed);
                if (ApplyUiResultState(current)) _presentation.Complete(_installState, showCompletion: false);
                RecordSelectedCardStatus();
                Build();
            }
            else if (watch.Installation is { } installed && _projectCardStatuses.TryGetValue(project.ProjectId, out var card) &&
                RuntimeTarget(card.Context) == target && card.State == GeneralLauncherState.RuntimeBlocked)
            {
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
        if (project.Target is { } target)
        {
            var runtime = _runtimeWatches.Values.FirstOrDefault(watch =>
                WatchScopeMatches(watch) && watch.BlockedRecommendations.Contains(target))?.Observation;
            if (_runtimeWatches.TryGetValue(target, out var own) && WatchScopeMatches(own)) runtime = own.Observation;
            if (runtime is not null && runtime.State != RuntimeState.Quiescent)
                return project with { Status = LauncherDashboardViewModel.RuntimeLabel(runtime.State), UnblockedStatus = ready };
        }
        return project.UnblockedStatus is null ? project : project with { Status = ready, UnblockedStatus = null };
    }
}
