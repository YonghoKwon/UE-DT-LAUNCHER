using Avalonia.Controls;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private const string AutoUpdateProgramsLabel = "설치된 프로그램 자동 업데이트";
    private sealed record InstalledProgramUpdate(string Name, ReleaseSelection Recommendation, LauncherConfig Config);
    private readonly Dictionary<ReleaseSelection, AutomaticUpdateStatus> _stoppedAutomaticUpdates = new();

    private bool CanOfferAutomaticProgramUpdates => OperatingSystem.IsWindows() && !_config.IsManagedDeployment &&
        UsesDistributionServer && _configurationError is null;
    private bool AutomaticProgramUpdatesEnabled => CanOfferAutomaticProgramUpdates && _preferences.AutoUpdateInstalledPrograms;

    private CheckBox AutoUpdateInstalledProgramsControl() => Identify(new CheckBox
    {
        Content = AutoUpdateProgramsLabel, IsChecked = _preferences.AutoUpdateInstalledPrograms,
        IsVisible = CanOfferAutomaticProgramUpdates, Foreground = Fg(),
        FontSize = LauncherVisualTokens.FontBody * _preferences.TextScale
    }, "auto-update-installed-programs", AutoUpdateProgramsLabel);

    private bool CanStartInstalledProgramUpdate() => AutomaticProgramUpdatesEnabled &&
        !_windowClosed && !_exitingFromTray && !_trayExitPending && StartupCompletion.IsCompletedSuccessfully &&
        _openDialogs.Count == 0 && _trayNotice is not { IsVisible: true } && !_running && !_cardOperation &&
        _trayWork is null && _trayCheck is null && !_trayCheckRequested && !_runtimeReadInProgress &&
        !_agentStatusRefreshing && !_readOnlyRecoveryFollowUp;

    private async Task<TrayProjectStatus?> FindInstalledProgramUpdateAsync(LauncherConfig catalogConfig, string name,
        LauncherUiOperationContext context, List<InstalledProgramUpdate> updates, CancellationToken token)
    {
        if (context.Selection is not { } selection) return null;
        var config = catalogConfig.CopyForSimpleWork();
        bool installed;
        try
        {
            config.ProjectId = context.ProjectId;
            context.Pin(config);
            installed = await Task.Run(() =>
            {
                VersionedReleasePaths.Bind(config, selection);
                return LauncherEngine.HasAutomaticUpdateSource(config);
            }, token);
        }
        catch (Exception error) when (LauncherEngine.IsAutomaticUpdateFailure(error))
        {
            return new(name, "설치 확인 필요") { CheckFailed = true };
        }
        if (!installed) return null;
        var label = _stoppedAutomaticUpdates.TryGetValue(selection, out var stopped) ? AutomaticUpdateLabel(stopped) : null;
        if (label is null) updates.Add(new(name, selection, config));
        return new(name, "업데이트 있음", HasUpdate: true)
        {
            Target = context, AutomaticUpdateLabel = label
        };
    }

    private async Task RunInstalledProgramUpdatesAsync(List<InstalledProgramUpdate> updates)
    {
        var registration = _config;
        var scope = DisplaySelectionContext();
        var changed = false;
        string? notice = null;
        foreach (var update in updates)
        {
            if (!ReferenceEquals(registration, _config) || scope != DisplaySelectionContext() ||
                !CanStartInstalledProgramUpdate()) break;

            var previousState = _viewModel.GeneralState;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_trayLifetime.Token);
            var token = cancellation.Token;
            _running = true;
            try
            {
                BeginOperation(LauncherUiOperation.Update);
                _presentation.Retry = null;
                BeginTrayWork(showInstall: true, automaticProject: update.Name);
                StartCancellableUiOperation(cancellation);
                var progress = CreateUiProgress();
                AutomaticUpdateStatus status;
                try
                {
                    status = await Task.Run(async () =>
                    {
                        using var engine = new LauncherEngine(update.Config.CopyForSimpleWork(), progress, _fileLogger,
                            echoToConsole: false, httpClient: null, deferHttpClient: true);
                        return await engine.RunAutomaticUpdateAsync(update.Recommendation,
                            () => LauncherUiPreferences.Load(_preferencesPath).AutoUpdateInstalledPrograms, token);
                    }, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { status = AutomaticUpdateStatus.Cancelled; }
                catch (Exception error) when (LauncherEngine.IsAutomaticUpdateFailure(error))
                { status = AutomaticUpdateStatus.Stopped; }

                var updated = status is AutomaticUpdateStatus.Updated or AutomaticUpdateStatus.Current;
                changed |= updated;
                if (status is AutomaticUpdateStatus.Stopped or AutomaticUpdateStatus.Cancelled)
                    _stoppedAutomaticUpdates[update.Recommendation] = status;
                var label = AutomaticUpdateLabel(status);
                SetTrayStatus(TrayStatus with
                {
                    Projects = TrayStatus.Projects.Select(project => project.Target?.Selection == update.Recommendation
                        ? project with { AutomaticUpdateLabel = label, HasUpdate = !updated && status != AutomaticUpdateStatus.NotInstalled }
                        : project).ToArray()
                });
                RecordTrayWorkResult(status switch
                {
                    AutomaticUpdateStatus.Updated => TrayWorkResult.Completed,
                    AutomaticUpdateStatus.Cancelled => TrayWorkResult.Cancelled,
                    _ => TrayWorkResult.None
                });
                if (label is not null)
                {
                    notice = $"{update.Name} · {label}";
                    _projectListNotice = notice;
                    _presentation.Complete(notice, showCompletion: false);
                }
                if (token.IsCancellationRequested || status == AutomaticUpdateStatus.Cancelled) break;
            }
            finally
            {
                _viewModel.GeneralState = previousState;
                FinishUiOperation();
            }
        }
        if (changed && !_windowClosed && !_trayExitPending && !_exitingFromTray && HasProject)
        {
            await RefreshAuthorizedSelectionAsync(suppressDialog: true);
            if (notice is not null) _projectListNotice = notice;
            Build();
        }
    }

    private static string? AutomaticUpdateLabel(AutomaticUpdateStatus status) => status switch
    {
        AutomaticUpdateStatus.Updated => "자동 업데이트 완료",
        AutomaticUpdateStatus.Current => "최신 상태",
        AutomaticUpdateStatus.Running => "자동 업데이트 보류 · 실행 중",
        AutomaticUpdateStatus.RuntimeUnknown => "자동 업데이트 보류 · 실행 상태 확인 필요",
        AutomaticUpdateStatus.Transition => "자동 업데이트 보류 · 다른 작업 진행 중",
        AutomaticUpdateStatus.InstallationChanged => "자동 업데이트 보류 · 설치 확인 필요",
        AutomaticUpdateStatus.RecommendationChanged => "자동 업데이트 보류 · 권장판 변경",
        AutomaticUpdateStatus.UserFiles => "자동 업데이트 보류 · 별도 파일 확인 필요",
        AutomaticUpdateStatus.Service => "자동 업데이트 보류 · 서비스 확인 필요",
        AutomaticUpdateStatus.RetryPending => "자동 업데이트 실패 · 다음 점검 때 다시 시도",
        AutomaticUpdateStatus.Stopped => "자동 업데이트 중지 · 수동 확인 필요",
        AutomaticUpdateStatus.Cancelled => "자동 업데이트 취소",
        _ => null
    };
}
