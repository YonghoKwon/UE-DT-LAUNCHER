using Avalonia.Controls;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

internal sealed record TrayProjectStatus(string Name, string Status, bool HasUpdate = false)
{
    internal LauncherUiOperationContext? Target { get; init; }
    internal string? UnblockedStatus { get; init; }
    internal bool CheckFailed { get; init; }
}
internal sealed record LauncherTrayStatus(IReadOnlyList<TrayProjectStatus> Projects, bool ConnectionFailed = false, bool CheckFailed = false)
{
    internal bool HasUpdate => Projects.Any(project => project.HasUpdate);
    internal DateTimeOffset? LastCheckedAt { get; init; }
    internal bool Checking { get; init; }
    internal int? RetryAfterSeconds { get; init; }
    internal bool CatalogBusy { get; init; }
    internal string LastCheckLabel => LastCheckedAt is not null && CheckFailed ? "최근 확인 시도" : "최근 확인";
    internal string UpdateLabel => Checking && RetryAfterSeconds is { } seconds ? $"서버 대기 (429) · 약 {seconds}초"
        : Checking && CatalogBusy ? "서버가 잠시 바쁩니다 · 목록 다시 확인 중"
        : HasUpdate ? "새 버전 있음"
        : Checking ? "확인 중"
        : CheckFailed || ConnectionFailed ? "확인 필요"
        : LastCheckedAt is null ? "아직 확인하지 않음"
        : "새 버전 없음";
}

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource _trayLifetime = new();
    private HashSet<string> _trayHiddenProjects = new(StringComparer.OrdinalIgnoreCase);
    private Func<LauncherConfig, string, Action<LauncherProgress>, CancellationToken, Task<CatalogSnapshot>>? _trayCatalogLoader;
    private TimeProvider _trayClock = TimeProvider.System;
    private TimeSpan _trayQueryTimeout = TimeSpan.FromSeconds(30);
    private CancellationTokenSource? _trayCheck;
    private Task? _managedTrayQuery;
    private bool _trayCheckRequested;
    private long? _lastTrayCheckAt;
    private (string Environment, string Channel)? _trayTrack;
    private bool _startupStarted;
    private bool _windowClosed;
    private bool _exitingFromTray;
    private Window? _trayNotice;
    private bool _trayNoticePending;
    private Task _trayNoticeSave = Task.CompletedTask;
    internal LauncherTrayStatus TrayStatus { get; private set; } = new([]);
    internal event Action? TrayStatusChanged;
    internal bool StatusTimerRunning => _agentStatusTimer.IsEnabled;
    internal TimeSpan StatusTimerInterval => _agentStatusTimer.Interval;
    internal bool TrayCheckAvailable => !_windowClosed && !_exitingFromTray && _configurationError is null;
    internal Task TrayNoticeSaved => _trayNoticeSave;

    internal void EnableTray(Func<LauncherConfig, string, CancellationToken, Task<CatalogSnapshot>> loadCatalog,
        TimeProvider? clock = null, TimeSpan? queryTimeout = null) =>
        EnableTrayWithProgress((config, platform, _, token) => loadCatalog(config, platform, token), clock, queryTimeout);

    internal void EnableTrayWithProgress(
        Func<LauncherConfig, string, Action<LauncherProgress>, CancellationToken, Task<CatalogSnapshot>> loadCatalog,
        TimeProvider? clock = null, TimeSpan? queryTimeout = null)
    {
        _trayCatalogLoader = loadCatalog;
        _trayClock = clock ?? TimeProvider.System;
        if (queryTimeout is { } timeout) _trayQueryTimeout = timeout;
        StartStatusPolling();
    }

    private void ResetTrayStatus()
    {
        _trayCheck?.Cancel();
        _trayCheckRequested = false;
        _lastTrayCheckAt = null;
        _trayTrack = null;
        var visible = _viewModel.ProjectsForProfile().Select(project => project.ProjectId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _trayHiddenProjects = _config.Projects.Select(project => project.ProjectId).Where(id => !visible.Contains(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        SetTrayStatus(new([]));
    }

    private void ClearTrayStatusForTrackChange()
    {
        if (_trayTrack is not { } track || track == (_config.Environment, _config.Channel)) return;
        _trayTrack = null;
        _lastTrayCheckAt = null;
        _trayCheck?.Cancel();
        SetTrayStatus(new([]));
        if (!_config.IsManagedDeployment && _agentStatusTimer.IsEnabled) StartStatusPolling();
    }

    private void HideToTrayOnClose(object? sender, WindowClosingEventArgs args)
    {
        if (_exitingFromTray || _startingInTray || args.CloseReason != WindowCloseReason.WindowClosing) return;
        if (_presentation.Kind == LauncherUiOperation.Catalog) _operationCancellation?.Cancel();
        if (_trayCatalogLoader is null || (!_preferences.KeepInTray &&
            !(AutoApplyInTray && LauncherUpdateStartup.UpdatePresentation?.Ready == true)))
        {
            if (_trayWork is null && !_trayExitPending) return;
            args.Cancel = true;
            if (!_trayExitPending) Dispatcher.UIThread.Post(async () => await ExitFromTrayAsync());
            return;
        }

        // Closing dialogs completes pending confirmations with their default result.
        foreach (var dialog in _openDialogs.ToArray().Reverse())
            if (dialog != _trayNotice && dialog.IsVisible) dialog.Close();

        if (_releasePresentation)
        {
            var window = (Window)sender!;
            RememberWindowPlacement(window);
            _closeToTray = true;
            return;
        }

        args.Cancel = true;
        Hide();
        BeginTrayNotice();
    }

    private void BeginTrayNotice()
    {
        if (_trayNoticePending && !_windowClosed && !_exitingFromTray && !IsPresentationVisible)
        {
            _trayNoticePending = false;
            ShowTrayNotice();
            return;
        }
        if (!_preferences.HasSeenTrayNotice && _trayNoticeSave.IsCompleted)
            _trayNoticeSave = ClaimTrayNoticeAsync();
    }

    private void ShowTrayNotice()
    {
        const string title = "트레이로 내려갑니다";
        const string message = "런처는 계속 실행됩니다. 종료하려면 트레이 메뉴에서 종료를 누르세요.";
        var close = Identify(PrimaryButton("확인", (_, _) => _trayNotice?.Close(), 40), "tray-notice-close", "확인");
        var notice = AccessibleDialog(null, title, Txt(message, LauncherVisualTokens.FontBody, false), close);
        notice.Closed += (_, _) => _trayNotice = null;
        _trayNotice = notice;
        notice.Show();
    }

    private async Task ClaimTrayNoticeAsync()
    {
        try
        {
            var (value, claimed) = await LauncherUiPreferences.UpdateAsync(_preferencesPath, latest =>
                latest.KeepInTray ? latest with { HasSeenTrayNotice = true } : latest);
            _preferences = _preferences with { HasSeenTrayNotice = value.HasSeenTrayNotice };
            if (claimed)
            {
                _trayNoticePending = true;
                BeginTrayNotice();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppendLog("알림 영역 안내를 본 기록을 저장하지 못했습니다.", force: true);
        }
    }

    internal bool OpenFromTray()
    {
        if (_windowClosed || _exitingFromTray) return false;
        if (_config.IsManagedDeployment) _trayCheck?.Cancel();
        _trayNotice?.Close();
        var window = _releasePresentation ? _presentationWindow ?? CreatePresentation() : this;
        if (!window.IsVisible) window.Show();
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
        var opened = window.IsVisible && window.WindowState != WindowState.Minimized;
        if (opened && LauncherUpdateCheckAvailable && _appliedTrayFailure is { } failure &&
            SafePath.FileSystemComparer.Equals(failure.Path, ConfigPath))
            ShowLauncherUpdateCheck();
        return opened;
    }

    internal void ForceExitForUninstall()
    {
        if (_windowClosed || _exitingFromTray) return;
        _exitingFromTray = true;
        LauncherUpdateStartup.EndStaging();
        LauncherUpdateStartup.ReleaseSession();
        foreach (var dialog in _openDialogs.ToArray().Reverse())
            if (dialog.IsVisible) dialog.Close();
        if (_releasePresentation && _presentationWindow is null) EndSession();
        else PresentationWindow.Close();
    }

    internal async Task ExitFromTrayAsync()
    {
        if (_windowClosed || _exitingFromTray || _trayExitPending) return;
        _trayExitPending = true;
        try
        {
            if (LauncherUpdateStartup.IsDownloading && !await ShowConfirmationAsync("완전 종료 확인",
                Txt("런처 업데이트를 받는 중입니다. 종료하면 다음 실행 때 이어받습니다.", 14, false),
                "완전 종료", "계속 받기", allowHidden: true)) return;
            if (_trayWork is { } work && !await ConfirmExitDuringTrayWorkAsync(work)) return;
            _exitingFromTray = true;
            await _trayNoticeSave;
            if (_windowClosed) return;
            if (_releasePresentation && _presentationWindow is null) EndSession();
            else PresentationWindow.Close();
        }
        finally { _trayExitPending = false; }
    }

    private void StartStatusPolling()
    {
        if (!_allowAutomaticChecks || _windowClosed || _configurationError is not null ||
            (!_config.IsManagedDeployment && _trayCatalogLoader is null)) return;

        _agentStatusTimer.Stop();
        _agentStatusTimer.Interval = _config.IsManagedDeployment
            ? TimeSpan.FromSeconds(3)
            : TimeSpan.FromSeconds(Math.Max(3, AutoApplyInTray || LauncherUpdateStartup.UpdatePresentation?.Ready == true
                ? Math.Min(5, TimeUntilTrayCheck().TotalSeconds)
                : TimeUntilTrayCheck().TotalSeconds));
        _agentStatusTimer.Start();
    }

    private TimeSpan TimeUntilTrayCheck() => _lastTrayCheckAt is { } checkedAt
        ? TimeSpan.FromMinutes(_preferences.TrayCheckMinutes) - _trayClock.GetElapsedTime(checkedAt)
        : TimeSpan.Zero;

    internal async Task PollStatusAsync()
    {
        await RefreshLauncherRestartRuntimeAsync();
        if (!_config.IsManagedDeployment && !_windowClosed) StartStatusPolling();
        if (_windowClosed || _running || _agentStatusRefreshing || _runtimeReadInProgress || _trayCheck is not null) return;
        if (_config.IsManagedDeployment && !await RefreshAgentStatusAsync())
        {
            if (_windowClosed || _trayCatalogLoader is null) return;
            _lastTrayCheckAt = null;
            SetTrayStatus(TrayStatus with { ConnectionFailed = true });
            await RunTrayCheckIfReadyAsync(automatic: false);
            return;
        }
        if (TrayStatus.ConnectionFailed)
            SetTrayStatus(TrayStatus with { ConnectionFailed = false });
        await RunTrayCheckIfReadyAsync(automatic: true);
        await TryAutoApplyLauncherUpdateAsync();
    }

    internal bool IsFirstLaunchUpdateHeld => OperatingSystem.IsWindows() && _configurationError is null && CanRunWindowsFirstLaunch;

    internal Task CheckTrayUpdatesAsync()
    {
        if (!TrayCheckAvailable) return Task.CompletedTask;
        if (IsFirstLaunchUpdateHeld) LauncherUpdateStartup.SetFirstLaunchPending(true);
        LauncherUpdateStartup.BeginStaging(manual: true);
        _trayCheckRequested = true;
        return RunTrayCheckIfReadyAsync(automatic: false);
    }

    private void DispatchPendingTrayCheck()
    {
        if (_trayCheckRequested)
            Dispatcher.UIThread.Post(async () => await RunTrayCheckIfReadyAsync(automatic: false), DispatcherPriority.Background);
    }

    private async Task RunTrayCheckIfReadyAsync(bool automatic)
    {
        if (!TrayCheckAvailable || _running || _agentStatusRefreshing || _runtimeReadInProgress || _trayCheck is not null ||
            _trayCatalogLoader is not { } loadCatalog) return;
        var manual = _trayCheckRequested;
        // The legacy Agent serializes commands. Reserve automatic managed reads for the hidden window.
        if (!manual && (!automatic || !StartupCompletion.IsCompleted || TimeUntilTrayCheck() > TimeSpan.Zero ||
            (_config.IsManagedDeployment && IsPresentationVisible))) return;
        _trayCheckRequested = false;
        if (!manual) LauncherUpdateStartup.BeginStaging();
        var capturedConfig = _config;
        var context = DisplaySelectionContext();
        _trayTrack = (context.Environment, context.Channel);
        var usesDistribution = UsesDistributionServer;
        var path = ConfigPath;
        var hidden = _trayHiddenProjects;
        var projects = new List<TrayProjectStatus>();
        using var check = CancellationTokenSource.CreateLinkedTokenSource(_trayLifetime.Token);
        _trayCheck = check;
        var token = check.Token;
        _lastTrayCheckAt = _trayClock.GetTimestamp();
        var priorStatus = TrayStatus;
        SetTrayStatus(TrayStatus with { Checking = true });
        if (!_config.IsManagedDeployment) StartStatusPolling();
        try
        {
            var (catalogConfig, catalog) = await QueryTrayAsync(context.Managed, async (queryToken, honorWait) =>
            {
                var config = await RunProjectConfig(_selectedProject, context, readOnly: true, token: queryToken);
                return (config, await loadCatalog(config, context.Platform, WaitProgress(queryToken, honorWait), queryToken));
            }, token);
            token.ThrowIfCancellationRequested();
            Publish();
            if (usesDistribution || !string.IsNullOrWhiteSpace(catalogConfig.CatalogUrl))
            {
                foreach (var project in catalog.Projects.Where(project => !hidden.Contains(project.ProjectId)))
                {
                    token.ThrowIfCancellationRequested();
                    var releases = catalog.Releases.Where(release =>
                        string.Equals(release.ProjectId, project.ProjectId, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(release.Environment, context.Environment, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(release.Channel, context.Channel, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(release.Platform, context.Platform, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (releases.Count == 0) continue;
                    var recommendation = CatalogRecommendation.Find(catalog.SelectionPolicy, releases, release => release.IsLatest);
                    if (recommendation is null)
                    {
                        projects.Add(new(project.DisplayName, "실행 버전 지정 대기"));
                        Publish();
                        continue;
                    }

                    var selection = new ReleaseSelection(recommendation.ProjectId, recommendation.Environment,
                        recommendation.Channel, recommendation.Platform, recommendation.Version);
                    var target = _config.Projects.FirstOrDefault(item =>
                        string.Equals(item.ProjectId, project.ProjectId, StringComparison.OrdinalIgnoreCase))
                        ?? new ProjectUiConfig { ProjectId = project.ProjectId, InstallPath = $"apps/{project.ProjectId}" };
                    // Standalone catalogs bind by exact version rather than a versioned installation ID.
                    var read = new LauncherUiOperationContext(context.Managed, selection.ProjectId, selection.Environment,
                        selection.Channel, selection.Platform, "exact", selection.Version, usesDistribution ? selection : null);
                    projects.Add(await ReadTrayProjectAsync(target, read, project.DisplayName, recommendation, WaitProgress, token));
                    Publish();
                }
            }
            else if (HasProject)
            {
                projects.Add(await ReadTrayProjectAsync(_selectedProject, context, _selectedProject.DisplayName, null, WaitProgress, token));
                Publish();
            }
            token.ThrowIfCancellationRequested();
            if (MatchesTrayContext())
            {
                SetTrayStatus(new(projects.ToArray(), CheckFailed: projects.Any(project => project.CheckFailed))
                { LastCheckedAt = _trayClock.GetUtcNow() });
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            if (MatchesTrayContext())
            {
                _lastTrayCheckAt = null;
                _trayCheckRequested |= manual;
            }
        }
        catch (Exception error)
        {
            if (MatchesTrayContext())
                SetTrayStatus(new(projects.ToArray(), ConnectionFailed: error is AgentConnectionException, CheckFailed: true)
                { LastCheckedAt = _trayClock.GetUtcNow() });
        }
        finally
        {
            if (TrayStatus.Checking)
                SetTrayStatus(priorStatus with { ConnectionFailed = TrayStatus.ConnectionFailed });
            _trayCheck = null;
            DispatchPendingTrayCheck();
        }

        bool MatchesTrayContext() => !_windowClosed && ReferenceEquals(_config, capturedConfig) &&
            ConfigPath == path && DisplaySelectionContext() == context;

        Action<LauncherProgress> WaitProgress(CancellationToken queryToken, Func<int, bool> honorWait) => progress =>
        {
            var busy = progress.Stage == CatalogResolver.BusyWaitStage;
            var rateWait = progress.Stage == "RateLimitWait" ? progress.RetryAfterSeconds : null;
            if (!busy && !(rateWait is { } seconds && honorWait(seconds))) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_trayCheck, check) && TrayStatus.Checking &&
                    !token.IsCancellationRequested && !queryToken.IsCancellationRequested && MatchesTrayContext())
                    SetTrayStatus(TrayStatus with { RetryAfterSeconds = rateWait, CatalogBusy = busy });
            });
        };

        void Publish()
        {
            if (!token.IsCancellationRequested && MatchesTrayContext())
                SetTrayStatus(new(projects.ToArray(), CheckFailed: priorStatus.CheckFailed)
                { Checking = true, LastCheckedAt = priorStatus.LastCheckedAt });
        }
    }

    private async Task<T> QueryTrayAsync<T>(bool managed,
        Func<CancellationToken, Func<int, bool>, Task<T>> query, CancellationToken sessionToken)
    {
        sessionToken.ThrowIfCancellationRequested();
        // A disconnected client cannot cancel a v1 server command. Let the current managed read drain
        // on foreground handoff, and prevent the remainder of the scan from entering the Agent gate.
        using var deadline = new TrayQueryDeadline(_trayClock, _trayQueryTimeout);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(
            managed ? _trayLifetime.Token : sessionToken, deadline.Token);
        var request = ReadAsync();
        if (managed) _managedTrayQuery = request;
        try
        {
            var result = await request;
            limit.Token.ThrowIfCancellationRequested();
            sessionToken.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            if (managed) _managedTrayQuery = null;
        }

        async Task<T> ReadAsync()
        {
            while (true)
            {
                sessionToken.ThrowIfCancellationRequested();
                limit.Token.ThrowIfCancellationRequested();
                try { return await query(limit.Token, deadline.HonorWait); }
                catch (AgentOperationException error) when (managed && error.ErrorCode == "busy")
                {
                    // An earlier request or another client can still be draining the shared Agent gate.
                    using var retry = CancellationTokenSource.CreateLinkedTokenSource(limit.Token, sessionToken);
                    await Task.Delay(TimeSpan.FromMilliseconds(250), _trayClock, retry.Token);
                }
            }
        }
    }

    private sealed class TrayQueryDeadline : IDisposable
    {
        private readonly TimeProvider _clock;
        private readonly TimeSpan _queryTimeout;
        private readonly CancellationTokenSource _stop = new();
        private readonly object _gate = new();
        private ITimer? _timer;
        private int _generation;
        private bool _disposed;

        internal TrayQueryDeadline(TimeProvider clock, TimeSpan queryTimeout)
        {
            _clock = clock;
            _queryTimeout = queryTimeout;
            Schedule(queryTimeout);
        }

        internal CancellationToken Token => _stop.Token;

        internal bool HonorWait(int seconds)
        {
            lock (_gate)
            {
                if (_disposed || _stop.IsCancellationRequested) return false;
                Schedule(TimeSpan.FromSeconds(seconds) + _queryTimeout);
                return true;
            }
        }

        private void Schedule(TimeSpan duration)
        {
            var generation = ++_generation;
            _timer?.Dispose();
            _timer = _clock.CreateTimer(_ =>
            {
                lock (_gate)
                    if (!_disposed && generation == _generation) _stop.Cancel();
            }, null, duration, Timeout.InfiniteTimeSpan);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _timer?.Dispose();
                _stop.Dispose();
            }
        }
    }

    private async Task WaitForManagedTrayQueryAsync(CancellationToken token)
    {
        if (_managedTrayQuery is not { } request) return;
        try { await request.WaitAsync(token); }
        catch (Exception) when (!token.IsCancellationRequested) { /* The tray owns this query's error. */ }
    }

    private async Task<TrayProjectStatus> ReadTrayProjectAsync(ProjectUiConfig project, LauncherUiOperationContext context,
        string name, CatalogReleaseOption? recommendation,
        Func<CancellationToken, Func<int, bool>, Action<LauncherProgress>> waitProgress, CancellationToken token)
    {
        try
        {
            var result = await QueryTrayAsync(context.Managed, async (queryToken, honorWait) =>
            {
                var config = await RunProjectConfig(project, context, readOnly: true, token: queryToken);
                return await _uiBackend.CheckAsync(context, config, waitProgress(queryToken, honorWait), queryToken);
            }, token);
            context.Validate(result);
            var status = result.Status;
            if (recommendation is not null &&
                !string.Equals(status.AvailableVersion, recommendation.Version, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The checked version is not the requested recommendation.");
            var change = RecommendationChange.Find("latest", recommendation, status);
            if (!IsDeveloper && change is not null && result.Runtime?.State == RuntimeState.Quiescent)
            {
                var prior = await QueryTrayAsync(context.Managed, (queryToken, honorWait) =>
                    ReadPreviousRecommendationRuntimeAsync(project, context, change, queryToken, readOnly: true,
                        progress: waitProgress(queryToken, honorWait)), token);
                TrackPreviousRuntime(prior.Target, prior.Config ?? _config, prior.Observation, context);
            }
            TrackRuntime(context, result);
            var previous = status.PreviousInstallation?.Release;
            var previousMatchesTrack = previous is not null &&
                string.Equals(previous.ProjectId, context.ProjectId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(previous.Environment, context.Environment, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(previous.Channel, context.Channel, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(previous.Platform, context.Platform, StringComparison.OrdinalIgnoreCase);
            var installed = status.IsInstalled ? status.InstalledVersion : previousMatchesTrack ? previous!.Version : null;
            var hasUpdate = installed is not null && status.AvailableVersion is { } available &&
                !string.Equals(installed, available, StringComparison.OrdinalIgnoreCase);
            var label = change is not null
                ? "권장 버전 변경"
                : hasUpdate ? "업데이트 있음"
                : !status.IsInstalled ? "설치 필요"
                : status.UpdateRequired ? "확인 필요" : "최신 상태";
            return new(name, label, hasUpdate) { Target = RuntimeTarget(context, status.AvailableVersion) };
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return new(name, "확인 필요") { CheckFailed = true };
        }
    }

    private void SetTrayStatus(LauncherTrayStatus status)
    {
        status = status with { Projects = status.Projects.Select(PresentTrayRuntime).ToArray() };
        if (status.ConnectionFailed == TrayStatus.ConnectionFailed && status.CheckFailed == TrayStatus.CheckFailed &&
            status.LastCheckedAt == TrayStatus.LastCheckedAt && status.Checking == TrayStatus.Checking &&
            status.RetryAfterSeconds == TrayStatus.RetryAfterSeconds && status.CatalogBusy == TrayStatus.CatalogBusy &&
            status.Projects.SequenceEqual(TrayStatus.Projects))
            return;
        TrayStatus = status;
        TrayStatusChanged?.Invoke();
    }

    private (CheckBox Keep, ComboBox Interval, CheckBox AutoApply) TrayPreferenceControls()
    {
        const string keepLabel = "창을 닫으면 알림 영역에 남기기";
        var keep = Identify(new CheckBox
        {
            Content = keepLabel, IsChecked = _preferences.KeepInTray, Foreground = Fg(),
            FontSize = LauncherVisualTokens.FontBody * _preferences.TextScale
        }, "keep-in-tray", keepLabel);
        var interval = Identify(new ComboBox
        {
            ItemsSource = LauncherUiPreferences.TrayCheckIntervals.Select(minutes => $"{minutes}분").ToArray(),
            SelectedIndex = Array.IndexOf(LauncherUiPreferences.TrayCheckIntervals, _preferences.TrayCheckMinutes),
            MinHeight = 40, FontSize = LauncherVisualTokens.FontBody * _preferences.TextScale
        }, "tray-check-interval", "새 버전 자동 확인 주기");
        var autoApply = Identify(new CheckBox
        {
            Content = AutoApplyLauncherUpdateLabel, IsChecked = _preferences.AutoApplyLauncherUpdate,
            IsVisible = CanOfferAutoApplyLauncherUpdate, Foreground = Fg(), FontSize = LauncherVisualTokens.FontBody * _preferences.TextScale
        }, "auto-apply-launcher-update", AutoApplyLauncherUpdateLabel);
        return (keep, interval, autoApply);
    }
}
