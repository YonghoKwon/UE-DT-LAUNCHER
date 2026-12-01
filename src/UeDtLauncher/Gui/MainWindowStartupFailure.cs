using Avalonia.Controls;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private string? _startupSupportId;
    private bool StartupFailureVisible => OperatingSystem.IsWindows() && _startupSupportId is not null &&
        _startupSupportId == _presentation.SupportId && _presentation.ErrorCode is not null;

    private void CaptureStartupFailure()
    {
        if (!OperatingSystem.IsWindows() || !LauncherUiError.IsSupportTag(_presentation.SupportId) ||
            _presentation.ErrorCode is not { } code) return;

        _startupSupportId = _presentation.SupportId;
        AppendLog($"[{_startupSupportId}] 시작 확인: {code}", true);
    }

    private Control StartupFailureCard()
    {
        var supportId = _startupSupportId!;
        var guidance = LauncherGuidance.For(_presentation.ErrorCode!);
        var diagnose = EnterpriseButton("진단 실행", "startup-diagnostics",
            (_, _) => ShowReadinessDialog(onlineOnOpen: _configurationError is null), tracked: false);
        var feedback = CopyFeedback("startup-copy-feedback");
        var copy = EnterpriseButton("지원 ID 복사", "startup-copy-support-id", async (_, _) =>
        {
            await CopySupportTextAsync(PresentationWindow.Clipboard, feedback, supportId, "지원 ID를");
        }, tracked: false);
        return Card(new StackPanel
        {
            Spacing = LauncherVisualTokens.SpaceSm,
            Children =
            {
                Txt("런처 시작을 확인해 주세요", LauncherVisualTokens.FontBody, true),
                Txt($"{guidance.Message} {guidance.NextAction}", LauncherVisualTokens.FontBody, false),
                Identify(new TextBox { Text = supportId, IsReadOnly = true }, "startup-support-id", "시작 오류 지원 ID"),
                diagnose, copy, feedback
            }
        });
    }
}
