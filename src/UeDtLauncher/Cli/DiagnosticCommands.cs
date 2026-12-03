using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private static async Task<int> RunDoctorAsync(string[] args)
    {
        var format = Get(args, "--format") ?? "json";
        if (format is not ("json" or "text"))
        {
            if (OperatingSystem.IsLinux())
                throw new CliArgumentException("doctor의 --format에 json 또는 text를 지정하세요.") { ExitCode = 1 };
            throw new ArgumentException("doctor --format must be json or text.");
        }
        var configPath = Get(args, "--config") ?? "launcher.config.json";
        var online = Has(args, "--online");
        var (report, _) = await LauncherDoctor.RunWithConnectionAsync(configPath, online, null, default,
            validateDisplay: online && LauncherBuildInfo.Profile == "developer" ? LauncherBuildInfo.RequireClientRegistration : null);
        if (online)
            report = report with { LauncherUpdate = LauncherUpdateDiagnostics.Read(LauncherUpdateStartup.BaseDirectory, configPath) };
        if (format == "text") Console.WriteLine(DoctorPresentation.FormatText(report));
        else MachineStdout().WriteLine(DiagnosticRedactor.Redact(JsonSerializer.Serialize(report, JsonFiles.Options)));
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
