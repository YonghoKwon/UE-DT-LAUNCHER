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
        var copied = Txt("지원 ID", LauncherVisualTokens.FontCaption, false);
        var copy = EnterpriseButton("지원 ID 복사", "startup-copy-support-id", async (_, _) =>
        {
            try
            {
                if (PresentationWindow.Clipboard is not { } clipboard) throw new InvalidOperationException();
                await clipboard.SetTextAsync(supportId);
                copied.Text = $"지원 ID를 복사했습니다. {supportId}";
            }
            catch { copied.Text = $"지원 ID를 선택해 복사하세요. {supportId}"; }
        }, tracked: false);
        return Card(new StackPanel
        {
            Spacing = LauncherVisualTokens.SpaceSm,
            Children =
            {
                Txt("런처 시작을 확인해 주세요", LauncherVisualTokens.FontBody, true),
                Txt($"{guidance.Message} {guidance.NextAction}", LauncherVisualTokens.FontBody, false),
                copied,
                Identify(new TextBox { Text = supportId, IsReadOnly = true }, "startup-support-id", "시작 오류 지원 ID"),
                diagnose, copy
            }
        });
    }
}
