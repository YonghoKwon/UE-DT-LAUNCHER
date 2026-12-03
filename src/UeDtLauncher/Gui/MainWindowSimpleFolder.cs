using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private Control SimpleFolderSettings(Func<Window> owner, TextBlock feedback, StackPanel details)
    {
        var configured = SimpleInstallLayout.Find(_config, _selectedProject.ProjectId, CurrentPlatform);
        var panel = SettingsPanel(KeyValue("설치 구조", configured is null ? "버전별 폴더" : "단순 폴더"));
        if (configured is not null) panel.Children.Add(KeyValue("단순 폴더", configured.Root));
        panel.Children.Add(Muted("단순 폴더 선택은 경로를 저장합니다. 설치는 별도로 시작해 주세요.",
            LauncherVisualTokens.FontBody));
        AddChoice(configured is null ? "단순 폴더 선택" : "단순 폴더 다시 선택", "settings-install-layout", enable: true);
        if (configured is not null) AddChoice("버전별 설치 사용", "settings-install-layout-versioned", enable: false);
        return panel;

        void AddChoice(string label, string id, bool enable)
        {
            panel.Children.Add(EnterpriseButton(label, id, async (sender, _) =>
            {
                if (sender is not Button button || !button.IsEnabled) return;
                button.IsEnabled = false;
                try { await ChangeSimpleFolderAsync(owner(), feedback, details, enable); }
                finally { if (owner().IsVisible) button.IsEnabled = true; }
            }, tracked: false));
        }
    }

    private async Task ChangeSimpleFolderAsync(Window dialog, TextBlock feedback, StackPanel details, bool enable)
    {
        if (_running || _trayExitPending || _readOnlyRecoveryFollowUp ||
            _viewModel.GeneralState == GeneralLauncherState.RuntimeBlocked)
        {
            feedback.Text = "진행 중인 작업과 프로그램 실행 상태를 확인한 뒤 설치 구조를 바꿔 주세요.";
            return;
        }
        feedback.Text = "";
        details.Children.Clear();
        var path = ConfigPath;
        var context = CaptureUiOperation();
        var displayed = _config;
        using var closing = new CancellationTokenSource();
        void Closed(object? sender, EventArgs args) => closing.Cancel();
        dialog.Closed += Closed;
        try
        {
            var change = await PortableInstallLocation.ReadAsync(path, displayed, context, closing.Token);
            var folder = PortableInstallLocation.ConfiguredRoot(displayed, path, context.ProjectId);
            if (enable)
            {
                if (!dialog.StorageProvider.CanPickFolder)
                {
                    feedback.Text = "폴더 선택기를 열 수 없습니다.";
                    return;
                }
                var folders = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                    { Title = "단순 설치 폴더 선택", AllowMultiple = false });
                try { folder = folders.SingleOrDefault()?.TryGetLocalPath() ?? ""; }
                finally { foreach (var selection in folders) selection.Dispose(); }
                if (folder.Length == 0)
                {
                    feedback.Text = "선택된 폴더가 없습니다. 단순 폴더를 다시 선택해 주세요.";
                    return;
                }
                await Task.Run(() => change.PreflightSimpleFolder(folder), closing.Token);
            }
            var body = SettingsPanel(KeyValue("선택한 폴더", folder),
                Muted("저장 후 설치를 실행하면 선택한 구조를 사용합니다. 현재 설치와 사용자 파일은 보관합니다.",
                    LauncherVisualTokens.FontBody));
            if (!await ShowConfirmationAsync(enable ? "단순 폴더 설정" : "버전별 설치 설정", body, "변경 저장",
                ownerOverride: dialog))
            {
                feedback.Text = "현재 설치 구조를 계속 사용합니다.";
                return;
            }
            closing.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_config, displayed) || ConfigPath != path || CaptureUiOperation() != context || _running)
                throw new InvalidOperationException("선택한 프로젝트나 설정이 바뀌었습니다. 상태를 확인해 주세요.");
            _running = true;
            try { await Task.Run(() => change.SetSimpleLayoutAsync(folder, enable, closing.Token)); }
            finally { _running = false; }
            dialog.Closed -= Closed;
            dialog.Close();
            await ReloadDisplayConfigurationAsync(ReadDisplayConfig(path));
            SetStatus("설치 구조를 저장했습니다. 설치 위치에서 확인해 주세요.");
        }
        catch (OperationCanceledException) when (closing.IsCancellationRequested)
        { SetStatus("설치 구조 변경을 중단했습니다."); }
        catch (InstallPathConflictException conflict)
        { ShowInstallPathConflict(dialog, feedback, details, conflict); }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            var guidance = error is UnauthorizedAccessException ? "폴더와 설정 파일의 쓰기 권한을 확인해 주세요."
                : DiagnosticRedactor.Redact(error.Message);
            if (dialog.IsVisible) feedback.Text = guidance;
            else SetStatus(guidance);
        }
        finally { dialog.Closed -= Closed; }
    }

    private Task<bool> ConfirmSimpleFolderFilesAsync(IReadOnlyList<string> paths, CancellationToken token) =>
        ConfirmSimpleFolderFilesAsync(paths, token, owner: null);

    private Task<bool> ConfirmSimpleFolderFilesAsync(IReadOnlyList<string> paths, CancellationToken token, Window? owner) =>
        Dispatcher.UIThread.InvokeAsync(() => ShowConfirmationAsync(
            "기존 파일 보관 확인",
            SettingsPanel(Muted("아래 파일은 직전 폴더에 함께 보관됩니다.", LauncherVisualTokens.FontBody),
                new SelectableTextBlock { Text = string.Join("\n", paths), TextWrapping = Avalonia.Media.TextWrapping.Wrap }),
            "보관하고 계속", ownerOverride: owner), DispatcherPriority.Normal, token).GetTask().Unwrap();
}
