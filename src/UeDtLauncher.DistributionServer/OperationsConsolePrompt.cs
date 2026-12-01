namespace UeDtLauncher.Distribution;

internal sealed class OperationsConsolePrompt(TextReader input, TextWriter output, bool color)
{
    internal bool InputEnded { get; private set; }

    internal async Task<string?> ReadAsync(CancellationToken token)
    {
        var answer = await input.ReadLineAsync(token);
        if (answer is null) InputEnded = true;
        return answer;
    }

    internal async Task<bool> ConfirmAsync(string action, string target, string effect, string expected,
        CancellationToken token, string unchanged = "변경하지 않았습니다.")
    {
        output.WriteLine("작업 · " + HumanText.Safe(action));
        output.WriteLine("대상 · " + HumanText.Safe(target));
        output.WriteLine("효과 · " + HumanText.Safe(effect));
        output.WriteLine("확인 입력 · " + HumanText.Safe(expected) + " (빈 줄 취소)");
        var answer = await ReadAsync(token);
        if (answer == expected) return true;
        var outcome = answer switch
        {
            null => "입력 종료",
            "" => "취소",
            _ => "확인 입력 불일치"
        };
        Warning($"{outcome} · {unchanged}");
        return false;
    }

    internal void Warning(string message) => output.WriteLine(color
        ? "\u001b[33m[주의]\u001b[0m " + message : "[주의] " + message);
}
