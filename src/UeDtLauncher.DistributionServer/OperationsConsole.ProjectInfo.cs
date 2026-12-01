namespace UeDtLauncher.Distribution;

public sealed partial class OperationsConsole
{
    private async Task ProjectInformationAsync(CancellationToken token)
    {
        var action = await ChooseAsync("프로젝트 정보 조회 show · 변경 set · 해제 unset · 되돌리기 rollback", token);
        if (action is not ("show" or "set" or "unset" or "rollback")) return;
        var project = await PromptAsync("프로젝트 ID (빈 줄 취소)", token);
        if (string.IsNullOrWhiteSpace(project)) return;
        var args = new List<string> { action, "--project", project };
        if (action == "set")
        {
            foreach (var (flag, label) in new[]
            {
                ("--display-name", "새 표시 이름"), ("--hero", "hero 파일 경로"), ("--thumbnail", "thumbnail 파일 경로")
            })
            {
                var value = await PromptAsync(label + " (유지하려면 빈 줄)", token);
                if (value is null) return;
                if (value.Length != 0) args.AddRange([flag, value]);
            }
            if (args.Count == 3) return;
        }
        if (action == "unset")
        {
            var field = await PromptAsync("해제 필드 display-name · hero · thumbnail (전체는 빈 줄)", token);
            if (field is null) return;
            if (field.Length != 0) args.AddRange(["--field", field]);
        }
        await ProjectInfoCommand.RunAsync(settings, args.ToArray(), input, output, interactive, token, prompt);
    }
}
