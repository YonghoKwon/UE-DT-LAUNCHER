namespace UeDtLauncher;

public static partial class Program
{
    private static int CreateShortcuts(string[] args)
    {
        if (args.Length != 3 || !args[0].Equals("create", StringComparison.OrdinalIgnoreCase) ||
            !args[1].Equals("--config", StringComparison.OrdinalIgnoreCase))
            throw new CliArgumentException("shortcuts create --config <설정 파일>을 사용하세요.");

        var result = WindowsIntegration.CreateLauncherShortcuts(args[2]);
        foreach (var path in result.Paths) Console.WriteLine($"런처 바로가기: {path}");
        if (result.Failures.Count == 0) return 0;
        WriteShortcutFailures(result.Failures, Console.Error, ShortcutDiagnosticRoot());
        return 1;
    }

    internal static string? ShortcutDiagnosticRoot()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(localData) ? null : Path.Combine(localData, "UE-DT Launcher", "diagnostics");
    }

    internal static void WriteShortcutFailures(IReadOnlyList<LauncherShortcutFailure> failures, TextWriter errors, string? logRoot)
    {
        var supportId = Guid.NewGuid().ToString("N");
        // The result supplies fixed codes instead of filesystem exception messages or user paths.
        CrashReporter.Report(new IOException(string.Join(", ", failures.Select(failure => $"{failure.Location}/{failure.Code}"))),
            "shortcuts-create:" + supportId, logRoot);
        foreach (var failure in failures)
        {
            var next = failure.Code switch
            {
                "unsupported-platform" => "Windows PC에서 이 명령을 실행하세요.",
                "launcher-unavailable" => "설치된 런처 실행 파일에서 이 명령을 다시 실행하세요.",
                "shortcut-launcher-upgrade-required" => "고정 경로의 런처를 최신 설치본 또는 portable 배포본으로 갱신한 뒤 바로가기를 다시 만드세요.",
                "not-configured" or "configuration-invalid" => "--config에 등록을 완료한 런처 설정 파일을 지정하세요.",
                "shortcut-conflict" => "같은 이름의 기존 바로가기를 확인한 뒤 이 명령을 다시 실행하세요.",
                _ => "현재 사용자의 바탕화면 및 시작 메뉴 폴더 접근 권한을 확인한 뒤 다시 실행하세요."
            };
            errors.WriteLine($"ERROR [{failure.Code}] 바로가기에 필요한 위치를 확인하세요 ({failure.Location}). 다음 조치: {next} 지원 ID: {supportId}");
        }
    }
}
