using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private static string EnrollmentProfilePath => Path.Combine(LauncherUpdateStartup.BaseDirectory, EnrollmentWizard.ProfileFileName);
    private string EnrollmentDirectory => ConfigPath + ".enrollment";
    private bool CanOpenEnrollment => OperatingSystem.IsWindows() && _configurationError is FileNotFoundException &&
        File.Exists(EnrollmentProfilePath);

    private Task OpenEnrollmentAsync() => OpenEnrollmentAsync(EnrollmentProfilePath);

    internal async Task OpenEnrollmentAsync(string profilePath, Func<string, string?>? finishShortcuts = null)
    {
        var dialog = new Window
        {
            Title = "이 PC 등록", Width = 580, SizeToContent = SizeToContent.Height,
            MaxHeight = 650, WindowStartupLocation = WindowStartupLocation.CenterOwner, RequestedThemeVariant = PresentationWindow.RequestedThemeVariant
        };
        var profileSummary = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var name = Identify(new TextBox { Watermark = "예: lab-pc01", MaxLength = 60 }, "enrollment-pc-name", "PC 이름");
        var status = Identify(new SelectableTextBlock { TextWrapping = TextWrapping.Wrap }, "enrollment-status", "등록 상태");
        var request = Identify(new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, IsVisible = false },
            "enrollment-request-path", "전달할 등록 요청 파일");
        var prepare = new Button { Content = "등록 요청 만들기", IsEnabled = false };
        var finish = new Button { Content = "등록 확인 및 진단", IsEnabled = false };
        Identify(prepare, "enrollment-prepare", "등록 요청 만들기");
        Identify(finish, "enrollment-finish", "등록 확인 및 진단");
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 12,
            Children = { profileSummary, new TextBlock { Text = "PC 이름" }, name, prepare, request, finish, status } };
        dialog.Content = new ScrollViewer { Content = panel };
        var sessionPath = Path.Combine(EnrollmentDirectory, EnrollmentWizard.SessionFileName);
        var confirmed = false;
        var busy = false;
        EnrollmentProfile? displayedProfile = null;
        dialog.Closing += (_, args) => args.Cancel = busy;

        async Task LoadAsync()
        {
            try
            {
                var profile = await EnrollmentWizard.ReadProfileAsync(profilePath);
                if (profile.Role != LauncherBuildInfo.Profile)
                {
                    status.Text = "이 런처에 맞는 일반 또는 개발자 등록 프로필을 관리자에게 요청하세요.";
                    return;
                }
                displayedProfile = profile;
                profileSummary.Text = $"{profile.ServerUrl}\n{profile.ProjectId} · {profile.Environment}/{profile.Channel}\n서명키 {profile.SigningKeyId}\nSHA-256 {profile.PublicKeySha256}\n사내 배포에서 받은 프로필인지 확인하세요.";
                if (File.Exists(sessionPath))
                {
                    var session = await EnrollmentWizard.ReadSessionAsync(sessionPath);
                    if (session.Profile != profile) throw new InvalidDataException("Enrollment profile changed.");
                    name.Text = session.Bundle.ClientId;
                    name.IsReadOnly = true;
                    ShowRequest(await EnrollmentWizard.PrepareAsync(profilePath, session.Bundle.ClientId, EnrollmentDirectory, displayedProfile));
                }
                else prepare.IsEnabled = true;
            }
            catch (Exception error) when (ExpectedError(error))
            { status.Text = "등록 프로필 또는 저장된 작업을 열 수 없습니다. 배포 파일과 쓰기 권한을 관리자에게 확인하세요."; }
        }

        void ShowRequest(EnrollmentPreparation result)
        {
            name.IsReadOnly = true;
            prepare.IsEnabled = false;
            request.Text = result.RequestPath;
            request.IsVisible = true;
            finish.IsEnabled = true;
            status.Text = result.HasObservation
                ? "표시된 공개 요청 파일만 관리자에게 전달한 뒤 등록을 확인하세요."
                : "표시된 공개 요청 파일을 전달하세요. 서버 관측 주소를 확인할 수 없어 관리자가 IP를 확인해야 합니다.";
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
            try { ShowRequest(await EnrollmentWizard.PrepareAsync(profilePath, name.Text?.Trim() ?? "", EnrollmentDirectory, displayedProfile)); }
            catch (CliArgumentException error) { status.Text = error.Message; prepare.IsEnabled = true; }
            catch (Exception error) when (ExpectedError(error))
            {
                status.Text = "요청을 만들 수 없습니다. PC 이름, 기존 등록 키와 폴더 쓰기 권한을 확인하세요.";
                prepare.IsEnabled = true;
            }
            finally { busy = false; }
        };
        finish.Click += async (_, _) =>
        {
            if (confirmed) { dialog.Close(); return; }
            finish.IsEnabled = false;
            busy = true;
            var close = false;
            status.Text = "배포 서버에서 등록과 권한을 확인 중입니다.";
            try
            {
                var result = await EnrollmentWizard.FinishAsync(profilePath, sessionPath, ConfigPath, displayedProfile, finishShortcuts);
                confirmed = result.Confirmed;
                if (confirmed)
                {
                    if (result.ShortcutNotice is { } notice)
                    {
                        status.Text = notice;
                        finish.Content = "계속";
                        finish.IsEnabled = true;
                    }
                    else close = true;
                }
                else
                {
                    var check = result.Doctor.Checks.FirstOrDefault(item => item.Name == "catalog-online");
                    status.Text = $"등록을 확인할 수 없습니다. {check?.NextAction ?? "관리자 등록과 사내망 연결을 확인한 뒤 다시 시도하세요."}\n진단 보고서 {result.ReportPath}";
                    finish.IsEnabled = true;
                }
            }
            catch (CliArgumentException error) { status.Text = error.Message; finish.IsEnabled = true; }
            catch (Exception error) when (ExpectedError(error))
            { status.Text = "등록을 완료할 수 없습니다. 기존 구성과 파일 쓰기 권한을 확인한 뒤 다시 시도하세요."; finish.IsEnabled = true; }
            finally { busy = false; }
            if (close) dialog.Close();
        };
        await dialog.ShowDialog(PresentationWindow);
        if (confirmed && !_windowClosed)
        {
            LoadConfig();
            Build();
            await RebindUserLoggerAsync();
            _startupInitialized = false;
            await InitializeStartupAsync();
            await ShowFirstRunGuideAsync();
        }
    }

    private static bool ExpectedError(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException or
        InvalidDataException or System.Text.Json.JsonException or System.Security.Cryptography.CryptographicException or InvalidOperationException;
}
