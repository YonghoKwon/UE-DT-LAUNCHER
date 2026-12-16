using Avalonia.Controls;
using Avalonia.Media;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private sealed record PendingRelocationResume(string ConfigPath, LauncherUiOperationContext Context,
        LauncherUiError Error, string Message, bool RepairRequired = false);
    private PendingRelocationResume? _pendingRelocationResume;

    private void ShowInstallPathConflict(Window dialog, TextBlock feedback, StackPanel details, InstallPathConflictException conflict)
    {
        LocationFeedback(dialog, feedback, conflict.Message);
        if (!dialog.IsVisible) return;
        details.Children.Add(Identify(new Expander
        {
            Header = "경로 상세 보기",
            Content = new SelectableTextBlock
            {
                Text = $"{(conflict.Previous ? "직전 보관 폴더" : "선택한 설치 경로")}\n{conflict.Candidate}\n\n{conflict.Label}\n{conflict.ProtectedPath}",
                TextWrapping = TextWrapping.Wrap
            }
        }, "install-location-path-details", "경로 상세 보기"));
    }

    private void ShowRelocationBlock(Window dialog, TextBlock feedback, StackPanel details, RelocationBlockedException blocked,
        PortableInstallLocation change, Func<bool> selectionMatches)
    {
        LocationFeedback(dialog, feedback, blocked.Message);
        if (!dialog.IsVisible || blocked.Operation is not { } operation) return;

        var phase = blocked.RecordedPhase switch
        {
            "Pending" => "대기",
            "Downloading" => "다운로드",
            "Applying" => "파일 적용",
            "Cancelling" => "중단 요청",
            "Cancelled" => "중단 완료",
            "Failed" => "실패",
            "Completed" => "완료",
            "Discarded" => "정리됨",
            _ => "확인 필요"
        };
        var timestamp = DateTimeOffset.TryParse(operation.UpdatedAtUtc, out var parsed)
            ? parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") : "확인 필요";
        details.Children.Add(KeyValue("작업 ID", operation.Id));
        details.Children.Add(KeyValue("마지막 단계", phase));
        details.Children.Add(KeyValue("마지막 기록 시각", timestamp));
        if (operation.Selection is { } selection) details.Children.Add(KeyValue("작업 버전", selection.Version));
        if (blocked.Reason == RelocationBlock.Running) return;

        var peer = RuntimeIdentities.Current();
        if ((peer.Administrator || operation.Session == peer.Session) && LauncherUiOperations.CanResume(operation, operation.Selection))
            details.Children.Add(EnterpriseButton("이어서 진행", "install-location-operation-resume",
                async (_, _) => await ResolveAsync(resume: true), tracked: false));
        details.Children.Add(EnterpriseButton("기록 정리", "install-location-operation-discard",
            async (_, _) => await ResolveAsync(resume: false), tracked: false));

        async Task ResolveAsync(bool resume)
        {
            if (!CanResolve()) return;
            var action = resume ? "이어서 진행" : "기록 정리";
            var confirmation = SettingsPanel(KeyValue("작업 ID", operation.Id), Muted(resume
                ? "기록에 있는 버전을 기존 위치에서 이어서 설치합니다."
                : "선택한 작업 기록을 보관함으로 옮깁니다. 설치 파일은 보존합니다.", LauncherVisualTokens.FontBody));
            if (!await ShowConfirmationAsync(action, confirmation, action, ownerOverride: dialog) || !CanResolve()) return;

            using var cancellation = new CancellationTokenSource();
            void OnClosed(object? sender, EventArgs args) => cancellation.Cancel();
            dialog.Closed += OnClosed;
            _running = true;
            try
            {
                feedback.Text = resume ? "기존 위치에서 설치를 진행하고 있습니다." : "작업 기록을 정리하고 있습니다.";
                var result = await Task.Run(() => change.ResolveBlockedOperationAsync(operation, resume, CreateUiProgress(), _fileLogger,
                    (paths, token) => ConfirmSimpleFolderFilesAsync(paths, token, dialog), cancellation.Token));
                details.Children.Clear();
                if (result is { Completion: LauncherUiCompletion.CommittedRefreshRequired })
                {
                    var message = RecordRelocationResumeFollowUp(operation.Selection!, result.FollowUpFailure);
                    LocationFeedback(dialog, feedback, message, persist: true);
                    return;
                }
                feedback.Text = resume ? "설치 작업을 완료했습니다. 설치 상태를 다시 확인합니다."
                    : "작업 기록을 정리했습니다. 설치 위치 변경을 다시 시도해 주세요.";
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            { LocationFeedback(dialog, feedback, "설치 작업을 중단했습니다."); return; }
            catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
            {
                var uiError = LauncherUiError.From(error);
                AppendLog($"[{uiError.SupportId}] 설치 작업: {uiError.Code}", true);
                LocationFeedback(dialog, feedback, $"{uiError.Message} 지원 ID: {uiError.SupportId}");
                return;
            }
            finally
            {
                dialog.Closed -= OnClosed;
                _viewModel.WorkflowStage = LauncherWorkflowStage.None;
                FinishUiOperation();
            }
            if (resume && dialog.IsVisible)
            {
                dialog.Close();
                await RefreshInstallStatusCoreAsync(suppressDialog: true);
            }
        }

        bool CanResolve()
        {
            if (!dialog.IsVisible || _running || _trayExitPending) return false;
            try { if (selectionMatches()) return true; }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { }
            details.Children.Clear();
            feedback.Text = "선택한 배포가 바뀌었습니다. 설치 위치 창을 다시 열어 주세요.";
            return false;
        }
    }

    internal string RecordRelocationResumeFollowUp(ReleaseSelection release, LauncherUiPostCommitFailure? failure)
    {
        var (error, message) = RelocationResumeFollowUp(failure);
        var context = new LauncherUiOperationContext(false, release.ProjectId, release.Environment, release.Channel,
            release.Platform, "exact", release.Version, release);
        _pendingRelocationResume = new(ConfigPath, context, error, $"{release.Version} · {message}");
        _readOnlyRecoveryFollowUp = true;
        PresentRelocationResumeFollowUp(_pendingRelocationResume);
        AppendLog($"[{error.SupportId}] 설치 작업 후 확인: {error.Code}", true);
        return _pendingRelocationResume.Message;
    }

    private void PresentRelocationResumeFollowUp(PendingRelocationResume pending)
    {
        var context = pending.Context;
        _presentation.BeginFollowUp(pending.RepairRequired ? $"{context.RequestedVersion} 복구 필요"
            : $"{context.RequestedVersion} 설치 작업 완료 · 상태 재확인 필요");
        _presentation.Retry = new(LauncherUiOperation.Check, context.ProjectId, context.Environment, context.Channel,
            "exact:" + context.RequestedVersion, context.Selection);
        SetErrorDetails(pending.Error);
        _installLocationNotice = pending.RepairRequired
            ? $"{context.RequestedVersion} 설치 파일을 복구해 주세요. 지원 ID: {pending.Error.SupportId}" : pending.Message;
    }

    private async Task<bool> RefreshPendingRelocationResumeAsync(bool repair = false)
    {
        if (_pendingRelocationResume is not { } pending) return false;
        if (_running || _trayExitPending || _windowClosed) return true;

        var context = pending.Context;
        var project = _viewModel.ProjectsForProfile().FirstOrDefault(item => item.ProjectId == context.ProjectId);
        var token = _projectCardLifetime.Token;
        _running = true;
        SetBusy(true);
        try
        {
            if (_configurationError is not null || project is null ||
                !SafePath.FileSystemComparer.Equals(ConfigPath, pending.ConfigPath))
                throw new InvalidOperationException("완료한 작업의 런처 설정을 다시 열어 주세요.");

            var result = await ReadRelocationResumeStatusAsync(project, pending, token);
            if (!IsCurrentRelocationResume(pending)) return true;
            if (result.Status.UpdateRequired && repair && pending.RepairRequired)
            {
                _viewModel.RequireRuntimeQuiescent(result.Runtime);
                var confirmed = await ShowConfirmationAsync("설치 파일 복구",
                    SettingsPanel(KeyValue("복구할 버전", context.RequestedVersion!)), "파일 복구");
                if (!confirmed || !IsCurrentRelocationResume(pending)) return true;

                using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var originalState = _viewModel.GeneralState;
                StartCancellableUiOperation(cancellation);
                LauncherUiOperationResult repaired;
                try
                {
                    result.Config.SimpleSourceMatch = SimpleInstallSourceMatch.Exact;
                    repaired = await _uiBackend.ExecuteAsync(context, result.Config, repair: true, launch: false,
                        CreateUiProgress(), _fileLogger, cancellation.Token);
                }
                finally
                {
                    _viewModel.GeneralState = originalState;
                    EndCancellableUiPhase();
                }
                context.Validate(repaired);
                if (!IsCurrentRelocationResume(pending)) return true;
                pending = _pendingRelocationResume = pending with { RepairRequired = false };
                if (repaired.Completion == LauncherUiCompletion.CommittedRefreshRequired || cancellation.IsCancellationRequested)
                {
                    RecordRelocationResumeFollowUp(context.Selection!, repaired.FollowUpFailure);
                    return true;
                }
                PresentRelocationResumeFollowUp(pending);
                result = await ReadRelocationResumeStatusAsync(project, pending, token);
                if (!IsCurrentRelocationResume(pending)) return true;
            }
            if (result.Status.UpdateRequired)
            {
                _pendingRelocationResume = pending with { RepairRequired = true };
                PresentRelocationResumeFollowUp(_pendingRelocationResume);
                return true;
            }
            _pendingRelocationResume = null;
            _readOnlyRecoveryFollowUp = false;
            _installLocationNotice = null;
            _presentation.Retry = null;
            if (DisplaySelectionContext().Selection == context.Selection)
                ApplyUiResultState(result);
            _presentation.Complete($"{context.RequestedVersion} 설치 상태 확인 완료", showCompletion: false);
        }
        catch (Exception error) when (error is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
        {
            if (ReferenceEquals(pending, _pendingRelocationResume) && !_windowClosed)
            {
                PresentRelocationResumeFollowUp(pending);
                if (repair) _installLocationNotice += " " + (error is OperationCanceledException
                    ? "파일 복구를 중단했습니다." : LauncherUiError.From(error).Message);
                AppendLog($"[{pending.Error.SupportId}] 설치 작업 후 확인: {LauncherFailure.Code(error)}", true);
            }
        }
        finally { FinishUiOperation(); }
        return true;
    }

    private bool IsCurrentRelocationResume(PendingRelocationResume pending) =>
        ReferenceEquals(pending, _pendingRelocationResume) && !_windowClosed &&
        SafePath.FileSystemComparer.Equals(ConfigPath, pending.ConfigPath);

    private async Task<LauncherUiOperationResult> ReadRelocationResumeStatusAsync(ProjectUiConfig project,
        PendingRelocationResume pending, CancellationToken token)
    {
        var context = pending.Context;
        var config = await RunProjectConfig(project, context, readOnly: true, token: token);
        var result = await _uiBackend.CheckAsync(context, config, CreateUiProgress(), token);
        context.Validate(result);
        if (result is not { Completion: LauncherUiCompletion.Checked, Status.IsInstalled: true,
                Runtime.State: RuntimeState.Quiescent or RuntimeState.Running } ||
            result.Status.InstalledVersion != context.RequestedVersion)
            throw new InvalidDataException("완료한 버전의 설치 상태를 확인할 수 없습니다.");
        if (result.Config.SimpleLayout is { } layout)
            SimpleInstallLayout.RequireExactRelease(layout.ReadInstallation(layout.Root)?.Release, context.Selection);
        return result;
    }

    internal static (LauncherUiError Error, string Message) RelocationResumeFollowUp(LauncherUiPostCommitFailure? failure)
    {
        var error = LauncherUiError.From(failure?.Error ?? new AgentOperationException("status-refresh-required",
            Guid.NewGuid().ToString("N"), "설치 상태를 다시 확인해 주세요."));
        var guidance = failure?.Stage == "OperationArchive"
            ? "이전 작업 기록을 정리하지 못했습니다. 설치 상태를 다시 확인한 뒤 기록을 확인해 주세요."
            : "설치 상태를 다시 확인해 주세요.";
        return (error, $"설치 작업을 완료했습니다. {guidance} 지원 ID: {error.SupportId}");
    }
}
