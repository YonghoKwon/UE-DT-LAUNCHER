using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private Window? _installLocationDialog;
    private bool _openingInstallLocation;
    private string? _installLocationNotice;
    private PendingInstallLocation? _pendingInstallLocation;
    private bool _refreshingInstallLocation;
    private sealed record PendingInstallLocation(string ConfigPath, LauncherUiOperationContext Context, bool Installed, string Notice);

    private bool IsSameInstallLocationSelection(LauncherConfig displayed, string path, LauncherUiOperationContext context) =>
        ReferenceEquals(displayed, _config) && ConfigPath == path && context == CaptureUiOperation();

    private static SimpleInstallLayout? FindDisplayedFolderLayout(LauncherConfig displayed, string path, LauncherUiOperationContext context) =>
        context.Selection is { } selection &&
        PortableInstallLocations.Find(displayed, selection.ReleaseId, selection.Platform) is { NewInstallOnly: true }
            ? null
            : SimpleInstallLayout.Find(displayed, context.ProjectId, context.Platform, context.Environment, context.Channel, path);

    private string? InstallLocationBlockReason()
    {
        if (_config.IsManagedDeployment) return "설치 위치는 업데이트 서비스에서 관리합니다. PC 관리자에게 요청해 주세요.";
        if (_configurationError is not null || !HasProject) return "런처 설정과 프로젝트를 확인해 주세요.";
        if (_running || _trayExitPending) return "진행 중인 작업을 마친 뒤 다시 선택해 주세요.";
        if (_viewModel.GeneralState == GeneralLauncherState.RuntimeBlocked) return "프로그램을 종료하고 실행 상태를 다시 확인해 주세요.";
        if (_readOnlyRecoveryFollowUp || _viewModel.GeneralState is not
            (GeneralLauncherState.NotInstalled or GeneralLauncherState.Ready or GeneralLauncherState.UpdateAvailable))
            return "배포와 설치 상태를 먼저 확인해 주세요.";
        return null;
    }

    private Control? InstallLocationSettings(Func<Window> owner)
    {
        if (!OperatingSystem.IsWindows() && !_config.IsManagedDeployment && SelectedInstallDirectory() is null)
            return null;
        var panel = SettingsPanel(InstallLocationSummary());
        if (OperatingSystem.IsWindows())
            panel.Children.Add(EnterpriseButton("변경", "settings-install-location-change", async (_, _) =>
            {
                await ShowInstallLocationAsync(owner());
                if (owner().IsVisible) panel.Children[0] = InstallLocationSummary();
            }, tracked: false));
        return panel;
    }

    private Control InstallLocationSummary()
    {
        var panel = SettingsPanel();
        if (HasProject) panel.Children.Add(KeyValue("프로젝트", _selectedProject.DisplayName));
        var installed = SelectedInstallDirectory();
        string? path = installed;
        if (_config.IsManagedDeployment)
            panel.Children.Add(KeyValue("프로젝트 설치 위치", "업데이트 서비스에서 관리"));
        else if (path is null && _configurationError is null && HasProject)
        {
            try
            {
                var context = CaptureUiOperation();
                var locationKey = context.Selection?.ReleaseId ?? PortableInstallLocations.LegacyKey(context.ProjectId, context.Platform);
                path = (PortableInstallLocations.Find(_config, locationKey, context.Platform) is { NewInstallOnly: true } saved
                    ? saved.InstallDirectory : null) ?? FindDisplayedFolderLayout(_config, ConfigPath, context)?.Root ??
                    PortableInstallLocation.ConfiguredTrackRoot(_config, context) ??
                    PortableInstallLocation.ConfiguredRoot(_config, ConfigPath, _selectedProject.ProjectId);
            }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException)
            { panel.Children.Add(Muted("설치 경로를 읽을 수 없습니다. 설정과 폴더 접근 권한을 확인해 주세요.", 14)); }
        }
        if (path is not null) panel.Children.Add(KeyValue("현재 경로", path));
        else if (!_config.IsManagedDeployment && panel.Children.Count == 0)
            panel.Children.Add(Muted("프로젝트의 설치 상태를 먼저 확인해 주세요.", 14));
        if (installed is not null)
            panel.Children.Add(EnterpriseButton("설치 폴더", "open-folder", (_, _) => OpenInstallFolder(), tracked: false));
        return panel;
    }

    private Button InstallLocationEntry(string id) => EnterpriseButton("설치 위치", id,
        async (_, _) => await ShowInstallLocationAsync(PresentationWindow), tracked: false, icon: LauncherIconKind.Folder);

    internal async Task ShowInstallLocationAsync(Window owner, Func<Window, Task<string?>>? pickFolder = null)
    {
        if (_installLocationDialog is { IsVisible: true } open)
        {
            open.Activate();
            return;
        }
        if (_openingInstallLocation) return;
        _openingInstallLocation = true;
        try { await OpenInstallLocationDialogAsync(owner, pickFolder); }
        finally { _openingInstallLocation = false; }
    }

    private async Task OpenInstallLocationDialogAsync(Window owner, Func<Window, Task<string?>>? pickFolder)
    {
        // The card overview tracks each project independently. Load the selected
        // project's exact status before deciding whether its installation can move.
        if (ShowsProjectCards && HasProject && !_running && !CatalogFailed)
            await OpenProjectCardAsync(_selectedProject);
        if (_windowClosed || !owner.IsVisible)
        {
            _installLocationNotice = "런처를 열고 설치 위치를 다시 선택해 주세요.";
            if (!_windowClosed) Build();
            return;
        }

        var feedback = CopyFeedback("install-location-feedback");
        var details = SettingsPanel();
        var panel = SettingsPanel(InstallLocationSummary());
        if (InstallLocationBlockReason() is { } reason)
            panel.Children.Add(Muted(reason, LauncherVisualTokens.FontBody));
        Window? dialog = null;
        if (OperatingSystem.IsWindows() && HasProject && _configurationError is null &&
            !_config.IsManagedDeployment && !string.IsNullOrWhiteSpace(_config.DistributionServerUrl))
            panel.Children.Add(SimpleFolderSettings(() => dialog!, feedback, details));
        var simpleConfigured = HasProject && !_config.IsManagedDeployment && _configurationError is null &&
            FindDisplayedFolderLayout(_config, ConfigPath, CaptureUiOperation()) is not null;
        if (simpleConfigured && _viewModel.ProjectStatus is { IsInstalled: true, HasBackup: true })
            panel.Children.Add(EnterpriseButton("백업 복원", "install-location-rollback", async (_, _) =>
            {
                if (InstallLocationBlockReason() is { } blocked) { feedback.Text = blocked; return; }
                dialog!.Close();
                await RollbackLatestWithOwnerAsync(owner);
            }, tracked: false));
        var previous = !simpleConfigured && _viewModel.ProjectStatus is { IsInstalled: false, PreviousInstallation: { } prior }
            ? prior.Release : null;
        CheckBox? movePrevious = null;
        if (previous is not null)
        {
            panel.Children.Add(KeyValue("이전 설치 버전", previous.Version));
            movePrevious = Identify(new CheckBox { Content = "이전 버전을 새 위치에 옮기기" },
                "install-location-move-previous", "이전 버전을 새 위치에 옮기기");
            panel.Children.Add(movePrevious);
            panel.Children.Add(Muted("선택하지 않으면 이전 설치를 보관하고 선택한 업데이트를 새 위치에 설치합니다.",
                LauncherVisualTokens.FontBody));
        }

        panel.Children.Add(details);
        var close = Identify(SecondaryButton("닫기", (_, _) => dialog!.Close(), 40), "dialog-cancel", "닫기");
        var changeLabel = previous is not null ? "새 위치에 설치"
            : _viewModel.ProjectStatus?.IsInstalled == true ? "새 위치에 다시 설치" : "설치 위치 변경";
        var change = EnterpriseButton(changeLabel, "install-location-change", async (sender, _) =>
        {
            if (sender is not Button button || !button.IsEnabled || dialog is null) return;
            button.IsEnabled = false;
            try { await ChangeInstallLocationAsync(dialog, feedback, details, previous, movePrevious?.IsChecked == true, pickFolder); }
            finally { if (dialog.IsVisible) button.IsEnabled = true; }
        }, primary: true, tracked: false);
        dialog = AccessibleDialog(owner, "설치 위치", panel, feedback, close, change);
        _installLocationDialog = dialog;
        try { await dialog.ShowDialog(owner); }
        finally { if (ReferenceEquals(_installLocationDialog, dialog)) _installLocationDialog = null; }
    }

    private void LocationFeedback(Window dialog, TextBlock feedback, string message, bool persist = false)
    {
        feedback.Text = message;
        if (!dialog.IsVisible || persist)
        {
            _installLocationNotice = message;
            if (!_windowClosed) Build();
        }
    }

    private async Task ChangeInstallLocationAsync(Window dialog, TextBlock feedback, StackPanel details, ReleaseSelection? previous,
        bool movePrevious, Func<Window, Task<string?>>? pickFolder)
    {
        _installLocationNotice = null;
        feedback.Text = "";
        details.Children.Clear();
        if (InstallLocationBlockReason() is { } reason)
        {
            LocationFeedback(dialog, feedback, reason);
            return;
        }
        if (pickFolder is null && !dialog.StorageProvider.CanPickFolder)
        {
            LocationFeedback(dialog, feedback, "폴더 선택기를 열 수 없습니다. 런처를 다시 열어 선택해 주세요.");
            return;
        }

        var displayed = _config;
        var path = ConfigPath;
        var originalState = _viewModel.GeneralState;
        var expectedStatus = _viewModel.ProjectStatus;
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        void OnClosed(object? sender, EventArgs args) => cancellation.Cancel();
        dialog.Closed += OnClosed;
        var started = false;
        var installing = false;
        var confirmed = false;
        PortableInstallLocation? change = null;
        LauncherUiOperationContext? displayContext = null;
        try
        {
            var displayedContext = displayContext = CaptureUiOperation();
            var simple = FindDisplayedFolderLayout(displayed, path, displayedContext);
            var activeSimple = simple?.ReadInstallation(simple.Root)?.Release;
            bool SelectionMatches() => IsPresentationVisible && IsSameInstallLocationSelection(displayed, path, displayedContext) &&
                _viewModel.ProjectStatus == expectedStatus;
            if (simple is null && expectedStatus?.PreviousInstallation?.Release != previous && expectedStatus is { IsInstalled: false })
                throw new InvalidOperationException("이전 설치가 바뀌었습니다. 상태를 다시 확인해 주세요.");
            var exact = activeSimple ?? (movePrevious ? previous : null);
            var context = exact is not null
                ? displayedContext with { Selection = exact, Environment = exact.Environment, Channel = exact.Channel,
                    VersionPolicy = "exact", RequestedVersion = exact.Version }
                : displayedContext;
            if (activeSimple is not null && FindDisplayedFolderLayout(displayed, path, context) != simple)
                throw new InvalidDataException("배포 트랙의 설치 위치가 다릅니다. 해당 트랙에서 위치를 변경해 주세요.");
            var retained = movePrevious || simple is not null ? null : previous;
            installing = simple is not null ? activeSimple is not null : expectedStatus?.IsInstalled == true || previous is not null;
            change = await PortableInstallLocation.ReadAsync(path, displayed, context, token);
            token.ThrowIfCancellationRequested();
            EnsureSelection(checkAvailability: true);
            var folder = await (pickFolder ?? PickInstallDirectoryAsync)(dialog);
            token.ThrowIfCancellationRequested();
            EnsureSelection(checkAvailability: true);
            if (folder is null)
            {
                LocationFeedback(dialog, feedback, "선택된 폴더가 없습니다. 새 설치 폴더를 다시 선택해 주세요.");
                return;
            }

            var original = simple is { IsShort: true }
                ? PortableInstallLocations.ShortRoot(simple.Root, context.Environment, context.Channel)
                : simple?.Root ?? PortableInstallLocation.ConfiguredTrackRoot(displayed, context) ??
                    PortableInstallLocation.ConfiguredRoot(displayed, path, context.ProjectId);
            if (!installing && SafePath.FileSystemComparer.Equals(Path.TrimEndingDirectorySeparator(original),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))))
            {
                LocationFeedback(dialog, feedback, "현재 설정과 같은 폴더입니다.");
                return;
            }

            _running = started = true;
            if (installing) BeginTrayWork(showInstall: true);
            SetBusy(true);
            feedback.Text = "설치 위치와 여유 공간을 확인하고 있습니다.";
            var changeSimple = simple is not null && !installing;
            await Task.Run(() =>
            {
                if (installing) change.PreflightReinstallFolder(folder, retained);
                else if (changeSimple) change.PreflightSimpleFolder(folder, shortLayout: simple!.IsShort);
                else change.PreflightVersionedFolder(folder);
            }, token);
            var installPlan = installing
                ? await Task.Run(() => change.PrepareReinstallAsync(folder, token, retained), token)
                : null;
            var plan = installPlan?.Destination ?? (changeSimple ? null : await Task.Run(() => change.PrepareAsync(folder, token), token));
            EnsureSelection();
            var label = installing ? "이 배포의 새 설치 위치"
                : changeSimple || change.ChangesProjectOverride ? "이 프로젝트의 새 설치 위치" : "모든 프로젝트의 새 설치 위치";
            var confirmation = SettingsPanel(KeyValue(label, plan?.Root ?? folder));
            if (plan is not null && !SafePath.FileSystemComparer.Equals(plan.Root, plan.InstallDirectory))
                confirmation.Children.Add(KeyValue("선택한 배포의 실제 경로", plan.InstallDirectory));
            if (installing && plan is not null)
            {
                confirmation.Children.Add(KeyValue("기존 설치 위치", plan.ExistingConfiguration.InstallDir));
                if (installPlan?.Target.SelectedRelease is { } selected)
                    confirmation.Children.Add(KeyValue("새 위치에 설치할 버전", selected.Version));
                var message = retained is null
                    ? "설치한 앱을 새 위치에 다시 설치할까요? 파일 검증 뒤 선택 위치를 전환합니다. 기존 파일과 사용자 데이터는 보관합니다."
                    : "이전 설치를 보관하고 선택한 업데이트를 새 위치에 설치할까요? 파일 검증 뒤 이번 배포의 경로를 전환합니다.";
                confirmation.Children.Add(Muted(message, LauncherVisualTokens.FontBody));
            }
            var title = retained is not null ? "새 위치에 업데이트 확인"
                : installing ? "새 위치에 다시 설치 확인" : "프로젝트 설치 위치 변경 확인";
            var accept = retained is not null ? "업데이트 설치" : installing ? "다시 설치" : "변경 저장";
            confirmed = await ShowConfirmationAsync(title, confirmation, accept, ownerOverride: dialog);
            token.ThrowIfCancellationRequested();
            if (!confirmed)
            {
                LocationFeedback(dialog, feedback, IsPresentationVisible ? "기존 설치 위치를 계속 사용합니다."
                    : "런처를 열고 설치 위치를 다시 선택해 주세요.");
                return;
            }

            EnsureSelection();
            if (changeSimple) await Task.Run(() => change.SetLayoutAsync(folder, simple!.IsShort ? "short" : "simple", token), token);
            else if (installPlan is null) await Task.Run(() => change.Apply(plan!, token), token);
            else
            {
                dialog.Closed -= OnClosed;
                _operationCancellation = cancellation;
                feedback.Text = "새 위치에 설치하고 있습니다. 전환 전에는 기존 위치를 사용합니다.";
                var progress = CreateUiProgress();
                await Task.Run(() => change.ReinstallAsync(installPlan, progress, token), token);
                RecordTrayWorkResult(TrayWorkResult.Completed);
            }
            RecordCommittedInstallLocation(path, context, installing,
                installing ? "새 설치 위치로 전환했습니다." : "설치 위치를 저장했습니다.");

            void EnsureSelection(bool checkAvailability = false)
            {
                token.ThrowIfCancellationRequested();
                if (!dialog.IsVisible || !SelectionMatches())
                    throw new InvalidOperationException("설치 대상이 바뀌었거나 런처 창이 닫혔습니다. 상태를 다시 확인해 주세요.");
                if (checkAvailability && InstallLocationBlockReason() is { } blocked)
                    throw new InvalidOperationException(blocked);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (started && installing) RecordTrayWorkResult(TrayWorkResult.Cancelled);
            LocationFeedback(dialog, feedback, confirmed
                ? "설치가 중단됐습니다. 기존 설치 위치를 계속 사용합니다."
                : "설치 위치 선택이 중단됐습니다.");
            return;
        }
        catch (InstallPathConflictException conflict)
        {
            if (started && installing) RecordTrayWorkResult(TrayWorkResult.Failed);
            ShowInstallPathConflict(dialog, feedback, details, conflict);
            return;
        }
        catch (RelocationBlockedException blocked) when (change is not null && displayContext is not null)
        {
            if (started && installing) RecordTrayWorkResult(TrayWorkResult.Failed);
            ShowRelocationBlock(dialog, feedback, details, blocked, change,
                () => IsSameInstallLocationSelection(displayed, path, displayContext));
            return;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            if (started && installing) RecordTrayWorkResult(TrayWorkResult.Failed);
            var uiError = LauncherUiError.From(error);
            var message = error is UnauthorizedAccessException ? "폴더나 설정 파일에 쓸 권한을 확인해 주세요."
                : error is RuntimeBlockedException or HttpRequestException or InstallPathLengthException ? uiError.Message
                : DiagnosticRedactor.Redact(error.Message);
            AppendLog($"[{uiError.SupportId}] 설치 위치: {uiError.Code} · {uiError.Message}", true,
                includeLocalPath: uiError.Code == "install-path-too-long");
            LocationFeedback(dialog, feedback, $"{message} 지원 ID: {uiError.SupportId}");
            return;
        }
        finally
        {
            dialog.Closed -= OnClosed;
            if (started)
            {
                _viewModel.GeneralState = originalState;
                _viewModel.WorkflowStage = LauncherWorkflowStage.None;
                FinishUiOperation();
            }
        }

        var notice = installing ? "새 설치 위치로 전환했습니다." : "설치 위치를 저장했습니다.";
        if (dialog.IsVisible) dialog.Close();
        LocationFeedback(dialog, feedback, notice, persist: true);
        await RefreshPendingInstallLocationAsync();
    }

    internal void RecordCommittedInstallLocation(string path, LauncherUiOperationContext context, bool installed, string notice)
    {
        _pendingInstallLocation = new(path, context, installed, notice);
        _readOnlyRecoveryFollowUp = true;
    }

    private async Task<bool> RefreshPendingInstallLocationAsync()
    {
        if (_pendingInstallLocation is not { } pending) return false;
        if (_windowClosed || _trayExitPending || _running || _refreshingInstallLocation) return true;
        var verified = false;
        _refreshingInstallLocation = true;
        try
        {
            if (SafePath.FileSystemComparer.Equals(ConfigPath, pending.ConfigPath))
            {
                await ReloadDisplayConfigurationAsync(ReadDisplayConfig(pending.ConfigPath));
                _readOnlyRecoveryFollowUp = true;
                verified = await ConfirmInstallLocationReadbackAsync(pending.Context, pending.Installed);
            }
        }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            AppendLog($"설치 위치 재확인: {LauncherFailure.Code(error)}", true);
        }
        finally { _refreshingInstallLocation = false; }
        if (!ReferenceEquals(pending, _pendingInstallLocation)) return true;
        if (verified) _pendingInstallLocation = null;
        _readOnlyRecoveryFollowUp = !verified;
        _installLocationNotice = verified ? pending.Notice : pending.Notice + " 상태 확인을 눌러 다시 확인해 주세요.";
        if (!_windowClosed) Build();
        return true;
    }

    internal async Task<bool> ConfirmInstallLocationReadbackAsync(LauncherUiOperationContext context, bool installed)
    {
        if (_configurationError is not null) return false;
        var expectedState = installed ? GeneralLauncherState.Ready : GeneralLauncherState.NotInstalled;
        if (!ShowsProjectCards && _selectedProject.ProjectId == context.ProjectId &&
            CurrentReleaseSelection() == context.Selection)
            return _viewModel.ProjectStatus is not null && _viewModel.GeneralState == expectedState;
        if (_projectCardStatuses.TryGetValue(context.ProjectId, out var card) &&
            card.Context.Selection == context.Selection)
            return card.State == expectedState;

        var project = _viewModel.ProjectsForProfile().FirstOrDefault(item => item.ProjectId == context.ProjectId);
        if (context.Selection is null || project is null) return false;
        var readback = await ReadProjectCardStatusAsync(project, context, _projectCardLifetime.Token, readOnly: true);
        return readback.State == expectedState;
    }

    private static async Task<string?> PickInstallDirectoryAsync(Window dialog)
    {
        var folders = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "프로젝트 설치 폴더 선택",
            AllowMultiple = false
        });
        try
        {
            if (folders.Count == 0) return null;
            return folders.Single().TryGetLocalPath() ?? throw new IOException("로컬 설치 폴더를 선택해 주세요.");
        }
        finally
        {
            foreach (var folder in folders) folder.Dispose();
        }
    }
}
