using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using System.Runtime.InteropServices;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private const string DeviceNameLabel = "장비 이름";
    private static string EnrollmentTitle => $"{LauncherDeviceNames.Client} 등록";
    private readonly string _enrollmentProfilePath;
    internal Action<string>? SelectEnrollmentRequestInExplorerForTest { get; init; }
    internal Action<string>? BindActivationConfiguration { get; set; }
    private bool CanOpenEnrollment => OperatingSystem.IsWindows() && _configurationError is FileNotFoundException &&
        (CanRunWindowsFirstLaunch || File.Exists(_enrollmentProfilePath));
    private bool RegistrationDeferred => !IsDeveloper && _startupOptions.ConfigSource == LauncherConfigSource.Missing &&
        CanOpenEnrollment;
    private bool MissingEnrollmentProfile => _configurationError is FileNotFoundException &&
        EnrollmentWizard.IsRegistrationProfileMissing(LauncherUpdateStartup.BaseDirectory, ConfigPath);

    private Task OpenEnrollmentAsync() => CanRunWindowsFirstLaunch
        ? OpenWindowsFirstLaunchAsync() : OpenEnrollmentAsync(_enrollmentProfilePath);

    internal async Task OpenEnrollmentAsync(string profilePath, Func<string, EnrollmentShortcuts>? finishShortcuts = null,
        bool firstLaunch = false)
    {
        var dialog = new Window
        {
            Title = EnrollmentTitle, Width = 580, SizeToContent = SizeToContent.Height,
            MaxHeight = 650, WindowStartupLocation = WindowStartupLocation.CenterOwner, RequestedThemeVariant = PresentationWindow.RequestedThemeVariant
        };
        var profileSummary = Identify(Txt("배포 대상을 확인하고 있습니다.", 15, true), "enrollment-target", "배포 대상");
        var profileDetails = new Expander { Header = "프로필 발급 출처 확인", IsVisible = false };
        var steps = new[] { Txt("1 요청 만들기", 15, true), Txt("2 관리자에게 전달", 15, false), Txt("3 등록 확인", 15, false) };
        var stepStatus = Identify(Muted("1 / 3 · 요청 만들기", 14), "enrollment-step", "현재 등록 단계");
        AutomationProperties.SetLiveSetting(stepStatus, AutomationLiveSetting.Polite);
        var nameLabel = new TextBlock { Text = DeviceNameLabel };
        var name = Identify(new TextBox { Watermark = "예: lab-pc01", MaxLength = 60 }, "enrollment-pc-name", DeviceNameLabel);
        var nameGuidance = Muted(EnrollmentWizard.NameGuidance, 13);
        var status = Identify(new SelectableTextBlock { TextWrapping = TextWrapping.Wrap }, "enrollment-status", "등록 상태");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var copyFeedback = Identify(Muted("", 14), "enrollment-copy-feedback", "경로 복사 결과");
        AutomationProperties.SetLiveSetting(copyFeedback, AutomationLiveSetting.Polite);
        var request = Identify(new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, IsVisible = false },
            "enrollment-request-path", "전달할 등록 요청 파일");
        var prepare = new Button { Content = "등록 요청 만들기", IsEnabled = false };
        var finish = new Button { Content = "전달 후 등록 확인", IsEnabled = false, IsVisible = false };
        const string resetLabel = "요청 다시 만들기";
        var reset = Identify(new Button { Content = resetLabel, IsVisible = false }, "enrollment-reset", resetLabel);
        var publish = Identify(new Button { Content = "공개 요청 파일 만들기", IsVisible = false }, "enrollment-publish", "공개 요청 파일 만들기");
        const string rejectionLabel = "서버 거절 결과 입력";
        var rejection = Identify(new Button { Content = rejectionLabel, IsVisible = false }, "enrollment-rejection", rejectionLabel);
        var copyRequest = Identify(SecondaryButton("요청 파일 경로 복사", async (_, _) => await CopyPathAsync(request.Text), 40),
            "enrollment-copy-request-path", "요청 파일 경로 복사");
        var openRequestFolder = Identify(new Button { Content = "폴더 열기", IsVisible = false },
            "enrollment-open-request-folder", "공개 요청 파일이 선택된 폴더 열기");
        var report = Identify(new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, IsVisible = false },
            "enrollment-report-path", "진단 보고서 경로");
        var copyReport = Identify(SecondaryButton("진단 보고서 경로 복사", async (_, _) => await CopyPathAsync(report.Text), 40),
            "enrollment-copy-report-path", "진단 보고서 경로 복사");
        copyRequest.IsVisible = copyReport.IsVisible = false;
        Identify(prepare, "enrollment-prepare", "등록 요청 만들기");
        Identify(finish, "enrollment-finish", "전달 후 등록 확인");
        var stepList = new WrapPanel { Children = { steps[0], steps[1], steps[2] } };
        foreach (var label in steps) label.Margin = new Thickness(0, 0, 18, 0);
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 12,
            Children = { profileSummary, profileDetails, stepList, stepStatus, nameLabel, name, nameGuidance, prepare, request,
                openRequestFolder, copyRequest, publish, finish, rejection, reset, status, report, copyReport, copyFeedback } };
        dialog.Content = new ScrollViewer { Content = panel };
        var output = ConfigPath;
        var directory = output + ".enrollment";
        var sessionPath = Path.Combine(directory, EnrollmentWizard.SessionFileName);
        var confirmed = false;
        var busy = false;
        EnrollmentProfile? displayedProfile = null;
        EnrollmentPreparation? displayedRequest = null;
        string? verifiedRejection = null;
        dialog.Closing += (_, args) => args.Cancel = busy;

        void ShowStep(int step)
        {
            stepStatus.Text = step switch
            {
                1 => "1 / 3 · 요청 만들기",
                2 => "2 / 3 · 관리자에게 전달",
                _ => "3 / 3 · 등록 확인"
            };
            for (var index = 0; index < steps.Length; index++)
                steps[index].FontWeight = index == step - 1 ? FontWeight.Bold : FontWeight.Normal;
        }

        void FinishLabel(string text)
        {
            finish.Content = text;
            AutomationProperties.SetName(finish, text);
        }

        void ShowReport(string? path)
        {
            report.Text = path;
            report.IsVisible = copyReport.IsVisible = path is not null;
        }

        async Task CopyPathAsync(string? path)
        {
            try
            {
                if (path is null || dialog.Clipboard is not { } clipboard) throw new InvalidOperationException();
                await clipboard.SetTextAsync(path);
                copyFeedback.Text = "파일 경로를 복사했습니다.";
            }
            catch { copyFeedback.Text = "파일 경로를 복사할 수 없습니다. 표시된 경로를 선택해 복사하세요."; }
        }

        openRequestFolder.Click += async (_, _) =>
        {
            if (busy || !OperatingSystem.IsWindows() || request.Text is not { } path) return;
            openRequestFolder.IsEnabled = false;
            try
            {
                await Task.Run(() =>
                {
                    if (SelectEnrollmentRequestInExplorerForTest is { } select) select(path);
                    else if (OperatingSystem.IsWindows()) WindowsIntegration.SelectFileInExplorer(path);
                });
                if (request.Text == path) copyFeedback.Text = "요청 파일이 선택된 폴더를 열었습니다.";
            }
            catch (Exception error) when (ExpectedError(error) || error is COMException or System.ComponentModel.Win32Exception)
            {
                if (request.Text == path)
                    copyFeedback.Text = "폴더를 열 수 없습니다. [요청 파일 경로 복사]를 눌러 주세요.";
            }
            finally { openRequestFolder.IsEnabled = true; }
        };

        async Task LoadAsync()
        {
            try
            {
                if (OperatingSystem.IsWindows() && _startupOptions.ConfigSource == LauncherConfigSource.Missing)
                {
                    output = EnrollmentWizard.WindowsUserConfiguration(LauncherUpdateStartup.BaseDirectory);
                    directory = output + ".enrollment";
                    sessionPath = Path.Combine(directory, EnrollmentWizard.SessionFileName);
                    var stored = ReadDisplayConfig(output).Error;
                    if (stored is null)
                    {
                        status.Text = "현재 사용자 계정에 등록된 설정이 있습니다.";
                        FinishLabel("등록된 설정 열기");
                        finish.IsEnabled = finish.IsVisible = true;
                        return;
                    }
                    if (stored is not FileNotFoundException) throw stored;
                }
                var profile = await EnrollmentWizard.ReadProfileAsync(profilePath);
                displayedProfile = profile;
                profileSummary.Text = $"배포 대상 · {profile.ProjectId} · {profile.Environment}/{profile.Channel}\n{profile.ServerUrl}";
                profileDetails.Content = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap,
                    Text = $"서명 키 {profile.SigningKeyId}\nSHA-256 {profile.PublicKeySha256}\n관리자가 알려 준 공개키 SHA-256 지문과 대조하세요." };
                profileDetails.IsVisible = true;
                profileDetails.IsExpanded = firstLaunch;
                if (File.Exists(sessionPath))
                {
                    var session = await EnrollmentWizard.ReadSessionAsync(sessionPath);
                    if (session.Profile != profile) throw new InvalidDataException("Enrollment profile changed.");
                    name.Text = session.Bundle.ClientId;
                    name.IsReadOnly = true;
                    var prepared = await EnrollmentWizard.PrepareAsync(profilePath, session.Bundle.ClientId, directory, displayedProfile,
                        publishRequest: false);
                    string? previousReport;
                    try { previousReport = await EnrollmentWizard.PreviousFailedReportPathAsync(session, output, prepared.RequestSha256); }
                    finally { ShowRequest(prepared); }
                    if (session.Confirmed) reset.IsVisible = rejection.IsVisible = false;
                    if (previousReport is not null)
                    {
                        ShowStep(3);
                        ShowReport(previousReport);
                        FinishLabel("등록 다시 확인");
                        status.Text = "이전 등록을 확인하지 못했습니다. 관리자의 승인과 사내망 연결을 확인한 뒤 다시 확인하세요.";
                    }
                }
                else if (await EnrollmentWizard.ReadInterruptedResetAsync(profile, sessionPath) is { } interrupted)
                    ShowRequest(interrupted);
                else prepare.IsEnabled = true;
            }
            catch (CliArgumentException error) { status.Text = error.Message; }
            catch (Exception error) when (ExpectedError(error))
            { status.Text = "등록 프로필 또는 저장된 작업을 열 수 없습니다. 배포 파일과 쓰기 권한을 관리자에게 확인하세요."; }
        }

        void ShowRequest(EnrollmentPreparation result)
        {
            displayedRequest = result;
            copyFeedback.Text = "";
            name.Text = result.ClientName;
            name.IsReadOnly = true;
            prepare.IsEnabled = prepare.IsVisible = false;
            nameGuidance.IsVisible = false;
            var canDeliver = result.Published && !result.InterruptedReset;
            request.Text = canDeliver ? result.RequestPath : null;
            request.IsVisible = copyRequest.IsVisible = canDeliver;
            openRequestFolder.IsVisible = canDeliver && OperatingSystem.IsWindows();
            finish.IsEnabled = finish.IsVisible = canDeliver;
            publish.IsVisible = !result.Published && !result.InterruptedReset;
            rejection.IsVisible = result.Published;
            reset.IsVisible = true;
            ShowStep(canDeliver ? 2 : 1);
            status.Text = result.InterruptedReset
                ? result.Published ? "초기화가 중단됐습니다. 서버 거절 결과를 다시 입력한 뒤 초기화를 마치세요."
                    : "초안 초기화가 중단됐습니다. 요청 다시 만들기를 눌러 마치세요."
                : !result.Published
                ? $"{DeviceNameLabel}을 확인한 뒤 [공개 요청 파일 만들기]를 누르세요. 파일을 만들기 전에는 [요청 다시 만들기]로 이름을 바꿀 수 있습니다."
                : result.HasObservation
                ? "표시된 공개 요청 파일(.enroll.json)을 관리자에게 전달하세요. 승인 안내를 받으면 [전달 후 등록 확인]을 누르세요."
                : "공개 요청 파일(.enroll.json)을 관리자에게 전달하세요. 서버 관측 주소가 없어 관리자가 IP를 확인해야 합니다. 승인 안내를 받으면 [전달 후 등록 확인]을 누르세요.";
        }

        dialog.Opened += async (_, _) =>
        {
            busy = true;
            try { await LoadAsync(); }
            finally { busy = false; }
        };
        prepare.Click += async (_, _) =>
        {
            prepare.IsEnabled = false;
            busy = true;
            try
            {
                if (firstLaunch && OperatingSystem.IsWindows())
                    WindowsFirstLaunch.ValidateLocation(LauncherUpdateStartup.BaseDirectory, Environment.ProcessPath!);
                var clientName = name.Text?.Trim() ?? "";
                name.Text = clientName;
                if (OperatingSystem.IsWindows() && EnrollmentWizard.IsWindowsUserConfiguration(output, LauncherUpdateStartup.BaseDirectory))
                    WindowsPortableStorage.EnsurePrivateDirectory(Path.GetDirectoryName(output)!);
                if (firstLaunch && OperatingSystem.IsWindows())
                    await WindowsFirstLaunch.RememberProfileAsync(output, profilePath);
                ShowRequest(await EnrollmentWizard.PrepareAsync(profilePath, clientName, directory, displayedProfile,
                    publishRequest: false));
            }
            catch (WindowsFirstLaunchLocationException error) { status.Text = error.Message; prepare.IsEnabled = true; }
            catch (CliArgumentException error) { status.Text = error.Message; prepare.IsEnabled = true; }
            catch (Exception error) when (ExpectedError(error))
            {
                status.Text = $"요청을 만들 수 없습니다. {DeviceNameLabel}, 기존 등록 키와 폴더 쓰기 권한을 확인하세요.";
                prepare.IsEnabled = true;
            }
            finally { busy = false; }
        };
        publish.Click += async (_, _) =>
        {
            if (busy || displayedRequest is not { Published: false } draft) return;
            busy = true;
            try
            {
                if (firstLaunch && OperatingSystem.IsWindows())
                    WindowsFirstLaunch.ValidateLocation(LauncherUpdateStartup.BaseDirectory, Environment.ProcessPath!);
                ShowRequest(await EnrollmentWizard.PrepareAsync(profilePath, draft.ClientName, directory, displayedProfile));
            }
            catch (WindowsFirstLaunchLocationException error) { status.Text = error.Message; }
            catch (CliArgumentException error) { status.Text = error.Message; }
            catch (Exception error) when (ExpectedError(error))
            { status.Text = "공개 요청 파일을 만들 수 없습니다. 폴더 권한을 확인한 뒤 다시 시도하세요."; }
            finally { busy = false; }
        };
        rejection.Click += async (_, _) =>
        {
            if (busy || confirmed || displayedProfile is null || displayedRequest is not { } previous) return;
            busy = true;
            try
            {
                var reason = Identify(new TextBox { Watermark = "관리자가 보내 준 UE-DT-ENROLLMENT-REJECTED 결과 한 줄", MaxLength = 4096 },
                    "enrollment-rejection-reason", rejectionLabel);
                if (!await ShowConfirmationAsync(rejectionLabel, reason, "사유 표시", ownerOverride: dialog)) return;
                verifiedRejection = null;
                var result = EnrollmentWizard.ReadRejection(displayedProfile, previous.RequestSha256, reason.Text ?? "");
                verifiedRejection = result.CanReset ? reason.Text : null;
                status.Text = result.CanReset
                    ? $"{result.Reason}\n‘{resetLabel}’를 눌러 새 이름을 입력하세요."
                    : $"{result.Reason}\n먼저 등록 확인을 실행하거나 현재 등록 상태를 관리자에게 확인하세요.";
            }
            catch (CliArgumentException error) { status.Text = error.Message; }
            finally { busy = false; }
        };
        reset.Click += async (_, _) =>
        {
            if (busy || confirmed || displayedProfile is null || displayedRequest is not { } previous) return;
            if (previous.Published && verifiedRejection is null)
            {
                status.Text = previous.InterruptedReset ? "초기화를 마치려면 서버 거절 결과를 다시 입력하세요."
                    : "먼저 등록 확인을 실행하세요. 거절됐다면 관리자가 보낸 서버 거절 결과를 입력하세요.";
                if (previous.InterruptedReset) rejection.Focus();
                else finish.Focus();
                return;
            }
            busy = true;
            try
            {
                var answer = Identify(new TextBox { MaxLength = 1, Watermark = "y" },
                    "enrollment-reset-confirmation", "초기화 확인");
                var confirmation = new StackPanel { Spacing = 10, Children = { Txt(EnrollmentWizard.ResetConfirmation, 14, false), answer } };
                if (!await ShowConfirmationAsync("등록 요청 초기화", confirmation, "초기화", ownerOverride: dialog) ||
                    answer.Text != "y") return;
                await EnrollmentWizard.ResetAsync(profilePath, sessionPath, output, previous.RequestSha256, verifiedRejection);
                if (firstLaunch && OperatingSystem.IsWindows())
                    await WindowsFirstLaunch.ClearRememberedProfileAsync(output);
                displayedRequest = null;
                verifiedRejection = null;
                name.Text = request.Text = copyFeedback.Text = "";
                name.IsReadOnly = false;
                nameGuidance.IsVisible = true;
                request.IsVisible = copyRequest.IsVisible = openRequestFolder.IsVisible = publish.IsVisible =
                    finish.IsVisible = rejection.IsVisible = reset.IsVisible = false;
                prepare.IsVisible = prepare.IsEnabled = true;
                FinishLabel("전달 후 등록 확인");
                ShowReport(null);
                ShowStep(1);
                status.Text = $"이전 요청을 초기화했습니다. 새 {DeviceNameLabel}을 입력하세요.";
                name.Focus();
            }
            catch (CliArgumentException error) { status.Text = error.Message; }
            catch (Exception error) when (ExpectedError(error))
            {
                status.Text = "이전 요청을 초기화할 수 없습니다. 파일이 열려 있거나 권한 문제가 있는지 확인하세요.";
                try
                {
                    if (await EnrollmentWizard.ReadInterruptedResetAsync(displayedProfile, sessionPath) is { } interrupted)
                    {
                        ShowRequest(interrupted);
                        ShowReport(null);
                    }
                }
                catch (Exception refreshError) when (ExpectedError(refreshError) || refreshError is CliArgumentException) { }
            }
            finally { busy = false; }
        };
        finish.Click += async (_, _) =>
        {
            if (busy) return;
            if (confirmed) { dialog.Close(); return; }
            if (displayedRequest is null)
            {
                if (ReadDisplayConfig(output).Error is not null)
                {
                    status.Text = "등록된 설정을 읽을 수 없습니다. 이 계정의 설정과 바로가기를 확인하세요.";
                    return;
                }
                confirmed = true;
                dialog.Close();
                return;
            }
            finish.IsEnabled = false;
            busy = true;
            var close = false;
            ShowStep(3);
            ShowReport(null);
            copyFeedback.Text = "";
            status.Text = $"{LauncherDeviceNames.DistributionServer}에서 등록과 권한을 확인 중입니다.";
            try
            {
                if (firstLaunch && OperatingSystem.IsWindows())
                    WindowsFirstLaunch.ValidateLocation(LauncherUpdateStartup.BaseDirectory, Environment.ProcessPath!);
                var result = await EnrollmentWizard.FinishAsync(profilePath, sessionPath, output, displayedProfile,
                    firstLaunch ? _ => new EnrollmentShortcuts(null) : finishShortcuts ??
                        (path => EnrollmentWizard.CompleteWindowsShortcuts(path, disambiguateRegistration: true)),
                    displayedRequest.RequestSha256);
                confirmed = result.Confirmed;
                if (confirmed)
                {
                    reset.IsVisible = rejection.IsVisible = false;
                    if (result.ShortcutNotice is { } notice)
                    {
                        status.Text = notice;
                        FinishLabel("계속");
                        finish.IsEnabled = true;
                    }
                    else close = true;
                }
                else
                {
                    var check = result.Doctor.Checks.FirstOrDefault(item => item.Name == "catalog-online");
                    status.Text = $"등록을 확인할 수 없습니다. {check?.NextAction ?? "관리자 등록과 사내망 연결을 확인한 뒤 다시 시도하세요."}";
                    ShowReport(result.ReportPath);
                    finish.IsEnabled = true;
                }
            }
            catch (WindowsFirstLaunchLocationException error) { status.Text = error.Message; finish.IsEnabled = true; }
            catch (CliArgumentException error) { status.Text = error.Message; finish.IsEnabled = true; }
            catch (Exception error) when (ExpectedError(error))
            { status.Text = "등록을 완료할 수 없습니다. 기존 구성과 파일 쓰기 권한을 확인한 뒤 다시 시도하세요."; finish.IsEnabled = true; }
            finally
            {
                if (!confirmed) FinishLabel("등록 다시 확인");
                busy = false;
            }
            if (close) dialog.Close();
        };
        await dialog.ShowDialog(PresentationWindow);
        if (confirmed && !_windowClosed)
        {
            try { BindActivationConfiguration?.Invoke(output); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MarkError(new LauncherConfigActivationException(), "등록된 설정으로 창을 전환하지 못했습니다", showDialog: false);
                return;
            }
            _configDraft = output;
            if (_configPathBox is not null) _configPathBox.Text = output;
            LoadConfig();
            Build();
            await RebindUserLoggerAsync();
            _startupInitialized = false;
            if (firstLaunch)
            {
                await FinishWindowsFirstLaunchAsync(output);
                await InitializeStartupAsync();
                return;
            }
            await InitializeStartupAsync();
            await ShowFirstRunGuideAsync();
        }
    }

    private static bool ExpectedError(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException or
        InvalidDataException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException or InvalidOperationException;
}
