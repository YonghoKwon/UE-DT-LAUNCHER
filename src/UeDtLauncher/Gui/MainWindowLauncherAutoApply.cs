using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    internal const string AutoApplyLauncherUpdateLabel = "런처 업데이트 자동 적용";
    private bool _checkingLauncherAutoApply;
    private bool _savingLauncherAutoApply;
    private bool _launcherRuntimeBlocked = true;
    private bool _launcherInstallationBlocked;
    private string? _launcherRestartFeedback;
    private TextBlock? _launcherUpdateStatus;
    private TextBlock? _launcherUpdateBlockReason;
    private ProgressBar? _launcherUpdateProgress;
    private Button? _launcherUpdateRestart;
    private Control? _launcherUpdatePanel;
    internal const string RestartLauncherLabel = "다시 시작해서 업데이트";
    internal const string RestartRuntimeBlocked = "3D 앱을 닫으면 업데이트할 수 있습니다";
    internal const string RestartWorkBlocked = "3D 앱 설치 또는 업데이트가 끝나면 다시 시작할 수 있습니다";

    internal bool CanOfferAutoApplyLauncherUpdate => OperatingSystem.IsWindows() && !_config.IsManagedDeployment &&
        _configurationError is null && LauncherUpdateStartup.CanRestartFor(ConfigPath);
    internal bool AutoApplyLauncherUpdateEnabled => _preferences.AutoApplyLauncherUpdate;
    private bool AutoApplyInTray => CanOfferAutoApplyLauncherUpdate && AutoApplyLauncherUpdateEnabled;

    internal async Task ToggleAutoApplyLauncherUpdateAsync()
    {
        if (!CanOfferAutoApplyLauncherUpdate || _savingLauncherAutoApply) return;
        _savingLauncherAutoApply = true;
        try
        {
            var enabled = !_preferences.AutoApplyLauncherUpdate;
            var (value, _) = await LauncherUiPreferences.UpdateAsync(_preferencesPath,
                latest => latest with { AutoApplyLauncherUpdate = enabled });
            _preferences = value with { HasSeenTrayNotice = value.HasSeenTrayNotice || _preferences.HasSeenTrayNotice };
            if (_agentStatusTimer.IsEnabled) StartStatusPolling();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppendLog("런처 업데이트 자동 적용 설정을 저장하지 못했습니다.", true);
        }
        finally { _savingLauncherAutoApply = false; }
    }

    private bool HasLauncherRestartWork => _running || _cardOperation || _trayWork is not null;

    private bool CanRestartLauncher() => CanOfferAutoApplyLauncherUpdate && !_windowClosed && !_exitingFromTray &&
        !_trayExitPending && !_savingLauncherAutoApply && StartupCompletion.IsCompletedSuccessfully &&
        _openDialogs.Count == 0 && _trayNotice is not { IsVisible: true } &&
        !HasLauncherRestartWork && _trayCheck is null && !_trayCheckRequested &&
        !_runtimeReadInProgress && !_agentStatusRefreshing && !LauncherUpdateStartup.IsStaging &&
        _runtimeWatches.Values.All(watch => watch.Observation.State == RuntimeState.Quiescent);

    private bool CanRequestLauncherRestart(bool openWindow) => CanRestartLauncher() &&
        (openWindow ? IsPresentationVisible : AutoApplyInTray && !IsPresentationVisible);

    private Task TryAutoApplyLauncherUpdateAsync() => TryRestartLauncherAsync(openWindow: false);

    private async Task TryRestartLauncherAsync(bool openWindow)
    {
        if (!OperatingSystem.IsWindows() || _checkingLauncherAutoApply) return;
        if (!CanRequestLauncherRestart(openWindow))
        {
            if (openWindow)
            {
                _launcherRestartFeedback = "진행 중인 확인이나 작업을 마친 뒤 다시 시도하세요.";
                RenderLauncherUpdate();
            }
            return;
        }
        var configPath = ConfigPath;
        var token = _trayLifetime.Token;
        _checkingLauncherAutoApply = true;
        _launcherRestartFeedback = null;
        RenderLauncherUpdate();
        try
        {
            var pending = await Task.Run(() => LauncherUpdateStartup.VerifyAutoApplyAsync(configPath, token, openWindow), token);
            if (pending is null || !CanRequestLauncherRestart(openWindow) ||
                !SafePath.FileSystemComparer.Equals(ConfigPath, configPath) ||
                !LauncherUpdateStartup.ScheduleAutoApply(configPath, pending, openWindow))
            {
                if (openWindow && !_windowClosed)
                {
                    _launcherRestartFeedback = "다시 시작하지 못했습니다. 작업이 끝나면 다시 시도하거나 등록 바로가기로 런처를 여세요.";
                    await RefreshLauncherRestartRuntimeAsync();
                }
                return;
            }
            _exitingFromTray = true;
            await _trayNoticeSave;
            if (_windowClosed) return;
            if (_releasePresentation && _presentationWindow is null) EndSession();
            else PresentationWindow.Close();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            _checkingLauncherAutoApply = false;
            RenderLauncherUpdate();
        }
    }

    internal async Task RefreshLauncherRestartRuntimeAsync()
    {
        if (_windowClosed || !CanOfferAutoApplyLauncherUpdate ||
            LauncherUpdateStartup.UpdatePresentation?.Ready != true) return;
        var path = ConfigPath;
        var state = await Task.Run(() => LauncherUpdateStartup.ObserveLauncherRestart(path));
        if (_windowClosed || !SafePath.FileSystemComparer.Equals(path, ConfigPath)) return;
        _launcherRuntimeBlocked = !state.RuntimeClear;
        _launcherInstallationBlocked = state.InstallationWork;
        RenderLauncherUpdate();
    }

    internal void OnLauncherUpdateStatusChanged()
    {
        if (LauncherUpdateStartup.UpdatePresentation?.Ready != true || _windowClosed) return;
        StartStatusPolling();
        _ = RefreshLauncherRestartRuntimeAsync();
    }

    private Control CreateLauncherUpdatePanel()
    {
        _launcherUpdateStatus = Identify(Txt("", 14, true), "launcher-self-update-status", "런처 업데이트 상태");
        _launcherUpdateProgress = Identify(new ProgressBar { Maximum = 100 },
            "launcher-self-update-progress", "런처 업데이트 진행률");
        _launcherUpdateRestart = Identify(PrimaryButton(RestartLauncherLabel,
            async (_, _) => await TryRestartLauncherAsync(openWindow: true), 40), "restart-launcher-update", RestartLauncherLabel);
        _launcherUpdateRestart.HorizontalAlignment = HorizontalAlignment.Left;
        _launcherUpdateBlockReason = Txt("", 13, false);
        _launcherUpdatePanel = Card(new StackPanel
        {
            Spacing = 8,
            Children = { _launcherUpdateStatus, _launcherUpdateProgress, _launcherUpdateRestart, _launcherUpdateBlockReason }
        });
        RenderLauncherUpdate();
        return _launcherUpdatePanel;
    }

    internal void RenderLauncherUpdate() => RenderLauncherUpdate(
        CanOfferAutoApplyLauncherUpdate ? LauncherUpdateStartup.UpdatePresentation : null,
        _launcherRuntimeBlocked || _runtimeWatches.Values.Any(watch => watch.Observation.State != RuntimeState.Quiescent),
        HasLauncherRestartWork || _launcherInstallationBlocked);

    internal void RenderLauncherUpdate(LauncherUpdateStartup.StageNotice? status, bool runtime, bool work)
    {
        if (_launcherUpdatePanel is null) return;
        _launcherUpdatePanel.IsVisible = status is not null;
        if (status is null) return;
        _launcherUpdateStatus!.Text = status.Text;
        _launcherUpdateProgress!.IsVisible = status.Downloading || status.Verifying;
        _launcherUpdateProgress.IsIndeterminate = status.Percent is null;
        _launcherUpdateProgress.Value = status.Percent ?? 0;
        _launcherUpdateRestart!.IsVisible = status.Ready;
        _launcherUpdateRestart.IsEnabled = status.Ready && !work && !runtime && !_checkingLauncherAutoApply &&
            !_exitingFromTray && !_trayExitPending;
        if (_launcherUpdateRestart.Content is TextBlock restartLabel)
            restartLabel.Foreground = _launcherUpdateRestart.IsEnabled ? Brushes.White : Fg();
        _launcherUpdateBlockReason!.Text = work ? RestartWorkBlocked : runtime ? RestartRuntimeBlocked : _launcherRestartFeedback;
        _launcherUpdateBlockReason.IsVisible = status.Ready && !string.IsNullOrEmpty(_launcherUpdateBlockReason.Text);
    }

    private void ReleaseLauncherUpdatePanel()
    {
        _launcherUpdatePanel = null;
        _launcherUpdateStatus = _launcherUpdateBlockReason = null;
        _launcherUpdateProgress = null;
        _launcherUpdateRestart = null;
    }
}
