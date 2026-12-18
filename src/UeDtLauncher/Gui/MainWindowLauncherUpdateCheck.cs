using Avalonia.Automation;
using Avalonia.Controls;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    internal const string UpdateCheckLabel = "업데이트 확인";
    internal Func<string, CancellationToken, Task<Program.UpdateCheckResult>>? VerifyUpdateForTest { get; set; }
    private Window? _launcherUpdateCheck;
    private (string Path, Task<Program.UpdateCheckResult> Check)? _appliedCheck;
    private (string Path, Program.UpdateCheckResult Result)? _appliedTrayFailure;
    private bool _appliedCheckStarted;
    private static string LauncherReleaseVersion => LauncherBuildInfo.Version.Split('+', 2)[0];
    internal bool LauncherUpdateCheckAvailable => OperatingSystem.IsWindows() && !_config.IsManagedDeployment;
    private bool UpdateCheckReminderVisible => LauncherUpdateCheckAvailable &&
        LauncherReleaseVersion != (IsDeveloper ? _preferences.VerifiedDeveloperLauncherVersion :
            _preferences.VerifiedGeneralLauncherVersion);

    internal Task CheckAppliedLauncherUpdateAsync(bool inTray)
    {
        if (_appliedCheckStarted || !LauncherUpdateCheckAvailable) return Task.CompletedTask;
        _appliedCheckStarted = true;
        var path = ConfigPath;
        var token = _trayLifetime.Token;
        var check = VerifyLauncherUpdateAsync(path, token, afterTrial: true);
        _appliedCheck = (path, check);
        if (!inTray) ShowLauncherUpdateCheck();
        return CompleteAppliedCheckAsync(path, check, token, inTray);
    }

    private Task<Program.UpdateCheckResult> VerifyLauncherUpdateAsync(string path, CancellationToken token, bool afterTrial = false)
    {
        var verify = VerifyUpdateForTest ?? ((target, cancellation) =>
            Program.VerifyCurrentUpdateAsync(target, cancellationToken: cancellation, waitForStartupLock: afterTrial));
        return Task.Run(() => verify(path, token), token);
    }

    private async Task CompleteAppliedCheckAsync(string path, Task<Program.UpdateCheckResult> check, CancellationToken token,
        bool inTray)
    {
        try
        {
            var result = await check;
            if (_windowClosed || !SafePath.FileSystemComparer.Equals(ConfigPath, path)) return;
            LogLauncherUpdateCheck(result);
            if (result.ExitCode == 0 && UpdateCheckReminderVisible)
                await RememberVerifiedLauncherVersionAsync(LauncherReleaseVersion);
            else if (result.ExitCode != 0 && inTray && _launcherUpdateCheck is null)
                _appliedTrayFailure = (path, result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error))
        {
            AppendLog("런처 업데이트 확인 결과를 저장하지 못했습니다.", true);
        }
        finally { _appliedCheck = null; }
    }

    private void LogLauncherUpdateCheck(Program.UpdateCheckResult result)
    {
        if (result.SupportId is { } checkId)
            AppendLog($"[{checkId}] 런처 업데이트 확인 · {result.Stage}");
    }

    private async Task RememberVerifiedLauncherVersionAsync(string version)
    {
        await LauncherUiPreferences.UpdateAsync(_preferencesPath, latest => IsDeveloper
            ? latest with { VerifiedDeveloperLauncherVersion = version }
            : latest with { VerifiedGeneralLauncherVersion = version });
        _preferences = IsDeveloper
            ? _preferences with { VerifiedDeveloperLauncherVersion = version }
            : _preferences with { VerifiedGeneralLauncherVersion = version };
        if (IsPresentationVisible) Build();
    }

    private Button LauncherUpdateCheckButton()
    {
        var label = UpdateCheckReminderVisible ? "새 버전 · " + UpdateCheckLabel : UpdateCheckLabel;
        var button = UpdateCheckReminderVisible
            ? PrimaryButton(label, (_, _) => ShowLauncherUpdateCheck(), 40)
            : SecondaryButton(label, (_, _) => ShowLauncherUpdateCheck(), 40);
        if (CompactStatusToolbar)
        {
            var foreground = ((TextBlock)button.Content!).Foreground!;
            button.Content = LauncherIconFactory.Create(LauncherIconKind.Check, 20, foreground);
            button.MinWidth = 40;
            button.Padding = new Avalonia.Thickness(8, 0);
            ToolTip.SetTip(button, label);
        }
        return Identify(button, "launcher-update-check", label);
    }

    internal void ShowLauncherUpdateCheck(bool requireFirstLaunchBase = false)
    {
        if (_launcherUpdateCheck is { } existing)
        {
            existing.Activate();
            return;
        }

        var path = ConfigPath;
        var applied = _appliedCheck is { } pending && SafePath.FileSystemComparer.Equals(pending.Path, path)
            ? pending.Check : null;
        if (!requireFirstLaunchBase && _appliedTrayFailure is { } failure)
        {
            _appliedTrayFailure = null;
            if (SafePath.FileSystemComparer.Equals(failure.Path, path)) applied = Task.FromResult(failure.Result);
        }
        var build = LauncherBuildInfo.Version.Split('+', 2);
        var commit = build.Length == 2 ? build[1] : "";
        var summary = Identify(Txt("업데이트 확인 중", 16, true), "launcher-update-check-summary", "업데이트 확인 결과");
        AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
        var slot = Txt("활성 슬롯 · 확인 중", 14, false);
        var online = Txt("온라인 연결 · 확인 중", 14, false);
        var action = Txt("", 14, false);
        var support = Identify(new TextBox { IsReadOnly = true },
            "launcher-update-check-support", "업데이트 확인 지원 ID");
        Window? dialog = null;
        var feedback = Txt("", 13, false);
        var copy = Identify(SecondaryButton("지원 ID 복사", async (_, _) =>
        {
            if (support.IsEffectivelyVisible && support.Text is { } id)
                await CopySupportTextAsync(dialog!.Clipboard, feedback, id, "지원 ID를");
        }, 40), "launcher-update-check-copy-support", "지원 ID 복사");
        var supportArea = new StackPanel { Spacing = 4, IsVisible = false,
            Children = { Txt("지원 ID", 13, true), support, copy, feedback } };
        var checkDetails = Identify(new TextBox { IsReadOnly = true },
            "launcher-update-check-detail-id", "업데이트 확인 지원 ID");
        var details = Identify(new Expander { Header = "자세히 · 업데이트 확인 지원 ID", Content = checkDetails,
            IsVisible = false }, "launcher-update-check-details", "업데이트 확인 자세히");
        void ShowCheckSupport(LauncherUpdateStartup.RecoveryStatus? recovery)
        {
            supportArea.IsVisible = support.Text is not null && recovery is { SupportId: null, Recheck: false, Unavailable: false };
            details.IsVisible = support.Text is not null && !supportArea.IsVisible && support.Text != recovery?.SupportId;
            if (!supportArea.IsVisible) feedback.Text = "";
            checkDetails.Text = support.Text;
        }
        var body = new StackPanel { Spacing = 12, Children =
        {
            summary, DeveloperKeyValue("런처 버전", build[0]), DeveloperKeyValue("커밋", commit.Length == 0 ? "확인할 수 없음" : commit),
            slot, online, action, supportArea
        } };
        var cancellation = new CancellationTokenSource();
        var finished = false;
        var showFirstRunGuideAfterClose = false;
        var close = Identify(SecondaryButton("닫기", (_, _) => dialog!.Close(), 40), "dialog-cancel", "닫기");
        dialog = AccessibleDialog(UpdateCheckLabel, body, close);
        _launcherUpdateCheck = dialog;
        dialog.Closed += async (_, _) =>
        {
            if (finished) cancellation.Dispose();
            else cancellation.Cancel();
            _launcherUpdateCheck = null;
            if (showFirstRunGuideAfterClose && SafePath.FileSystemComparer.Equals(ConfigPath, path))
                await ShowFirstRunGuideAsync();
        };
        dialog.Opened += async (_, _) =>
        {
            try
            {
                var result = await (applied?.WaitAsync(cancellation.Token) ?? VerifyLauncherUpdateAsync(path, cancellation.Token));
                if (cancellation.IsCancellationRequested) return;
                if (applied is null) LogLauncherUpdateCheck(result);
                if (!SafePath.FileSystemComparer.Equals(ConfigPath, path))
                {
                    summary.Text = "등록 설정이 변경됐습니다.";
                    slot.Text = "활성 슬롯 · 점검 결과 만료";
                    online.Text = "온라인 연결 · 점검 결과 만료";
                    action.Text = "창을 닫고 업데이트 확인을 다시 누르세요.";
                    return;
                }
                var isFirstLaunchPending = OperatingSystem.IsWindows() && WindowsFirstLaunch.IsPending(path) &&
                    (VerifyUpdateForTest is not null ||
                     EnrollmentWizard.IsWindowsUserConfiguration(path, LauncherUpdateStartup.BaseDirectory));
                var firstLaunchCompleted = false;
                if ((requireFirstLaunchBase || isFirstLaunchPending) && result.ExitCode == 0 && OperatingSystem.IsWindows())
                {
                    if (!WindowsFirstLaunch.CanCompleteAfterUpdateCheck(path, result))
                    {
                        if (requireFirstLaunchBase)
                        {
                            summary.Text = "기본 런처 상태를 다시 확인해 주세요.";
                            slot.Text = "기본 런처 · 확인 필요";
                            online.Text = "온라인 연결 · 확인 필요";
                            action.Text = "관리자에게 슬롯 상태와 지원 ID를 알려 주세요.";
                            support.Text = result.SupportId;
                            return;
                        }
                    }
                    else
                    {
                        try
                        {
                            WindowsFirstLaunch.Complete(path);
                            showFirstRunGuideAfterClose = true;
                            await LauncherUpdateStartup.OnFirstLaunchCompletedAsync(
                                path,
                                cancellation.Token,
                                isStillCurrent: () => !cancellation.IsCancellationRequested &&
                                                      SafePath.FileSystemComparer.Equals(ConfigPath, path));
                            if (cancellation.IsCancellationRequested || !SafePath.FileSystemComparer.Equals(ConfigPath, path))
                                return;
                            firstLaunchCompleted = true;
                            if (!UpdateCheckReminderVisible) Build();
                        }
                        catch (Exception error) when (FirstLaunchError(error))
                        {
                            summary.Text = "처음 설정을 완료하지 못했습니다.";
                            slot.Text = "기본 런처 · 확인";
                            online.Text = "온라인 연결 · 성공";
                            action.Text = "처음 설정을 다시 열고 업데이트 확인을 실행하세요.";
                            support.Text = ReportFirstLaunchFailure("first-launch-completion", error);
                            return;
                        }
                    }
                }
                summary.Text = result.ExitCode == 0 ? "확인 완료" : "확인 필요";
                AutomationProperties.SetName(summary, summary.Text);
                slot.Text = result.Slot switch
                {
                    "base" => "신규 설치 · 기본 런처 확인",
                    "verified" => $"활성 슬롯 · 검증 통과 ({result.CheckedVersion})",
                    "absent" => "활성 슬롯 · 없음 (기본 런처 실행 중)",
                    _ => "활성 슬롯 · 검증되지 않음"
                };
                online.Text = "온라인 연결 · " + (result.Doctor switch
                {
                    "ok" => "성공",
                    "attention" => "연결 성공, 등록 상태 확인 필요",
                    "failed" => "실패",
                    _ => "미실행"
                });
                action.Text = isFirstLaunchPending && !firstLaunchCompleted
                    ? result.Slot == "absent"
                        ? (OperatingSystem.IsWindows()
                            ? WindowsFirstLaunch.FormatApprovalMismatchIfPresent(LauncherUpdateStartup.BaseDirectory, Environment.ProcessPath, path)
                            : null) ?? "처음 설정에서 기본 런처 확인을 마친 뒤 업데이트 확인을 다시 실행하세요."
                        : "처음 설정이 아직 완료되지 않았습니다. 기본 런처 확인과 온라인 연결을 점검한 뒤 처음 설정에서 다시 시도하세요."
                    : result.NextAction ?? (result.ExitCode switch
                    {
                        0 => firstLaunchCompleted ? "처음 설정을 모두 마쳤습니다. 이 창을 닫고 메인 화면에서 3D 앱을 설치하거나 실행하세요." : "",
                        3 or 4 => "관리자에게 등록 설정과 런처 폴더 확인을 요청하세요.",
                        5 when result.Slot == "absent" => "승인 ZIP으로 배치한 기본 런처와 등록 바로가기를 확인하세요.",
                        5 => "같은 바로가기로 런처를 완전히 종료한 뒤 다시 시작하세요.",
                        _ => "지원 담당자에게 런처 버전과 지원 ID를 알려 주세요."
                    });
                support.Text = result.SupportId;
                if (result.ExitCode == 0 && UpdateCheckReminderVisible && applied is null)
                {
                    try
                    {
                        await RememberVerifiedLauncherVersionAsync(build[0]);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        action.Text = "확인 결과를 저장하지 못했습니다. 사용자 설정 폴더의 권한을 확인하세요.";
                    }
                }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            finally
            {
                finished = true;
                if (cancellation.IsCancellationRequested) cancellation.Dispose();
                else
                {
                    if (LauncherRecoveryPanel(path, ShowCheckSupport) is { } recovery) body.Children.Add(recovery);
                    else ShowCheckSupport(new(""));
                    body.Children.Add(details);
                }
            }
        };
        dialog.Show(PresentationWindow);
    }
}
