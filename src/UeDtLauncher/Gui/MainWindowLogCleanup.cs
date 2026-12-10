using Avalonia.Controls;
using System.Text.Json;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private bool _logCleanupOpen;
    internal bool LogCleanupAvailable => OperatingSystem.IsWindows() && _configurationError is null && !_logCleanupOpen;

    internal Task CleanLogsFromTrayAsync() => CleanLogsFromTrayAsync(Environment.ProcessPath);

    internal async Task CleanLogsFromTrayAsync(string? executable)
    {
        if (LogCleanupAvailable && OpenFromTray()) await ShowLogCleanupAsync(PresentationWindow, executable);
    }

    private async Task ShowLogCleanupAsync(Window owner, string? executable = null)
    {
        if (!LogCleanupAvailable) return;
        _logCleanupOpen = true;
        const string failure = "FAIL reason=log-clean log=-";
        const string changed = "설정의 설치 경로나 로그 위치가 바뀌었습니다. 닫고 다시 미리 보세요.";
        var feedback = CopyFeedback("log-cleanup-result");
        var body = SettingsPanel();
        var config = _config;
        var path = ConfigPath;
        Window? dialog = null;
        var close = Identify(SecondaryButton("닫기", (_, _) => dialog!.Close(), 40), "log-cleanup-close", "닫기");
        LogFileCleanup.Preview? plan = null;
        var apply = EnterpriseButton("로그 파일 삭제", "log-cleanup-confirm", async (sender, _) =>
        {
            if (plan is null || sender is not Button { IsEnabled: true } button) return;
            button.IsEnabled = false;
            close.IsEnabled = false;
            var captured = plan;
            plan = null;
            try
            {
                if (!SafePath.FileSystemComparer.Equals(path, ConfigPath) || !ReferenceEquals(config, _config))
                    feedback.Text = changed;
                else
                    feedback.Text = await Task.Run(() =>
                    {
                        using var file = WindowsPathLease.OpenBoundFile(path);
                        var disk = JsonSerializer.Deserialize<LauncherConfig>(file, JsonFiles.Options);
                        if (disk is null || !LauncherLogPaths.SameSelection(config, disk, path)) return changed;
                        LogFileCleanup.Preview Refresh() => Program.PreviewLauncherLogCleanup(disk, path, executable: executable);
                        var current = Refresh();
                        return current.Notices?.Contains(LogMountBoundary.Notice) == true ? LogMountBoundary.Notice :
                            LogFileCleanup.Apply(captured with { Refresh = Refresh }).ToString();
                    });
            }
            catch (Exception error) when (LogFileCleanup.Inaccessible(error) || error is JsonException) { feedback.Text = changed; }
            finally
            {
                close.IsEnabled = true;
                close.Focus();
            }
        }, primary: true, tracked: false);
        apply.IsEnabled = false;
        try
        {
            try
            {
                plan = await Task.Run(() =>
                {
                    using var file = WindowsPathLease.OpenBoundFile(path);
                    var disk = JsonSerializer.Deserialize<LauncherConfig>(file, JsonFiles.Options);
                    return disk is not null && LauncherLogPaths.SameSelection(config, disk, path)
                        ? Program.PreviewLauncherLogCleanup(disk, path, executable: executable) : null;
                });
                if (plan is null) feedback.Text = changed;
                else
                {
                    foreach (var line in plan.Lines()) body.Children.Add(Txt(line, LauncherVisualTokens.FontBody, false));
                    apply.IsEnabled = plan.Items.Length != 0;
                }
            }
            catch (Exception error) when (LogFileCleanup.Inaccessible(error) || error is JsonException) { feedback.Text = failure; }
            if (owner.IsVisible && !_windowClosed)
            {
                dialog = AccessibleDialog(owner, "로그 파일 정리", body, feedback, close, apply);
                await dialog.ShowDialog(owner);
            }
        }
        finally { _logCleanupOpen = false; }
    }
}
