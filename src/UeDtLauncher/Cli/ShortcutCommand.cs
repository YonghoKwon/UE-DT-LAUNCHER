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

        var supportId = Guid.NewGuid().ToString("N");
        foreach (var failure in result.Failures)
        {
            var next = failure.Code switch
            {
                "unsupported-platform" => "Windows PC에서 이 명령을 실행하세요.",
                "launcher-unavailable" => "설치된 런처 실행 파일에서 이 명령을 다시 실행하세요.",
                "not-configured" or "configuration-invalid" => "--config에 등록을 완료한 런처 설정 파일을 지정하세요.",
                "shortcut-conflict" => "같은 이름의 기존 바로가기를 확인한 뒤 이 명령을 다시 실행하세요.",
                _ => "현재 사용자의 바탕화면 및 시작 메뉴 폴더 접근 권한을 확인한 뒤 다시 실행하세요."
            };
            Console.Error.WriteLine($"ERROR [{failure.Code}] 바로가기에 필요한 위치를 확인하세요 ({failure.Location}). 다음 조치: {next} 지원 ID: {supportId}");
        }
        return 1;
    }
}
