using System.Globalization;

namespace UeDtLauncher;

internal static class LogCleanupCommand
{
    internal const string Help = "log clean --config <경로> [--yes] [--keep <개수>] · 로그 삭제 미리보기와 확인";

    internal sealed record Options(string Config, bool Yes, int Keep);

    internal static Options Parse(string[] args)
    {
        if (args.FirstOrDefault() != "clean") throw new ArgumentException(Help);
        string? config = null;
        int? keep = null;
        var yes = false;
        for (var index = 1; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--config" when config is null && index + 1 < args.Length &&
                    !string.IsNullOrWhiteSpace(args[index + 1]) && !args[index + 1].StartsWith("--", StringComparison.Ordinal):
                    config = args[++index];
                    break;
                case "--keep" when keep is null && index + 1 < args.Length &&
                    int.TryParse(args[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0:
                    index++;
                    keep = count;
                    break;
                case "--yes" when !yes: yes = true; break;
                default: throw new ArgumentException(Help);
            }
        }
        return new(Path.GetFullPath(config ?? throw new ArgumentException(Help)), yes, keep ?? 20);
    }

    internal static async Task<int> RunAsync(string[] args, Func<Options, Task<LogFileCleanup.Preview>> preview,
        TextWriter? result = null)
    {
        result ??= Console.Out;
        try
        {
            if (args is ["--help"] or ["clean", "--help"] or ["clean", "-h"])
            {
                result.WriteLine(Help);
                return 0;
            }
            var options = Parse(args);
            var plan = await preview(options);
            foreach (var line in plan.Lines()) Console.Error.WriteLine(line);
            if (plan.Count == 0)
            {
                result.WriteLine(new LogFileCleanup.Result(0, 0, plan.Kept, plan.Skipped));
                return 0;
            }
            if (!options.Yes)
            {
                if (Console.IsInputRedirected)
                {
                    result.WriteLine("FAIL reason=terminal-required log=-");
                    return 2;
                }
                Console.Error.Write("표시된 로그 파일을 삭제할까요? [y/N] ");
                Console.Error.Flush();
                if (!string.Equals(Console.ReadLine()?.Trim(), "y", StringComparison.OrdinalIgnoreCase))
                {
                    result.WriteLine(new LogFileCleanup.Result(0, 0, plan.Kept + plan.Count, plan.Skipped));
                    return 0;
                }
            }
            result.WriteLine(LogFileCleanup.Apply(plan));
            return 0;
        }
        catch (Exception error) when (LogFileCleanup.Inaccessible(error) ||
            error is System.Text.Json.JsonException or PlatformNotSupportedException or InvalidOperationException)
        {
            Console.Error.WriteLine(error switch
            {
                ArgumentException => Help,
                LogFileCleanup.BoundaryException boundary => boundary.Message,
                _ => "설정, 경로와 쓰기 권한 또는 진행 중인 작업을 확인하세요."
            });
            result.WriteLine("FAIL reason=log-clean log=-");
            return 1;
        }
    }
}
