using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private bool CanChangeInstallLocation => OperatingSystem.IsWindows() && !_config.IsManagedDeployment &&
        _configurationError is null && HasProject && !_running && !_trayExitPending && !_readOnlyRecoveryFollowUp &&
        _viewModel.GeneralState == GeneralLauncherState.NotInstalled;

    private bool CanReinstallAtNewLocation => OperatingSystem.IsWindows() && !_config.IsManagedDeployment &&
        _configurationError is null && HasProject && !_running && !_trayExitPending && !_readOnlyRecoveryFollowUp &&
        _viewModel.ProjectStatus is { IsInstalled: true } &&
        _viewModel.GeneralState is GeneralLauncherState.Ready or GeneralLauncherState.UpdateAvailable;

    private bool IsSameInstallLocationSelection(LauncherConfig displayed, string path, LauncherUiOperationContext context) =>
        ReferenceEquals(displayed, _config) && ConfigPath == path && context == CaptureUiOperation();

    private Control? InstallLocationSettings(Func<Window> dialog, TextBlock feedback)
    {
        var installedDirectory = SelectedInstallDirectory();
        if (!_config.IsManagedDeployment && !OperatingSystem.IsWindows() && installedDirectory is null) return null;
        var panel = SettingsPanel();
        if (_config.IsManagedDeployment)
        {
            panel.Children.Add(KeyValue("프로젝트 설치 위치", "업데이트 서비스에서 관리"));
            if (installedDirectory is not null) panel.Children.Add(KeyValue("현재 경로", installedDirectory));
        }
        else
        {
            string? path = installedDirectory;
            if (path is null && _configurationError is null && HasProject)
            {
                try { path = PortableInstallLocation.ConfiguredRoot(_config, ConfigPath, _selectedProject.ProjectId); }
                catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException) { }
            }
            if (path is not null) panel.Children.Add(KeyValue("프로젝트 설치 위치", path));
            if (OperatingSystem.IsWindows() && _configurationError is null && HasProject)
            {
                var change = EnterpriseButton("변경", "settings-install-location-change", async (sender, _) =>
                {
                    if (sender is not Button button || !button.IsEnabled) return;
                    button.IsEnabled = false;
                    try { await ChangeInstallLocationAsync(dialog(), feedback); }
                    finally { if (dialog().IsVisible) button.IsEnabled = CanChangeInstallLocation; }
                }, tracked: false);
                change.IsEnabled = CanChangeInstallLocation;
                panel.Children.Add(change);
                if (!change.IsEnabled)
                    panel.Children.Add(Muted(_viewModel.GeneralState is GeneralLauncherState.Ready or GeneralLauncherState.UpdateAvailable
                        ? "첫 설치 전에 위치를 변경할 수 있습니다."
                        : "배포와 설치 상태를 먼저 확인해 주세요.", LauncherVisualTokens.FontCaption));
                if (_viewModel.ProjectStatus is { IsInstalled: true })
                {
                    var reinstall = EnterpriseButton("새 위치에 다시 설치", "settings-install-location-reinstall",
                        async (sender, _) =>
                        {
                            if (sender is not Button button || !button.IsEnabled) return;
                            button.IsEnabled = false;
                            try { await ChangeInstallLocationAsync(dialog(), feedback, reinstall: true); }
                            finally { if (dialog().IsVisible) button.IsEnabled = CanReinstallAtNewLocation; }
                        }, tracked: false);
                    reinstall.IsEnabled = CanReinstallAtNewLocation;
                    panel.Children.Add(reinstall);
                }
            }
        }
        if (installedDirectory is not null)
            panel.Children.Add(EnterpriseButton("설치 폴더", "open-folder", (_, _) => OpenInstallFolder(), tracked: false));
        return panel.Children.Count == 0 ? null : panel;
    }

    private async Task ChangeInstallLocationAsync(Window dialog, TextBlock feedback, bool reinstall = false)
    {
        bool CanChange() => reinstall ? CanReinstallAtNewLocation : CanChangeInstallLocation;
        if (!CanChange()) return;
        if (!dialog.StorageProvider.CanPickFolder)
        {
            feedback.Text = "폴더 선택기를 열 수 없습니다.";
            return;
        }
        var displayed = _config;
        var path = ConfigPath;
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        void OnClosed(object? sender, EventArgs args) => cancellation.Cancel();
        dialog.Closed += OnClosed;
        var started = false;
        var originalState = _viewModel.GeneralState;
        try
        {
            var context = CaptureUiOperation();
            bool SelectionMatches() => dialog.IsVisible && IsSameInstallLocationSelection(displayed, path, context);
            var change = await PortableInstallLocation.ReadAsync(path, displayed, context, token);
            token.ThrowIfCancellationRequested();
            if (!dialog.IsVisible) return;
            if (!CanChange() || !SelectionMatches())
                throw new InvalidOperationException("설치 대상이 바뀌었습니다. 상태를 다시 확인해 주세요.");
            var folders = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "프로젝트 설치 폴더 선택",
                AllowMultiple = false
            });
            if (folders.Count == 0 || token.IsCancellationRequested) return;
            using var selectedFolder = folders.Single();
            if (!CanChange() || !SelectionMatches())
                throw new InvalidOperationException("설치 대상이 바뀌었습니다. 상태를 다시 확인해 주세요.");
            var folder = selectedFolder.TryGetLocalPath()
                ?? throw new IOException("로컬 설치 폴더를 선택해 주세요.");
            var original = PortableInstallLocation.ConfiguredRoot(displayed, path, context.ProjectId);
            if (!reinstall && SafePath.FileSystemComparer.Equals(Path.TrimEndingDirectorySeparator(original),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))))
            {
                feedback.Text = "현재 설정과 같은 폴더입니다.";
                return;
            }

            _running = started = true;
            BeginTrayWork(showInstall: reinstall);
            SetBusy(true);
            feedback.Text = "설치 위치와 여유 공간을 확인하고 있습니다.";
            var reinstallPlan = reinstall
                ? await Task.Run(() => change.PrepareReinstallAsync(folder, token), token) : null;
            var plan = reinstallPlan?.Destination ?? await Task.Run(() => change.PrepareAsync(folder, token), token);
            token.ThrowIfCancellationRequested();
            if (!SelectionMatches()) throw new InvalidOperationException("설치 대상이 바뀌었습니다. 상태를 다시 확인해 주세요.");
            var label = reinstall ? "이 배포의 새 설치 위치"
                : change.ChangesProjectOverride ? "이 프로젝트의 새 설치 위치" : "모든 프로젝트의 새 설치 위치";
            var confirmation = SettingsPanel(KeyValue(label, plan.Root));
            if (!SafePath.FileSystemComparer.Equals(plan.Root, plan.InstallDirectory))
                confirmation.Children.Add(KeyValue("선택한 배포의 실제 경로", plan.InstallDirectory));
            if (reinstall)
            {
                confirmation.Children.Add(KeyValue("기존 설치 위치", plan.ExistingConfiguration.InstallDir));
                confirmation.Children.Add(Muted("파일을 새 위치에 내려받아 검증한 뒤 전환합니다. 기존 설치와 데이터는 보관합니다.",
                    LauncherVisualTokens.FontBody));
            }
            else confirmation.Children.Add(Muted("이미 설치된 앱은 그대로 유지됩니다.", LauncherVisualTokens.FontBody));
            var title = reinstall ? "새 위치에 다시 설치 확인" : "프로젝트 설치 위치 변경 확인";
            var accept = reinstall ? "다시 설치" : "변경 저장";
            if (!await ShowConfirmationAsync(title, confirmation, accept, ownerOverride: dialog))
            {
                feedback.Text = "";
                return;
            }
            token.ThrowIfCancellationRequested();
            if (!SelectionMatches()) throw new InvalidOperationException("설치 대상이 바뀌었습니다. 상태를 다시 확인해 주세요.");
            if (reinstallPlan is null) await Task.Run(() => change.Apply(plan, token), token);
            else
            {
                dialog.Closed -= OnClosed;
                _operationCancellation = cancellation;
                feedback.Text = "새 위치에 설치하고 있습니다. 전환 전에는 기존 위치를 사용합니다.";
                var progress = CreateUiProgress();
                await Task.Run(() => change.ReinstallAsync(reinstallPlan, progress, token), token);
                RecordTrayWorkResult(TrayWorkResult.Completed);
                _presentation.Complete("새 설치 위치로 전환했습니다.");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { if (reinstall) RecordTrayWorkResult(TrayWorkResult.Cancelled); return; }
        catch (UnauthorizedAccessException)
        {
            if (reinstall) RecordTrayWorkResult(TrayWorkResult.Failed);
            feedback.Text = "폴더나 설정 파일에 쓸 권한을 확인해 주세요.";
            return;
        }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            if (reinstall) RecordTrayWorkResult(TrayWorkResult.Failed);
            feedback.Text = DiagnosticRedactor.Redact(error.Message);
            return;
        }
        finally
        {
            dialog.Closed -= OnClosed;
            if (started)
            {
                if (reinstall)
                {
                    _viewModel.GeneralState = originalState;
                    _viewModel.WorkflowStage = LauncherWorkflowStage.None;
                }
                FinishUiOperation();
            }
        }
        if (dialog.IsVisible) dialog.Close();
        if (!_windowClosed && !_trayExitPending)
        {
            try { await ReloadDisplayConfigurationAsync(ReadDisplayConfig(path)); }
            catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
            { SetStatus("설치 위치를 저장했습니다. 설정을 다시 읽어 확인해 주세요."); }
        }
    }
}
