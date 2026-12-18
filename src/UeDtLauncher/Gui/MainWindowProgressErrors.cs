using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow : Window
{
    private void EngineProgress(LauncherProgress p)
    {
        if (p.Stage is "RateLimitWait" or CatalogResolver.BusyWaitStage)
        {
            _downloadRate.Reset();
            _presentation.DownloadDetails = null;
            _presentation.WaitingForServer = true;
            var notice = p.RetryAfterSeconds is { } seconds ? $"서버 대기 (429) · 약 {seconds}초 뒤 다시 확인합니다." : p.Message;
            SetStatus(notice);
            AppendLog(notice);
            if (p.Stage == CatalogResolver.BusyWaitStage && _presentation.Kind == LauncherUiOperation.Catalog && !_catalogRetryShown)
            {
                _catalogRetryShown = true;
                Build();
            }
            return;
        }
        var canPause = p.Stage == "DownloadProgress" && p.PauseAvailable == true && !_presentation.Committing;
        var rebuild = !IsDeveloper && _pauseAvailable != canPause;
        _pauseAvailable = canPause;
        if (p.Stage == "Retry") _downloadRate.Reset();
        if (p.Stage == "DownloadProgress" && !_presentation.Committing && DownloadDisplay.TryGetCounts(p, out var received, out var total))
        {
            var percent = DownloadDisplay.Percent(received, total);
            _downloadRate.Sample(p.Performance?.NetworkBytes, Environment.TickCount64);
            var speed = _downloadRate.BytesPerSecond;
            _presentation.Stage(p.Stage);
            if (percent == 100)
            {
                _presentation.VerifyingDownloads();
                SetStatus("다운로드한 파일 검증 중");
            }
            else
                SetStatus("다운로드 중");
            var remaining = RemainingDownloadTime(received, total, speed, _downloadRate.SampleMilliseconds);
            var eta = remaining == "계산 중" ? "남은 시간 계산 중" : $"{remaining} 남음";
            _presentation.DownloadDetails = $"파일 {p.FileIndex}/{p.FileCount} · {DownloadDisplay.Bytes(received)} / {DownloadDisplay.Bytes(total)} · {DownloadDisplay.Speed(speed)} · {eta}";
            if (IsDeveloper) SetStatus($"{(percent == 100 ? "파일 검증 중" : "다운로드 중")} · {_presentation.DownloadDetails}");
            Progress(percent, measured: true);
            if (rebuild) Build();
            return;
        }

        UiProgress(p.Stage, p.Message, p.Percent);
        if (rebuild && !_presentation.Committing) Build();
    }

    private readonly DownloadTransferRate _downloadRate = new();

    internal static string RemainingDownloadTime(long? received, long? total, double speed, long sampleMilliseconds) =>
        DownloadDisplay.Remaining(received, total, speed, sampleMilliseconds);

    private Button Track(Button button) { _actionButtons.Add(button); return button; }

    private void SetBusy(bool busy)
    {
        foreach (var button in _actionButtons)
        {
            var id = AutomationProperties.GetAutomationId(button);
            if (id == "primary-action" && _configurationError is not null) { button.IsEnabled = !busy; continue; }
            var mutation = id is "primary-action" or "update" or "repair" or "rollback" or "resume-operation" or "cache-clear" or "backup-cleanup";
            button.IsEnabled = !busy && (!mutation || (HasProject && _viewModel.GeneralState != GeneralLauncherState.RuntimeBlocked && (!_readOnlyRecoveryFollowUp || id == "primary-action"))) &&
                (!Equals(button.Tag, "general-primary-action") || (HasProject && (IsDeveloper || _viewModel.PrimaryAction != PrimaryActionKind.Disabled)));
            if (IsDeveloper && UsesDistributionServer && (id is "primary-action" or "update") &&
                !_readOnlyRecoveryFollowUp && SelectedCatalogRelease() is null)
                button.IsEnabled = false;
            if (_config.IsManagedDeployment && id is "cache-clear" or "backup-cleanup")
            {
                button.IsEnabled = false;
                ToolTip.SetTip(button, "관리형 캐시/백업 정리는 업데이트 서비스의 별도 관리 기능이 필요합니다.");
            }
            if (_configurationError is not null && id is "update" or "repair" or "rollback" or "resume-operation" or "cache-clear" or "backup-cleanup" or "open-folder") button.IsEnabled = false;
        }
        foreach (var control in _selectionControls) control.IsEnabled = !busy;
        UpdateProjectCardsAvailability();
        RefreshPresentation();
    }

    private void UiProgress(string stage, string message, double? percent)
    {
        var wasCommitting = _presentation.Committing;
        _viewModel.ApplyProgressStage(stage); _presentation.Stage(stage);
        if (!IsDeveloper && !wasCommitting && _presentation.Committing) Build();
        SetStatus(!IsDeveloper && _presentation.Committing && _presentation.CurrentStage == "적용" && stage != "Complete"
            ? "설치 마무리 중" : FriendlyProgress(stage, message));
        if (percent.HasValue) Progress(percent.Value); else Progress(stage switch { "Catalog" => 10, "Manifest" => 20, "Plan" => 35, "Download" => Math.Max(_progress?.Value ?? 0, 45), "Apply" => 85, "Package" => 88, "Launch" => 95, _ => Math.Max(_progress?.Value ?? 0, 5) });
        AppendLog(IsDeveloper ? $"[{stage}] {message}" : FriendlyProgress(stage, message));
    }

    private void ReportManagedProgress(ManagedAgentProgress progress)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            EngineProgress(progress.ToLauncherProgress());
            return;
        }

        Dispatcher.UIThread.InvokeAsync(() => EngineProgress(progress.ToLauncherProgress()))
            .GetAwaiter()
            .GetResult();
    }

    private void Progress(double v, bool measured = false) { _presentation.Percent = v >= 100 || measured ? Math.Clamp(v, 0, 100) : null; RefreshPresentation(); }
    private string FriendlyProgress(string stage, string message) => stage == "Complete"
        ? "작업 결과를 확인하고 있습니다." : LauncherOperationPresentation.GeneralProgress(stage);
    private void MarkError(Exception ex, string status = "작업 실패", bool showDialog = true)
    {
        var runtimeBlocked = ex.GetBaseException() as RuntimeBlockedException;
        if (runtimeBlocked?.Observation.State == RuntimeState.Running)
        {
            _viewModel.ApplyRuntimeObservation(runtimeBlocked.Observation);
            _viewModel.WorkflowStage = LauncherWorkflowStage.None;
            _presentation.Retry = null;
            _presentation.Complete(LauncherDashboardViewModel.RunningLabel, showCompletion: false);
            Build();
            return;
        }
        var uiError = LauncherUiError.From(ex);
        if (uiError.Code == "no-promoted-release") { AwaitPromotion(); return; }
        _presentation.Title = status;
        SetErrorDetails(uiError);
        _installState = runtimeBlocked is null ? "오류" : "실행 상태 확인 필요";
        _installDetail = IsDeveloper ? FriendlyError(ex) : uiError.Code switch
        {
            "authentication-failed" when DeviceAuthenticationDiagnostics.IdentityFrom(ex) is null =>
                "이 PC의 인증 정보를 확인해야 합니다. 지원 정보를 복사해 담당자에게 보내 주세요.",
            "access-denied" => "이 PC는 이 프로그램을 받을 권한이 없습니다. PC 이름과 IP를 담당자에게 알려 주세요.",
            _ => uiError.Message
        };
        _viewModel.GeneralState = runtimeBlocked is null ? GeneralLauncherState.RecoverableError : GeneralLauncherState.RuntimeBlocked;
        _viewModel.WorkflowStage = LauncherWorkflowStage.None;
        Build();
        if (_statusText is not null) SetStatus(status);
        AppendLog($"[{uiError.SupportId}] {uiError.Code}: {uiError.Message}", true, includeLocalPath: uiError.Code == "install-path-too-long");
        if (IsDeveloper) AppendLog(uiError.Detail, true);
    }
    private string FriendlyError(Exception ex) => _viewModel.FriendlyError(ex);
    private void GeneralSettings() => SettingsDialog(false);
    private void DeveloperSettings() => SettingsDialog(true);
    private void SettingsDialog(bool dev) => ShowEnterpriseSettings(dev);


}
