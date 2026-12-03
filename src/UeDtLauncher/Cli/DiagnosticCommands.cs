using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private static async Task<int> RunDoctorAsync(string[] args)
    {
        var summary = Has(args, "--summary");
        if (summary && Has(args, "--online"))
            throw new CliArgumentException("--summary는 로컬 조회입니다. --online을 빼고 실행하세요.");
        var format = Get(args, "--format") ?? (summary ? "text" : "json");
        if (format is not ("json" or "text"))
        {
            if (OperatingSystem.IsLinux())
                throw new CliArgumentException("doctor의 --format에 json 또는 text를 지정하세요.") { ExitCode = 1 };
            throw new ArgumentException("doctor --format must be json or text.");
        }
        var configPath = Get(args, "--config") ?? "launcher.config.json";
        var outputPath = Get(args, "--output");
        if (summary) return await RunDoctorSummaryAsync(configPath, format, outputPath);
        var online = Has(args, "--online");
        var (report, _) = await LauncherDoctor.RunWithConnectionAsync(configPath, online, null, default,
            validateDisplay: online && LauncherBuildInfo.Profile == "developer" ? LauncherBuildInfo.RequireClientRegistration : null);
        if (online)
            report = report with { LauncherUpdate = await LauncherUpdateDiagnostics.ReadForDoctorAsync(LauncherUpdateStartup.BaseDirectory, configPath) };
        var output = outputPath is null ? null : PrepareQueryOutput(outputPath, configPath,
            report.Checks.Any(check => check.Name == "config" && check.Success) ? await ReadClientDisplayAsync(configPath) : null);
        if (format == "text")
            await WriteQueryOutputAsync(output, writer => writer.WriteLine(DoctorPresentation.FormatText(report)));
        else
            await WriteQueryOutputAsync(output, writer =>
                writer.WriteLine(DiagnosticRedactor.Redact(JsonSerializer.Serialize(report, JsonFiles.Options))), json: true);
        return report.Healthy ? 0 : 1;
    }

    private static async Task<int> RunDiagnosticsAsync(string[] args)
    {
        var action = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal)) ?? "export";
        if (!action.Equals("export", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("diagnostics supports only the export action.");
        var configPath = Get(args, "--config") ?? "launcher.config.json";
        var output = Get(args, "--output") ?? $"launcher-diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip";
        Console.WriteLine("Diagnostics written: " + await DiagnosticsExporter.ExportAsync(configPath, output));
        return 0;
    }

}
