namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    internal const string AutoApplyLauncherUpdateLabel = "런처 업데이트 자동 적용";
    private bool _checkingLauncherAutoApply;
    private bool _savingLauncherAutoApply;

    internal bool CanOfferAutoApplyLauncherUpdate => OperatingSystem.IsWindows() && !_config.IsManagedDeployment &&
        _configurationError is null && LauncherUpdateStartup.CanAutoApply;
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

    private bool IsIdleForLauncherUpdate() => AutoApplyInTray && !_windowClosed && !_exitingFromTray &&
        !_trayExitPending && !_savingLauncherAutoApply && StartupCompletion.IsCompletedSuccessfully &&
        !IsPresentationVisible && _openDialogs.Count == 0 && _trayNotice is not { IsVisible: true } &&
        !_running && !_cardOperation && _trayWork is null && _trayCheck is null && !_trayCheckRequested &&
        !_runtimeReadInProgress && !_agentStatusRefreshing && !LauncherUpdateStartup.IsStaging &&
        _runtimeWatches.Values.All(watch => watch.Observation.State == RuntimeState.Quiescent);

    private async Task TryAutoApplyLauncherUpdateAsync()
    {
        if (!OperatingSystem.IsWindows() || _checkingLauncherAutoApply || !IsIdleForLauncherUpdate()) return;
        var configPath = ConfigPath;
        var token = _trayLifetime.Token;
        _checkingLauncherAutoApply = true;
        try
        {
            var pending = await Task.Run(() => LauncherUpdateStartup.VerifyAutoApplyAsync(configPath, token), token);
            if (pending is null || !IsIdleForLauncherUpdate() || !SafePath.FileSystemComparer.Equals(ConfigPath, configPath) ||
                !LauncherUpdateStartup.ScheduleAutoApply(configPath, pending)) return;
            _exitingFromTray = true;
            await _trayNoticeSave;
            if (_windowClosed) return;
            if (_releasePresentation && _presentationWindow is null) EndSession();
            else PresentationWindow.Close();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { _checkingLauncherAutoApply = false; }
    }
}
