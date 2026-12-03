using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

public static partial class Program
{
    private static LauncherStartupOptions DiscoverStartup(string[] args) =>
        LauncherStartupOptions.Discover(GuiArgs(args), baseDirectory: LauncherUpdateStartup.BaseDirectory);

    [SupportedOSPlatform("windows")]
    private static int ShowWindowsStartupFailure(Exception error, string[]? args)
    {
        const string title = "DT Launcher 시작 오류";
        const uint errorIcon = 0x10;
        const uint okCancel = 1;
        const int ok = 1;
        var failure = LauncherUiError.From(error);
        CrashReporter.Report(error, "gui-startup:" + failure.SupportId);
        if (error is LauncherConfigActivationException)
        {
            MessageBox(IntPtr.Zero, "요청한 설정으로 런처 창을 열지 못했습니다. 알림 영역의 런처를 완전히 종료한 뒤 원하는 바로가기를 다시 실행하세요." +
                $"\n\n지원 ID: {failure.SupportId}\nCtrl+C로 안내를 복사할 수 있습니다.", title, errorIcon);
            return 1;
        }

        LauncherStartupOptions? startup = null;
        try { if (args is not null) startup = DiscoverStartup(args); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { }
        var guidance = startup?.ConfigExists == true
            ? $"{failure.Message}\n설정과 연결을 진단하려면 확인을 누르세요."
            : $"{failure.Message}\n바로가기에서 지정한 런처 설정 또는 실행 파일 옆의 화면 설정을 확인하세요.";
        var response = MessageBox(IntPtr.Zero, $"{guidance}\n\n지원 ID: {failure.SupportId}\nCtrl+C로 안내를 복사할 수 있습니다.",
            title, errorIcon | (startup?.ConfigExists == true ? okCancel : 0));
        if (response == ok && startup?.ConfigExists == true)
        {
            string diagnostic;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var report = LauncherDoctor.RunAsync(startup.ConfigPath, online: true, cancellationToken: timeout.Token)
                    .GetAwaiter().GetResult();
                report = report with { LauncherUpdate = LauncherUpdateDiagnostics.ReadForDoctorAsync(
                    LauncherUpdateStartup.BaseDirectory, startup.ConfigPath, timeout.Token).GetAwaiter().GetResult() };
                diagnostic = DoctorPresentation.FormatText(report);
            }
            catch (Exception ex)
            {
                var diagnosisFailure = LauncherUiError.From(ex);
                CrashReporter.Report(ex, "gui-startup-doctor:" + diagnosisFailure.SupportId);
                diagnostic = $"{diagnosisFailure.Message}\n지원 ID: {diagnosisFailure.SupportId}";
            }
            MessageBox(IntPtr.Zero, diagnostic, "DT Launcher 시작 진단", errorIcon);
        }
        return 1;
    }

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBox(IntPtr owner, string text, string title, uint type);
}
