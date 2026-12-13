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
                diagnostic = RunStartupDiagnostic(startup.ConfigPath, LauncherUpdateStartup.BaseDirectory, TimeSpan.FromSeconds(20));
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

    internal static string RunStartupDiagnostic(string configPath, string baseDirectory, TimeSpan timeoutDuration,
        Func<CancellationToken, Task<DoctorReport>>? runDoctor = null)
    {
        using var timeout = new CancellationTokenSource(timeoutDuration);
        // Run async diagnostics on a worker thread so callers on an Avalonia UI SynchronizationContext never deadlock.
        return Task.Run(async () =>
        {
            var report = await (runDoctor?.Invoke(timeout.Token) ??
                LauncherDoctor.RunAsync(configPath, online: true, cancellationToken: timeout.Token)).ConfigureAwait(false);
            report = report with
            {
                LauncherUpdate = await LauncherUpdateDiagnostics.ReadForDoctorAsync(
                    baseDirectory, configPath, timeout.Token).ConfigureAwait(false)
            };
            return DoctorPresentation.FormatText(report);
        }, timeout.Token).GetAwaiter().GetResult();
    }

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBox(IntPtr owner, string text, string title, uint type);
}
