using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    internal static string LauncherDisplayVersion => "v" + LauncherBuildInfo.Version.Split('+', 2)[0].Split('-', 2)[0];
    private string? _serviceVersion;
    private DateTimeOffset? _lastServiceCheck;
    private event Action? _settingsConnectionChanged;

    private Window ShowGeneralSettings()
    {
        var openedWith = _preferences;
        var connection = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
        void ShowConnection()
        {
            connection.Children.Clear();
            connection.Children.Add(KeyValue("연결", _agentState));
            if (_lastServiceCheck is { } checkedAt)
                connection.Children.Add(KeyValue("마지막 연결 확인", checkedAt.ToString("HH:mm")));
            if (_serviceVersion is { } version)
                connection.Children.Add(KeyValue("업데이트 서비스 버전", version));
        }
        ShowConnection();

        var general = SettingsPanel(DialogCard(connection));
        var (keepInTray, trayInterval, autoApply) = TrayPreferenceControls();
        var traySettings = SettingsPanel(keepInTray,
            Txt("새 버전 자동 확인 주기", LauncherVisualTokens.FontBody, true), trayInterval, autoApply);
        if (IsFirstLaunchUpdateHeld)
            traySettings.Children.Add(Identify(Muted(
                "처음 설정의 업데이트 확인을 마치면 런처 업데이트 자동 적용을 설정할 수 있습니다.",
                LauncherVisualTokens.FontCaption), "auto-apply-first-launch-pending", "런처 업데이트 자동 적용 보류 안내"));
        if (LauncherRecoveryPanel(ConfigPath) is { } recovery) general.Children.Add(DialogCard(recovery));
        general.Children.Add(DialogCard(traySettings));
        Window? dialog = null;
        var feedback = CopyFeedback("settings-feedback");
        if (InstalledAppsSettings(() => dialog!) is { } installedApps) general.Children.Add(installedApps);
        if (InstallLocationSettings(() => dialog!) is { } location) general.Children.Add(DialogCard(location));
        if (PortableUninstallSettings(() => dialog!) is { } uninstallSection) general.Children.Add(uninstallSection);
        var supportId = _presentation.SupportId;
        var supportTime = supportId is null ? (DateTimeOffset?)null : _errorTime;
        var info = SettingsPanel(DialogCard(SettingsPanel(
            Identify(Txt(LauncherSubtitle, LauncherVisualTokens.FontBody, true), "launcher-info-subtitle", LauncherSubtitle),
            KeyValue("런처 버전", LauncherDisplayVersion),
            KeyValue(DeviceNameLabel, Environment.MachineName),
            KeyValue("지원 ID", LauncherUiError.IsSupportTag(supportId) ? supportId! : "없음"))));
        var updateStatus = Identify(Muted("", LauncherVisualTokens.FontCaption), "launcher-update-status", "런처 업데이트 상태");
        var updateFolders = UpdateFoldersButton(() => dialog);
        void ShowLauncherUpdate()
        {
            updateStatus.Text = LauncherUpdateStartup.Notice();
            updateStatus.IsVisible = updateStatus.Text is not null;
            updateFolders.IsVisible = LauncherUpdateStartup.FolderFailures.Length != 0;
        }
        void QueueLauncherUpdate() => Avalonia.Threading.Dispatcher.UIThread.Post(ShowLauncherUpdate);
        ShowLauncherUpdate();
        info.Children.Add(updateStatus);
        info.Children.Add(updateFolders);
        if (LauncherUpdateDiagnosticButton(() => dialog, feedback) is { } doctor) info.Children.Add(doctor);
        info.Children.Add(EnterpriseButton("지원 정보 복사", "settings-copy-support-info", async (_, _) =>
        {
            await CopySupportTextAsync(dialog!.Clipboard, feedback, SupportInfo(supportId, supportTime ?? DateTimeOffset.Now), "지원 정보를");
        }, tracked: false));
        if (LauncherUiError.IsSupportTag(supportId))
            info.Children.Add(EnterpriseButton("지원 ID 복사", "copy-support-id", async (_, _) =>
            {
                await CopySupportTextAsync(dialog!.Clipboard, feedback, supportId!, "지원 ID를");
            }, tracked: false));

        var scale = Identify(new ComboBox
        {
            ItemsSource = new[] { "100%", "125%", "150%", "200%" },
            SelectedIndex = Array.IndexOf(LauncherUiPreferences.SupportedScales, _preferences.TextScale),
            MinHeight = 40,
            FontSize = LauncherVisualTokens.FontBody * _preferences.TextScale
        }, "text-scale", "글자 크기");
        var contrast = Identify(new CheckBox
        {
            Content = "앱 고대비 사용",
            IsChecked = _preferences.HighContrast,
            Foreground = Fg(),
            FontSize = LauncherVisualTokens.FontBody * _preferences.TextScale
        }, "high-contrast", "앱 고대비 사용");
        var display = SettingsPanel(DialogCard(SettingsPanel(
            Txt("글자 크기", LauncherVisualTokens.FontBody, true), scale, contrast,
            Muted("운영체제에서 고대비를 요청하면 앱 설정과 관계없이 고대비로 표시합니다.", LauncherVisualTokens.FontCaption))),
            EnterpriseButton("처음 안내 다시 보기", "settings-first-run-guide", (_, _) => ShowFirstRunGuide(dialog!), tracked: false));

        var readiness = EnterpriseButton("연결·준비 상태 점검", "settings-readiness", (_, _) =>
        {
            dialog!.Close();
            ShowReadinessDialog();
        }, tracked: false);
        var logFolder = LogFolderButton("settings-log-folder", () => _configurationError is null ? UserLogDirectory() : null, feedback);
        var reload = EnterpriseButton("설정 다시 읽기", "settings-reload", async (sender, _) =>
        {
            var button = (Button)sender!;
            button.IsEnabled = false;
            try
            {
                var path = ConfigPath;
                var result = await Task.Run(() => ReadDisplayConfig(path));
                if (!dialog!.IsVisible || _running) return;
                dialog.Close();
                await ReloadDisplayConfigurationAsync(result);
            }
            finally { button.IsEnabled = true; }
        }, tracked: false);
        reload.IsEnabled = !_running;
        var troubleshooting = SettingsPanel(readiness, logFolder, reload);
        if (OperatingSystem.IsWindows())
        {
            var cleanLogs = EnterpriseButton("로그 파일 정리", "settings-log-cleanup",
                async (_, _) => await ShowLogCleanupAsync(dialog!), tracked: false, icon: LauncherIconKind.Log);
            cleanLogs.IsEnabled = LogCleanupAvailable;
            troubleshooting.Children.Add(cleanLogs);
        }
        foreach (var (label, id, backups) in new[]
        {
            ("임시 파일 정리", "cache-clear", false),
            ("백업 정리", "backup-cleanup", true)
        })
        {
            var clean = EnterpriseButton(label, id, async (_, _) =>
            {
                if (!CanCleanFromSettings) return;
                dialog!.Close();
                await RunMaintenanceAsync(backups);
            }, tracked: false);
            clean.IsEnabled = CanCleanFromSettings;
            troubleshooting.Children.Add(clean);
        }
        if (_config.IsManagedDeployment)
            troubleshooting.Children.Add(Muted("임시 파일과 백업 정리는 관리자에게 문의해 주세요.", LauncherVisualTokens.FontCaption));

        var tabs = Identify(new TabControl
        {
            ItemsSource = new[]
            {
                SettingsTab("일반", "general", general),
                SettingsTab("정보", "info", info),
                SettingsTab("화면", "display", display),
                SettingsTab("문제 해결", "troubleshooting", troubleshooting)
            },
            SelectedIndex = 0
        }, "settings-tabs", "설정 탭");
        var close = Identify(SecondaryButton("닫기", (_, _) => dialog!.Close(), 40), "dialog-cancel", "닫기");
        var export = EnterpriseButton("지원 로그 ZIP 저장", "settings-export", async (sender, _) =>
        {
            var button = (Button)sender!;
            button.IsEnabled = false;
            try
            {
                feedback.Text = await ExportLogsZipAsync()
                    ? "지원 로그 ZIP을 저장했습니다."
                    : "지원 로그 ZIP을 저장할 수 없습니다.";
            }
            finally { button.IsEnabled = true; }
        }, tracked: false);
        var saving = false;
        var apply = Identify(PrimaryButton("변경사항 저장", async (sender, _) =>
        {
            var button = (Button)sender!;
            saving = true;
            button.IsEnabled = tabs.IsEnabled = close.IsEnabled = export.IsEnabled = false;
            try
            {
                await SaveDisplayPreferencesAsync(openedWith, Math.Max(0, scale.SelectedIndex), contrast.IsChecked == true,
                    keepInTray.IsChecked == true, LauncherUiPreferences.TrayCheckIntervals[Math.Max(0, trayInterval.SelectedIndex)],
                    autoApply.IsVisible ? autoApply.IsChecked == true : null);
                saving = false;
                dialog!.Close();
                Build();
                RefreshOpenDialogs();
                RecordDisplayDiagnostic();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException)
            { feedback.Text = "설정을 저장할 수 없습니다. 저장 공간과 접근 권한을 확인해 주세요."; }
            finally { saving = false; button.IsEnabled = tabs.IsEnabled = close.IsEnabled = export.IsEnabled = true; }
        }, 40), "dialog-confirm", "변경사항 저장");
        void UpdateSaveButton()
        {
            apply.IsVisible = scale.SelectedIndex != Array.IndexOf(LauncherUiPreferences.SupportedScales, openedWith.TextScale) ||
                contrast.IsChecked != openedWith.HighContrast || keepInTray.IsChecked != openedWith.KeepInTray ||
                autoApply.IsVisible && (autoApply.IsChecked == true) != openedWith.AutoApplyLauncherUpdate ||
                trayInterval.SelectedIndex != Array.IndexOf(LauncherUiPreferences.TrayCheckIntervals, openedWith.TrayCheckMinutes);
        }
        scale.SelectionChanged += (_, _) => UpdateSaveButton();
        trayInterval.SelectionChanged += (_, _) => UpdateSaveButton();
        contrast.IsCheckedChanged += (_, _) => UpdateSaveButton();
        keepInTray.IsCheckedChanged += (_, _) => UpdateSaveButton();
        autoApply.IsCheckedChanged += (_, _) => UpdateSaveButton();
        UpdateSaveButton();
        tabs.SelectionChanged += (_, args) =>
        {
            if (args.Source == tabs)
            {
                feedback.Text = "";
                RefreshOpenDialogs();
            }
        };

        dialog = AccessibleDialog(PresentationWindow, "설정", tabs, feedback, close, export, apply);
        dialog.Closing += (_, args) => args.Cancel = saving;
        _settingsConnectionChanged += ShowConnection;
        dialog.Closed += (_, _) => _settingsConnectionChanged -= ShowConnection;
        LauncherUpdateStartup.StatusChanged += QueueLauncherUpdate;
        dialog.Closed += (_, _) => LauncherUpdateStartup.StatusChanged -= QueueLauncherUpdate;
        _ = dialog.ShowDialog(PresentationWindow);
        return dialog;
    }

    private Button LogFolderButton(string id, Func<string?> location, TextBlock feedback) =>
        EnterpriseButton("로그 폴더 열기", id, async (_, _) =>
        {
            try
            {
                var path = location();
                var opened = path is not null && await Task.Run(() =>
                {
                    if (!Directory.Exists(path)) return false;
                    using var folder = Process.Start(new ProcessStartInfo
                    {
                        FileName = PortableMaintenance.ExistingFolder(path), UseShellExecute = true
                    });
                    return true;
                });
                feedback.Text = opened ? "로그 폴더를 열었습니다." : "아직 저장된 로그 폴더가 없습니다.";
            }
            catch { feedback.Text = "로그 폴더를 열 수 없습니다."; }
        }, tracked: false);

    private Button? LauncherUpdateDiagnosticButton(Func<Window?> dialog, TextBlock feedback)
    {
        if (LauncherUpdateStartup.DiagnosticCommand() is not { } command) return null;
        return EnterpriseButton("업데이트 진단 명령 복사", "settings-copy-update-doctor",
            async (_, _) => await CopySupportTextAsync(dialog()?.Clipboard, feedback, command, "업데이트 진단 명령을"),
            tracked: false);
    }

    private Control? PortableUninstallSettings(Func<Window> owner)
    {
        if (!OperatingSystem.IsWindows() || _config.IsManagedDeployment ||
            LauncherUpdateStartup.IsManagedRoot(LauncherUpdateStartup.BaseDirectory))
            return null;
        var feedback = Muted("", LauncherVisualTokens.FontCaption);
        feedback.IsVisible = false;
        Button? button = null;
        button = EnterpriseButton("런처 제거...", "settings-uninstall", async (_, _) =>
        {
            if (!OperatingSystem.IsWindows() || button is null) return;
            var dialog = await OpenPortableUninstallDialogAsync(
                owner(), button, feedback, ConfigPath, Environment.ProcessPath, _preferences,
                () => _running ? "설치 또는 업데이트 작업이 진행 중입니다. 작업이 끝난 뒤 다시 확인하세요." : null,
                () =>
                {
                    if (owner().IsVisible) owner().Close();
                    ForceExitForUninstall();
                },
                isHostClosed: () => _windowClosed || _exitingFromTray);
            if (dialog is not null && owner().IsVisible) _ = dialog.ShowDialog(owner());
        }, tracked: false);
        var card = DialogCard(SettingsPanel(
            Txt("런처 제거", LauncherVisualTokens.FontBody, true),
            Muted($"이 {LauncherDeviceNames.Client}에 등록된 런처와 관련 파일을 제거합니다. 3D 앱과 확인·지원 로그는 기본으로 남깁니다.", LauncherVisualTokens.FontCaption),
            button,
            feedback));
        card.Margin = new Thickness(0, LauncherVisualTokens.SpaceXl, 0, 0);
        return card;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static async Task<Window?> OpenPortableUninstallDialogAsync(
        Window owner, Button triggerButton, TextBlock feedback,
        string configPath, string? running, LauncherUiPreferences preferences,
        Func<string?> extraBlockProvider, Action onHandedOff,
        Func<bool>? isHostClosed = null,
        Func<string?, string>? resolveExecutable = null,
        Func<UninstallOptions, CancellationToken, UninstallPlanSnapshot>? readerOverride = null,
        Func<UninstallPlan, CancellationToken, PortableUninstall.UninstallOutcome>? executorOverride = null,
        Func<Window, UninstallPlan, UninstallSummary, LauncherUiPreferences, Task<bool>>? confirmOverride = null,
        WindowsUninstallAccount? windowsAccount = null)
    {
        if (!triggerButton.IsEnabled) return null;
        triggerButton.IsEnabled = false;
        feedback.Text = "설치 정보를 확인하는 중입니다...";
        feedback.IsVisible = true;
        try
        {
            var resolver = resolveExecutable ?? (path => path is null
                ? Path.Combine(LauncherUpdateStartup.BaseDirectory,
                    LauncherBuildInfo.Edition == LauncherEdition.Developer ? "UeDtLauncher.Developer.exe" : "UeDtLauncher.exe")
                : LauncherSlotPaths.BootstrapExecutable(path));
            var executable = await Task.Run(() => resolver(running));
            if (!owner.IsVisible || isHostClosed?.Invoke() == true) return null;
            feedback.Text = "";
            feedback.IsVisible = false;
            return CreateSettingsUninstallDialog(
                configPath, executable, running, preferences,
                extraBlockProvider, onHandedOff,
                readerOverride: readerOverride,
                executorOverride: executorOverride,
                confirmOverride: confirmOverride,
                windowsAccount: windowsAccount);
        }
        catch (Exception error)
        {
            if (owner.IsVisible && isHostClosed?.Invoke() != true)
            {
                feedback.Text = "설치 정보를 확인하지 못했습니다: " + error.Message;
                feedback.IsVisible = true;
            }
            return null;
        }
        finally
        {
            if (owner.IsVisible && isHostClosed?.Invoke() != true)
                triggerButton.IsEnabled = true;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static Window CreateSettingsUninstallDialog(string configPath, string executable, string? running,
        LauncherUiPreferences preferences, Func<string?> extraBlockProvider, Action onHandedOff,
        Func<UninstallOptions, CancellationToken, UninstallPlanSnapshot>? readerOverride = null,
        Func<UninstallPlan, CancellationToken, PortableUninstall.UninstallOutcome>? executorOverride = null,
        Func<Window, UninstallPlan, UninstallSummary, LauncherUiPreferences, Task<bool>>? confirmOverride = null,
        Action<Window>? onResultWindowCreated = null,
        Action<Window>? onRetryWindowCreated = null,
        WindowsUninstallAccount? windowsAccount = null) =>
        PortableUninstallUi.CreateConfirmationWindow(
            configPath, executable, running, preferences,
            extraBlockProvider: extraBlockProvider,
            currentHelperDirectory: null,
            onHandedOff: onHandedOff,
            onCompletedOutcome: outcome =>
            {
                var resultWindow = PortableUninstallUi.CreateResultWindow(null, outcome, launch: null, preferences,
                    onRetryHandedOff: onHandedOff, extraBlockProvider: extraBlockProvider,
                    readerOverride: readerOverride, executorOverride: executorOverride,
                    confirmOverride: confirmOverride, onRetryWindowCreated: onRetryWindowCreated,
                    windowsAccount: windowsAccount);
                onResultWindowCreated?.Invoke(resultWindow);
                resultWindow.Show();
            },
            readerOverride: readerOverride,
            executorOverride: executorOverride,
            confirmOverride: confirmOverride,
            windowsAccount: windowsAccount);

    private bool CanCleanFromSettings => !_config.IsManagedDeployment && _configurationError is null &&
        !_running && HasProject && !_readOnlyRecoveryFollowUp &&
        _viewModel.GeneralState != GeneralLauncherState.RuntimeBlocked;

    private TabItem SettingsTab(string label, string id, Control content) =>
        Identify(ScaleHeader(new TabItem { Header = label, Content = content }), "settings-tab-" + id, label);

    private static StackPanel SettingsPanel(params Control[] controls)
    {
        var panel = new StackPanel { Spacing = LauncherVisualTokens.SpaceMd };
        panel.Children.AddRange(controls);
        return panel;
    }

    private async Task ReloadDisplayConfigurationAsync((LauncherConfig Config, Exception? Error) display)
    {
        _agentStatusTimer.Stop();
        _selectedRuntimeConfig = null;
        _viewModel.ProjectStatus = null;
        _catalog = new();
        _resumeOperation = null;
        _damageDiagnostic = null;
        _lastDoctorReport = null;
        _presentation.InstallationNotice = null;
        _presentation.ErrorCode = _presentation.SupportId = null;
        _presentation.Retry = null;
        ApplyDisplayConfig(display);
        var appliedConfig = _config;
        if (_configurationError is null) _viewModel.GeneralState = GeneralLauncherState.Checking;
        Build();
        await RebindUserLoggerAsync();
        if (_configurationError is null && ReferenceEquals(_config, appliedConfig))
        {
            if (await RefreshCatalog(false, suppressDialog: true) && HasProject)
            {
                await RefreshAuthorizedSelectionAsync(suppressDialog: true);
                EnsureProjectStorage();
            }
            if (_allowAutomaticChecks && _config.IsManagedDeployment)
            {
                await RefreshAgentStatusAsync();
            }
            StartStatusPolling();
        }
    }
}
