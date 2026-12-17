using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using System.IO.Compression;
using System.Text.Json;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private DateTimeOffset _errorTime;
    private string _errorStage = "확인";
    private bool _errorDetailsExpanded;
    private (LauncherUiOperationContext Context, GeneralSupportDiagnostic Diagnostic)? _damageDiagnostic;

    private sealed record GeneralSupportDiagnostic(string Code, string Stage, string? SupportId, DateTimeOffset OccurredAt, string ComputerName);

    private bool SelectedInstallationDamaged => IsInstallationDamaged(_viewModel.ProjectStatus);
    private bool NormalRuntimeRunning => _viewModel.GeneralState == GeneralLauncherState.RuntimeBlocked &&
        _installState == LauncherDashboardViewModel.RunningLabel;

    private static bool IsInstallationDamaged(ManagedProjectStatus? projectStatus) => projectStatus is
        { IsInstalled: true, UpdateRequired: true } status &&
        string.Equals(status.InstalledVersion, status.AvailableVersion, StringComparison.OrdinalIgnoreCase);

    private string GeneralActionText() => _viewModel.GeneralState switch
    {
        GeneralLauncherState.Checking => "상태 확인 중",
        GeneralLauncherState.NotInstalled => "설치",
        GeneralLauncherState.UpdateAvailable when SelectedInstallationDamaged => "문제 해결",
        GeneralLauncherState.UpdateAvailable when LowerRecommendation() is { } recommendation && !RecommendationExplained(recommendation) => "권장 버전 변경 안내",
        GeneralLauncherState.UpdateAvailable => "업데이트",
        GeneralLauncherState.Working => "작업 중",
        _ => _viewModel.PrimaryActionText
    };

    private string GeneralStateDetail() => _viewModel.GeneralState switch
    {
        GeneralLauncherState.Checking => "배포와 설치 상태를 확인하고 있습니다.",
        GeneralLauncherState.NotInstalled => "처음 설치합니다. 설치를 마치면 실행 버튼을 눌러 프로그램을 시작할 수 있습니다.",
        GeneralLauncherState.UpdateAvailable when SelectedInstallationDamaged => "일부 파일이 손상됐습니다. 문제 해결은 손상된 파일만 다시 받습니다.",
        GeneralLauncherState.UpdateAvailable when LowerRecommendation() is not null => "현재 권장 버전이 이전 설치 기록보다 낮습니다.",
        GeneralLauncherState.UpdateAvailable => "업데이트를 마치면 실행 버튼을 눌러 프로그램을 시작할 수 있습니다.",
        GeneralLauncherState.Working => "요청한 작업을 진행하고 있습니다.",
        _ => _installDetail
    };

    private void ShowInstallationNotice(LauncherUiOperationResult result)
    {
        if (!IsDeveloper && (result.Selection?.Version ?? result.Status.InstalledVersion) is { } version)
            _presentation.InstallationNotice = $"{_selectedProject.DisplayName} {version} 설치를 마쳤습니다.";
    }

    private void SetErrorDetails(LauncherUiError error)
    {
        _presentation.ErrorCode = error.Code;
        _presentation.SupportId = error.SupportId;
        _errorTime = DateTimeOffset.Now;
        _errorStage = _presentation.CurrentStage;
        _errorDetailsExpanded = false;
    }

    internal static string SupportInfo(string? supportId, DateTimeOffset time) =>
        $"런처 버전: {LauncherBuildInfo.Version} ({LauncherBuildInfo.Edition})\n{DeviceNameLabel}: {Environment.MachineName}\n지원 ID: {(LauncherUiError.IsSupportTag(supportId) ? supportId : "없음")}\n시각: {time:yyyy-MM-dd HH:mm:ss zzz}";

    private TextBlock CopyFeedback(string id)
    {
        var feedback = Identify(Txt("", LauncherVisualTokens.FontBody, false), id, "");
        feedback.IsVisible = false;
        AutomationProperties.SetLiveSetting(feedback, AutomationLiveSetting.Polite);
        feedback.PropertyChanged += (_, args) =>
        {
            if (args.Property != TextBlock.TextProperty) return;
            feedback.IsVisible = !string.IsNullOrEmpty(feedback.Text);
            AutomationProperties.SetName(feedback, feedback.Text);
        };
        return feedback;
    }

    internal static async Task CopySupportTextAsync(IClipboard? clipboard, TextBlock feedback, string text, string objectLabel)
    {
        try
        {
            if (clipboard is null) throw new InvalidOperationException();
            await clipboard.SetTextAsync(text);
            feedback.Text = $"{objectLabel} 복사했습니다.";
        }
        catch
        {
            feedback.Text = $"{objectLabel} 복사할 수 없습니다. 다시 시도해 주세요.";
        }
    }

    private GeneralSupportDiagnostic CurrentSupportDiagnostic()
    {
        if (_presentation.ErrorCode is { } code)
            return new(code, _errorStage, _presentation.SupportId, _errorTime, Environment.MachineName);
        if (_viewModel.GeneralState == GeneralLauncherState.RuntimeBlocked)
            return new("runtime-blocked", "확인", null, DateTimeOffset.Now, Environment.MachineName);

        var context = DisplaySelectionContext();
        if (_damageDiagnostic is { } existing && existing.Context == context) return existing.Diagnostic;
        var diagnostic = new GeneralSupportDiagnostic("damaged-installation", "확인", Guid.NewGuid().ToString("N"),
            DateTimeOffset.Now, Environment.MachineName);
        _damageDiagnostic = (context, diagnostic);
        return diagnostic;
    }

    private Control GeneralErrorDetails()
    {
        var diagnostic = CurrentSupportDiagnostic();
        var capturedInfo = SupportInfo(diagnostic.SupportId, diagnostic.OccurredAt);
        var feedback = CopyFeedback("error-copy-feedback");
        var copy = EnterpriseButton("지원 정보 복사", "copy-support-info", async (_, _) =>
        {
            await CopySupportTextAsync(PresentationWindow.Clipboard, feedback, capturedInfo, "지원 정보를");
        });
        var details = new StackPanel { Spacing = 8 };
        details.Children.Add(Identify(Muted($"오류 코드 {diagnostic.Code} · 단계 {diagnostic.Stage}", 14), "safe-error-details", "오류 코드와 발생 단계"));
        details.Children.Add(Identify(Muted(capturedInfo, 14), "safe-support-info", "지원 정보"));
        details.Children.Add(EnterpriseButton("로그 ZIP 저장", "save-error-logs", async (_, _) =>
        {
            try
            {
                var folder = LauncherSlotPaths.Writable(Path.Combine(Path.GetDirectoryName(LauncherUiPreferences.DefaultPath)!, "support"));
                await Task.Run(() =>
                {
                    Directory.CreateDirectory(folder);
                    var path = Path.Combine(folder, $"launcher-logs-{Guid.NewGuid():N}.zip");
                    using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
                    using var output = archive.CreateEntry("support.json").Open();
                    JsonSerializer.Serialize(output, diagnostic, JsonFiles.Options);
                });
                SetStatus("지원 로그 ZIP을 사용자 지원 폴더에 저장했습니다.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { SetStatus("지원 로그 ZIP을 저장하지 못했습니다. 저장 공간과 접근 권한을 확인해 주세요."); }
        }, icon: LauncherIconKind.Log));
        var expander = Identify(ScaleHeader(new Expander { Header = "자세히", Content = details, IsExpanded = _errorDetailsExpanded }),
            "error-details", "오류 자세히 보기");
        var content = new StackPanel { Spacing = 8, Children = { copy, feedback, expander } };
        var command = _configurationError is null ? null : ConfigurationExample();
        if (command is not null)
        {
            command.IsVisible = expander.IsExpanded;
            content.Children.Add(command);
        }
        expander.PropertyChanged += (_, args) =>
        {
            if (args.Property != Expander.IsExpandedProperty) return;
            _errorDetailsExpanded = expander.IsExpanded;
            if (command is not null) command.IsVisible = expander.IsExpanded;
        };
        return Card(content);
    }

    private TextBox ConfigurationExample() => Identify(new TextBox
    {
        Text = "UeDtLauncher.exe sample-config --mode managed-client --project-id <프로젝트ID> --output launcher.config.json",
        IsReadOnly = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 14 * _preferences.TextScale, MinHeight = 72
    }, "configuration-example", "관리형 화면 설정 생성 명령 예시");
}
