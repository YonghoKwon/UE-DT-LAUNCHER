using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using static UeDtLauncher.LauncherUpdateStartup;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    internal Func<string, RecoveryAction, RecoveryStatus?, CancellationToken, Task<RecoveryStatus>>? RecoverUpdateForTest { get; set; }

    private bool CanRestartForLauncherRecovery => !_windowClosed && !_exitingFromTray && !_trayExitPending &&
        StartupCompletion.IsCompletedSuccessfully && !_running && !_cardOperation && _trayWork is null &&
        _runtimeWatches.Values.All(watch => watch.Observation.State == RuntimeState.Quiescent);

    private Control? LauncherRecoveryPanel(string path, Action<RecoveryStatus?>? showCheckSupport = null)
    {
        if (!LauncherUpdateCheckAvailable) return null;
        const string rollBackText = "업데이트 전으로 되돌리기";
        const string applyText = "다시 적용";
        var message = Identify(Muted("업데이트 복구 확인 중", LauncherVisualTokens.FontCaption),
            "launcher-recovery-status", "업데이트 복구 상태");
        AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
        var support = Identify(new TextBox { IsReadOnly = true }, "launcher-recovery-support", "복구 지원 ID");
        var feedback = Muted("", LauncherVisualTokens.FontCaption);
        var copy = Identify(SecondaryButton("지원 ID 복사", async (_, _) =>
        {
            if (support.IsEffectivelyVisible && support.Text is { } id)
                await CopySupportTextAsync(TopLevel.GetTopLevel(support)?.Clipboard, feedback, id, "지원 ID를");
        }, 40), "launcher-recovery-copy-support", "지원 ID 복사");
        var supportArea = new StackPanel { IsVisible = false, Spacing = 4,
            Children = { Muted("복구 지원 ID", LauncherVisualTokens.FontCaption), support, copy, feedback } };
        var rollback = Identify(SecondaryButton(rollBackText, null, 40), "launcher-recovery-rollback", rollBackText);
        var apply = Identify(SecondaryButton(applyText, null, 40), "launcher-recovery-apply", applyText);
        var recheck = Identify(SecondaryButton("다시 확인", null, 40), "launcher-recovery-recheck", "복구 상태 다시 확인");
        rollback.IsVisible = apply.IsVisible = recheck.IsVisible = false;
        var panel = new StackPanel { Spacing = 6, Children = { message, supportArea, rollback, apply, recheck } };
        RecoveryStatus? status = null;
        var busy = false;
        var refreshPending = false;
        var attached = false;
        string? loggedSupportId = null;
        var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;

        async Task RefreshAsync(RecoveryAction action)
        {
            if (!OperatingSystem.IsWindows() || token.IsCancellationRequested) return;
            if (busy)
            {
                refreshPending |= action == RecoveryAction.Inspect;
                return;
            }
            if (action == RecoveryAction.Apply && !CanRestartForLauncherRecovery)
            {
                message.Text = "진행 중인 작업을 마친 뒤 다시 적용해 주세요.";
                return;
            }
            busy = true;
            rollback.IsEnabled = apply.IsEnabled = recheck.IsEnabled = false;
            message.Text = "업데이트 복구 확인 중";
            supportArea.IsVisible = false;
            feedback.Text = "";
            showCheckSupport?.Invoke(null);
            try
            {
                status = SafePath.FileSystemComparer.Equals(ConfigPath, path)
                    ? await Task.Run(() => OperatingSystem.IsWindows()
                        ? (RecoverUpdateForTest ?? LauncherRecoveryAsync)(path, action, status, token)
                        : Task.FromResult(new RecoveryStatus("Windows 런처에서 복구할 수 있습니다.")), token)
                    : new RecoveryStatus("등록 설정이 바뀌었습니다. 창을 다시 열어 주세요.", Unavailable: true);
                if (status.Restart)
                {
                    _exitingFromTray = true;
                    foreach (var dialog in _openDialogs.ToArray().Reverse())
                        if (dialog.IsVisible) dialog.Close();
                    if (_releasePresentation && _presentationWindow is null) EndSession();
                    else PresentationWindow.Close();
                    return;
                }
                if (token.IsCancellationRequested) return;
                if (status.SupportId is { } recoveryId && recoveryId != loggedSupportId)
                {
                    AppendLog($"[{recoveryId}] 런처 업데이트 복구");
                    loggedSupportId = recoveryId;
                }
                if (refreshPending) return;
                message.Text = status.Message;
                support.Text = status.SupportId;
                supportArea.IsVisible = status.SupportId is not null;
                showCheckSupport?.Invoke(status);
                rollback.IsVisible = status.Failure is not null;
                apply.IsVisible = status.Receipt is not null;
                recheck.IsVisible = status.Recheck;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                busy = false;
                rollback.IsEnabled = apply.IsEnabled = recheck.IsEnabled = true;
                if (refreshPending && !token.IsCancellationRequested)
                {
                    refreshPending = false;
                    QueueRefresh();
                }
            }
        }

        void QueueRefresh() => Dispatcher.UIThread.Post(async () => await RefreshAsync(RecoveryAction.Inspect));
        rollback.Click += async (_, _) => await RefreshAsync(RecoveryAction.RollBack);
        apply.Click += async (_, _) => await RefreshAsync(RecoveryAction.Apply);
        recheck.Click += async (_, _) => await RefreshAsync(RecoveryAction.Inspect);
        panel.AttachedToVisualTree += (_, _) =>
        {
            if (attached || TopLevel.GetTopLevel(panel) is not Window window) return;
            attached = true;
            StatusChanged += QueueRefresh;
            window.Closed += (_, _) =>
            {
                StatusChanged -= QueueRefresh;
                cancellation.Cancel();
                cancellation.Dispose();
            };
            QueueRefresh();
        };
        return panel;
    }
}
