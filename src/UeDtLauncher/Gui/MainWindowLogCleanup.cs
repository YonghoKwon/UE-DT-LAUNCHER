using Avalonia.Controls;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private bool _logCleanupOpen;
    internal bool LogCleanupAvailable => OperatingSystem.IsWindows() && _configurationError is null && !_logCleanupOpen;

    internal async Task CleanLogsFromTrayAsync()
    {
        if (LogCleanupAvailable && OpenFromTray()) await ShowLogCleanupAsync(PresentationWindow);
    }

    private async Task ShowLogCleanupAsync(Window owner)
    {
        if (!LogCleanupAvailable) return;
        _logCleanupOpen = true;
        const string failure = "FAIL reason=log-clean log=-";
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
                feedback.Text = SafePath.FileSystemComparer.Equals(path, ConfigPath) && ReferenceEquals(config, _config)
                    ? (await Task.Run(() => LogFileCleanup.Apply(captured))).ToString() : failure;
            }
            catch (Exception error) when (LogFileCleanup.Inaccessible(error)) { feedback.Text = failure; }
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
                plan = await Task.Run(() => Program.PreviewLauncherLogCleanup(config, path));
                foreach (var line in plan.Lines()) body.Children.Add(Txt(line, LauncherVisualTokens.FontBody, false));
                apply.IsEnabled = plan.Items.Length != 0;
            }
            catch (Exception error) when (LogFileCleanup.Inaccessible(error)) { feedback.Text = failure; }
            if (owner.IsVisible && !_windowClosed)
            {
                dialog = AccessibleDialog(owner, "로그 파일 정리", body, feedback, close, apply);
                await dialog.ShowDialog(owner);
            }
        }
        finally { _logCleanupOpen = false; }
    }
}
