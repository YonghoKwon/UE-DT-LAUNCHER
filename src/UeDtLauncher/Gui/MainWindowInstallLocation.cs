using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private bool CanChangeInstallLocation => OperatingSystem.IsWindows() && !_config.IsManagedDeployment &&
        _configurationError is null && HasProject && !_running && !_trayExitPending && !_readOnlyRecoveryFollowUp &&
        _viewModel.GeneralState == GeneralLauncherState.NotInstalled;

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
            }
        }
        if (installedDirectory is not null)
            panel.Children.Add(EnterpriseButton("설치 폴더", "open-folder", (_, _) => OpenInstallFolder(), tracked: false));
        return panel.Children.Count == 0 ? null : panel;
    }

    private async Task ChangeInstallLocationAsync(Window dialog, TextBlock feedback)
    {
        if (!CanChangeInstallLocation) return;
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
        try
        {
            var context = CaptureUiOperation();
            bool SelectionMatches() => dialog.IsVisible && IsSameInstallLocationSelection(displayed, path, context);
            var change = await PortableInstallLocation.ReadAsync(path, displayed, context, token);
            token.ThrowIfCancellationRequested();
            if (!dialog.IsVisible) return;
            if (!CanChangeInstallLocation || !SelectionMatches())
                throw new InvalidOperationException("설치 대상이 바뀌었습니다. 상태를 다시 확인해 주세요.");
            var folders = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "프로젝트 설치 폴더 선택",
                AllowMultiple = false
            });
            if (folders.Count == 0 || token.IsCancellationRequested) return;
            using var selectedFolder = folders.Single();
            if (!CanChangeInstallLocation || !SelectionMatches())
                throw new InvalidOperationException("설치 대상이 바뀌었습니다. 상태를 다시 확인해 주세요.");
            var folder = selectedFolder.TryGetLocalPath()
                ?? throw new IOException("로컬 설치 폴더를 선택해 주세요.");
            var original = PortableInstallLocation.ConfiguredRoot(displayed, path, context.ProjectId);
            if (SafePath.FileSystemComparer.Equals(Path.TrimEndingDirectorySeparator(original),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))))
            {
                feedback.Text = "현재 설정과 같은 폴더입니다.";
                return;
            }

            _running = started = true;
            BeginTrayWork(showInstall: false);
            SetBusy(true);
            feedback.Text = "설치 위치와 여유 공간을 확인하고 있습니다.";
            var plan = await Task.Run(() => change.PrepareAsync(folder, token), token);
            token.ThrowIfCancellationRequested();
            if (!SelectionMatches()) throw new InvalidOperationException("설치 대상이 바뀌었습니다. 상태를 다시 확인해 주세요.");
            var label = change.ChangesProjectOverride ? "이 프로젝트의 새 설치 위치" : "모든 프로젝트의 새 설치 위치";
            var confirmation = SettingsPanel(KeyValue(label, plan.Root));
            if (!SafePath.FileSystemComparer.Equals(plan.Root, plan.InstallDirectory))
                confirmation.Children.Add(KeyValue("선택한 배포의 실제 경로", plan.InstallDirectory));
            confirmation.Children.Add(Muted("이미 설치된 앱은 그대로 유지됩니다.", LauncherVisualTokens.FontBody));
            if (!await ShowConfirmationAsync("프로젝트 설치 위치 변경 확인", confirmation, "변경 저장", ownerOverride: dialog))
            {
                feedback.Text = "";
                return;
            }
            token.ThrowIfCancellationRequested();
            if (!SelectionMatches()) throw new InvalidOperationException("설치 대상이 바뀌었습니다. 상태를 다시 확인해 주세요.");
            await Task.Run(() => change.Apply(plan, token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (UnauthorizedAccessException) { feedback.Text = "폴더나 설정 파일에 쓸 권한을 확인해 주세요."; return; }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            feedback.Text = DiagnosticRedactor.Redact(error.Message);
            return;
        }
        finally
        {
            dialog.Closed -= OnClosed;
            if (started) FinishUiOperation();
        }
        dialog.Close();
        if (!_windowClosed && !_trayExitPending)
        {
            try { await ReloadDisplayConfigurationAsync(ReadDisplayConfig(path)); }
            catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
            { SetStatus("설치 위치를 저장했습니다. 설정을 다시 읽어 확인해 주세요."); }
        }
    }
}
