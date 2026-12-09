namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private static readonly TimeSpan RuntimeReadInterval = TimeSpan.FromSeconds(1);
    internal TimeProvider RuntimeReadClock { get; set; } = TimeProvider.System;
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
        internal bool Observing { get; set; }
    }

    private sealed record RuntimeRefresh(RuntimeObservation? Observation,
        (LauncherUiOperationContext Target, LauncherConfig? Config, RuntimeObservation Observation)? Previous = null);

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
        LauncherUiOperationContext recommended, bool appliesRecommendation = false) =>
        TrackRuntimeCore(RuntimeTarget(previous), config, observation, null, null, false, RuntimeTarget(recommended), appliesRecommendation);

    private void TrackRuntimeCore(LauncherUiOperationContext target, LauncherConfig config, RuntimeObservation? observation,
        Task? supervisorExited, ManagedProjectStatus? installation, bool foreground,
        LauncherUiOperationContext? blockedRecommendation, bool appliesRecommendation = false)
    {
        if (_windowClosed || observation is null) return;
        if (_runtimeWatches.TryGetValue(target, out var existing) && !WatchScopeMatches(existing))
            existing = null;
        if (!RuntimeNeedsRefresh(observation))
        {
            if (observation.State == RuntimeState.Quiescent && appliesRecommendation && blockedRecommendation is not null &&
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
            if (existing is not null && (existing.Observing || existing.BlockedRecommendations.Count != 0) &&
                (!foreground || existing.BlockedRecommendations.Count != 0))
            {
                if (observation.State == RuntimeState.Quiescent)
                    existing.Config = config;
                existing.Reconcile.TrySetResult();
                if (!existing.Observing && observation.State == RuntimeState.Quiescent)
                    _ = RefreshWhenRuntimeEndsAsync(target, existing, _trayLifetime.Token);
                return;
            }
            if (observation.State == RuntimeState.Quiescent)
                _runtimeWatches.Remove(target);
            else
            {
                var unknown = new RuntimeWatch(_config, ConfigPath, config, observation, supervisorExited: null);
                if (existing is not null) unknown.BlockedRecommendations.UnionWith(existing.BlockedRecommendations);
                if (blockedRecommendation is not null) unknown.BlockedRecommendations.Add(blockedRecommendation);
                _runtimeWatches[target] = unknown;
            }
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

        watch.Observing = true;
        try
        {
            // A completed task also catches an exit that occurred before the first Running snapshot reached the UI.
            await Task.Yield();
            await Task.WhenAny(watch.SupervisorExited ?? Task.Delay(RuntimeReadInterval, RuntimeReadClock, token),
                watch.Reconcile.Task).WaitAsync(token);

            while (IsCurrent() && !token.IsCancellationRequested)
            {
                if (!_running && !_runtimeReadInProgress && _trayCheck is null && !_agentStatusRefreshing)
                {
                    var generation = Interlocked.Read(ref _uiProgressGeneration);
                    var foreground = watch.ForegroundConfig;
                    var refresh = await ReadWatchedRuntimeAsync(target, watch, token);
                    if (!IsCurrent()) break;
                    if (!_running && generation == Interlocked.Read(ref _uiProgressGeneration))
                    {
                        if (refresh.Observation is { } observed && !RuntimeNeedsRefresh(observed))
                        {
                            if (refresh.Previous is { } previous)
                                TrackPreviousRuntime(previous.Target, previous.Config ?? watch.DisplayConfig, previous.Observation, target);
                            watch.Observation = observed;
                            if (observed.State == RuntimeState.Quiescent) _runtimeWatches.Remove(target);
                            ApplyRuntimeRefresh(target, watch, foreground, observed, refresh.Previous?.Observation);
                            if (observed.State == RuntimeState.Quiescent)
                                await RecheckRecommendationsAsync(watch);
                            else
                                ApplyPreviousRuntimeToDependents(watch, observed);
                            return;
                        }
                        if (!RuntimeNeedsRefresh(watch.Observation))
                        {
                            if (refresh.Observation is not { } resumed) return;
                            watch.Observation = resumed;
                            ApplyPreviousRuntimeToDependents(watch, resumed);
                            SetTrayStatus(TrayStatus);
                        }
                    }
                }
                await Task.Delay(RuntimeReadInterval, RuntimeReadClock, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            watch.Observing = false;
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

    private async Task<RuntimeRefresh> ReadWatchedRuntimeAsync(LauncherUiOperationContext target,
        RuntimeWatch watch, CancellationToken token)
    {
        _runtimeReadInProgress = true;
        var request = ReadAsync();
        if (target.Managed) _managedTrayQuery = request;
        try { return await request; }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // Keep the mutation controls blocked until the owning store or Agent answers.
            return new(null);
        }
        finally
        {
            if (ReferenceEquals(_managedTrayQuery, request)) _managedTrayQuery = null;
            _runtimeReadInProgress = false;
            DispatchPendingTrayCheck();
        }

        async Task<RuntimeRefresh> ReadAsync()
        {
            var observation = await _uiBackend.ReadTrackedRuntimeAsync(target, watch.Config, token);
            if (observation?.State != RuntimeState.Quiescent || IsDeveloper || !WatchScopeMatches(watch))
                return new(observation);

            var project = _viewModel.ProjectsForProfile().FirstOrDefault(item => item.ProjectId == target.ProjectId);
            if (project is null || DisplayRuntimeTarget(project) != target)
                return new(observation);
            var context = DisplaySelectionContext(project);
            var change = RecommendationChange.Find(context.VersionPolicy, SelectedCatalogRelease(project.ProjectId), watch.Installation);
            return change is null
                ? new(observation)
                : new(observation, await ReadPreviousRecommendationRuntimeAsync(project, context, change, token, readOnly: true));
        }
    }

    private void ApplyRuntimeRefresh(LauncherUiOperationContext target, RuntimeWatch watch,
        LauncherConfig? foreground, RuntimeObservation observation, RuntimeObservation? previous)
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
                if (ApplyUiResultState(current) && (previous is null || !ApplyPreviousRuntimeBlock(previous)))
                    _presentation.Complete(_installState, showCompletion: false);
                RecordSelectedCardStatus();
                Build();
            }
            else if (watch.Installation is { } installed && _projectCardStatuses.TryGetValue(project.ProjectId, out var card) &&
                RuntimeTarget(card.Context) == target && card.State == GeneralLauncherState.RuntimeBlocked)
            {
                var state = observation.State == RuntimeState.Quiescent &&
                            (previous is null || previous.State == RuntimeState.Quiescent)
                    ? LauncherDashboardViewModel.InstallationState(installed, developer: false)
                    : GeneralLauncherState.RuntimeBlocked;
                var change = RecommendationChange.Find(card.Context.VersionPolicy, SelectedCatalogRelease(project.ProjectId), installed);
                _projectCardStatuses[project.ProjectId] = card with
                {
                    State = state,
                    Label = state == GeneralLauncherState.RuntimeBlocked
                        ? LauncherDashboardViewModel.RuntimeLabel((previous ?? observation).State)
                        : LauncherDashboardViewModel.InstallationLabel(state),
                    Action = CardAction(state, installed, change is not null && !RecommendationExplained(change)),
                    Guidance = state == GeneralLauncherState.RuntimeBlocked && previous is not null
                        ? PreviousRuntimeCardGuidance(previous) : null
                };
                if (_projectCardsView?.Items.TryGetValue(project.ProjectId, out var item) == true) UpdateProjectCard(project, item);
            }
        }
        SetTrayStatus(TrayStatus);
    }

    private void ApplyPreviousRuntimeToDependents(RuntimeWatch watch, RuntimeObservation observation)
    {
        bool IsBlockedByPrevious(LauncherUiOperationContext target) =>
            watch.BlockedRecommendations.Contains(target) &&
            (!_runtimeWatches.TryGetValue(target, out var own) || !WatchScopeMatches(own));

        if (_viewModel.GeneralState == GeneralLauncherState.RuntimeBlocked &&
            IsBlockedByPrevious(DisplayRuntimeTarget(_selectedProject)))
        {
            ApplyPreviousRuntimeBlock(observation);
            RecordSelectedCardStatus();
            Build();
        }

        foreach (var (id, card) in _projectCardStatuses.ToArray())
        {
            if (card.State != GeneralLauncherState.RuntimeBlocked || !IsBlockedByPrevious(RuntimeTarget(card.Context))) continue;
            _projectCardStatuses[id] = card with
            {
                Label = LauncherDashboardViewModel.RuntimeLabel(observation.State),
                Guidance = PreviousRuntimeCardGuidance(observation)
            };
            if (_projectCardsView?.Items.TryGetValue(id, out var item) == true)
            {
                var project = _viewModel.ProjectsForProfile().FirstOrDefault(project => project.ProjectId == id);
                if (project is not null) UpdateProjectCard(project, item);
            }
        }
    }

    private TrayProjectStatus PresentTrayRuntime(TrayProjectStatus project)
    {
        if (project.AutomaticUpdateLabel is { } automatic)
            return project with { Status = automatic };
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
