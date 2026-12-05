using System.Text.Json;
using System.Text.Json.Nodes;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

public static partial class Program
{
    internal static readonly AsyncLocal<Func<Environment.SpecialFolder, Environment.SpecialFolderOption, string>?> DiagnosticFolderLookup = new();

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
        var explicitConfig = Get(args, "--config");
        var configPath = Path.GetFullPath(explicitConfig ?? DoctorDefaultConfig());
        var outputPath = Get(args, "--output");
        var missingConfig = EnrollmentWizard.IsMissingFile(configPath);
        var useEnrollmentLocation = explicitConfig is null && missingConfig;
        if (summary) return await RunDoctorSummaryAsync(configPath, format, outputPath, missingConfig, useEnrollmentLocation);
        var online = Has(args, "--online");
        var (report, _) = await LauncherDoctor.RunWithConnectionAsync(configPath, online, null, default,
            validateDisplay: online && LauncherBuildInfo.Profile == "developer" ? LauncherBuildInfo.RequireClientRegistration : null);
        if (online)
            report = report with { LauncherUpdate = await LauncherUpdateDiagnostics.ReadForDoctorAsync(LauncherUpdateStartup.BaseDirectory, configPath) };
        report = EnrollmentWizard.ExplainMissingProfile(report, LauncherUpdateStartup.BaseDirectory, configPath);
        LauncherConfig? display = null;
        if (report.Checks.Any(check => check.Name == "config" && check.Success))
        {
            try { display = await ReadClientDisplayAsync(configPath); }
            catch (Exception error) when (outputPath is null && LauncherUpdateStartup.Expected(error)) { }
        }
        var logDirectory = DiagnosisLogDirectory(configPath, display, useEnrollmentLocation);
        var output = PrepareDoctorOutput(outputPath, configPath, display, format, missingConfig);
        var savedReportPath = outputPath is null ? output?.Path : null;
        if (format == "text")
            await WriteQueryOutputAsync(output, writer =>
            {
                writer.WriteLine(DoctorPresentation.FormatText(report));
                if (logDirectory is not null) writer.WriteLine("로그 폴더 " + logDirectory);
                if (savedReportPath is not null) writer.WriteLine("저장한 파일 " + savedReportPath);
            }, alsoWriteStandardOutput: outputPath is null);
        else
            await WriteQueryOutputAsync(output, writer =>
            {
                var safeReport = JsonNode.Parse(DiagnosticRedactor.Redact(JsonSerializer.Serialize(report, JsonFiles.Options)))!.AsObject();
                safeReport["logDirectory"] = logDirectory;
                if (savedReportPath is not null) safeReport["savedReportPath"] = savedReportPath;
                writer.WriteLine(safeReport.ToJsonString(JsonFiles.Options));
            }, json: true, alsoWriteStandardOutput: outputPath is null);
        return report.Healthy ? 0 : 1;
    }

    private static async Task<int> RunDiagnosticsAsync(string[] args)
    {
        var action = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal)) ?? "export";
        if (!action.Equals("export", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("diagnostics supports only the export action.");
        var configPath = Get(args, "--config") ?? DoctorDefaultConfig();
        var requested = Get(args, "--output");
        var display = await ReadClientDisplayAsync(configPath);
        var output = PrepareDoctorOutput(requested, configPath, display, "zip", missingConfig: false);
        if (output is null) return 1;
        CheckQueryOutputPath(output.Path);
        Console.WriteLine("저장한 파일 " + await DiagnosticsExporter.ExportAsync(configPath, output.Path, createDirectory: false));
        return 0;
    }

    private static string DoctorDefaultConfig()
    {
        const string conventional = "launcher.config.json";
        if (!EnrollmentWizard.IsMissingFile(conventional)) return conventional;
        var startup = LauncherStartupOptions.Discover([], baseDirectory: LauncherUpdateStartup.BaseDirectory);
        if (startup.ConfigExists || !OperatingSystem.IsWindows()) return startup.ConfigPath;
        try { return EnrollmentWizard.WindowsUserConfiguration(LauncherUpdateStartup.BaseDirectory); }
        catch (UnauthorizedAccessException) { return startup.ConfigPath; }
    }

    internal static string? DiagnosisLogDirectory(string configPath, LauncherConfig? display, bool useEnrollmentLocation)
    {
        try
        {
            if (display is not null)
                return display.IsManagedDeployment ? Path.GetFullPath(ManagedClientContext.UserLogRoot(configPath)) :
                    LauncherPaths.ResolveConfigRelative(configPath, display.LogDir);
            return useEnrollmentLocation && OperatingSystem.IsWindows()
                ? Path.Combine(Path.GetDirectoryName(EnrollmentWizard.WindowsUserConfiguration(LauncherUpdateStartup.BaseDirectory))!, "logs")
                : null;
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error)) { return null; }
    }

    private static QueryOutput? PrepareDoctorOutput(string? requested, string configPath, LauncherConfig? display,
        string format, bool missingConfig)
    {
        if (requested is not null) return PrepareQueryOutput(requested, configPath, display, createDirectory: format == "zip");
        if (display is null && !missingConfig) return null;
        var extension = format == "text" ? "txt" : format;
        var file = $"launcher-diagnostics-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.{extension}";
        foreach (var folder in new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.MyDocuments })
        {
            var lookup = DiagnosticFolderLookup.Value ?? Environment.GetFolderPath;
            var parent = lookup(folder, Environment.SpecialFolderOption.DoNotVerify);
            if (!Path.IsPathFullyQualified(parent)) continue;
            try
            {
                return PrepareQueryOutput(Path.Combine(parent, "DT Launcher Diagnostics", file), configPath,
                    display, createDirectory: true, missingConfig: missingConfig);
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error)) { }
        }
        Console.Error.WriteLine("진단을 파일에 저장하지 못했습니다. --output에 설정 및 설치 폴더 밖의 쓰기 가능한 기존 폴더와 새 파일 이름을 지정하세요.");
        return null;
    }
}
