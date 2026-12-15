using System.Text.Json;
using System.Text.Json.Nodes;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

public static partial class Program
{
    internal static readonly AsyncLocal<Func<Environment.SpecialFolder, Environment.SpecialFolderOption, string>?> DiagnosticFolderLookup = new();

    private static async Task<int> RunDoctorAsync(string[] args)
    {
        if (Has(args, "--verify-install")) return await VerifyPortableInstallAsync(args);
        if (Has(args, "--update-folder")) return RunUpdateFolderDoctor(args);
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
        var firstPendingVerified = false;
        if (online)
        {
            var (update, verified) = await LauncherUpdateDiagnostics.ReadForDoctorAsync(
                LauncherUpdateStartup.BaseDirectory, configPath,
                verifyFirstPending: format == "text" && report.Checks.Any(check => check.Name == "config" && check.Success));
            report = report with { LauncherUpdate = update };
            firstPendingVerified = verified;
        }
        report = EnrollmentWizard.ExplainMissingProfile(report, LauncherUpdateStartup.BaseDirectory, configPath);
        LauncherConfig? display = null;
        if (report.Checks.Any(check => check.Name == "config" && check.Success))
        {
            try { display = await ReadClientDisplayAsync(configPath); }
            catch (Exception error) when (outputPath is null && LauncherUpdateStartup.Expected(error)) { }
        }
        var logDirectory = DiagnosisLogDirectory(configPath, display, useEnrollmentLocation);
        await WriteDoctorReportAsync(outputPath, configPath, display, format, missingConfig, (writer, savedReportPath) =>
        {
            if (format == "text")
            {
                writer.WriteLine(DoctorPresentation.FormatText(report));
                if (firstPendingVerified) writer.WriteLine(PortableLauncherUpdate.ReadyNotice);
                if (logDirectory is not null) writer.WriteLine("로그 폴더 " + logDirectory);
                if (savedReportPath is not null) writer.WriteLine("저장한 파일 " + savedReportPath);
            }
            else
            {
                var safeReport = JsonNode.Parse(DiagnosticRedactor.Redact(JsonSerializer.Serialize(report, JsonFiles.Options)))!.AsObject();
                safeReport["logDirectory"] = logDirectory;
                if (savedReportPath is not null) safeReport["savedReportPath"] = savedReportPath;
                writer.WriteLine(safeReport.ToJsonString(JsonFiles.Options));
            }
        });
        if (report.Healthy) return 0;
        if (OperatorTerminalLog.Enabled)
        {
            foreach (var check in report.Checks.Where(check => check.State == "failed"))
                OperatorTerminalLog.WriteFailure(AdoptionSingleLine(DiagnosticRedactor.Redact(
                    $"{check.Code ?? check.Name}: {check.Message}")));
        }
        return 1;
    }

    private static int RunUpdateFolderDoctor(string[] args)
    {
        if (args.Length != 1)
            throw new CliArgumentException("doctor --update-folder는 다른 옵션 없이 실행하세요.");
        if (!OperatingSystem.IsWindows())
            throw new CliArgumentException("doctor --update-folder는 Windows에서 사용할 수 있습니다.");
        var root = LauncherUpdateStartup.BaseDirectory;
        if (LauncherUpdateStartup.IsManagedRoot(root))
            throw new CliArgumentException("관리형 런처의 업데이트 권한은 관리자에게 문의하세요.");
        var folders = new PortableLauncherUpdate(root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile)
            .InspectWindowsUpdateFolders();
        var output = Console.Out;
        output.WriteLine(folders.Length == 0 ? "✅ 업데이트 폴더 권한 확인 완료" :
            "❌ 업데이트 폴더 권한 확인 실패\n" + LauncherUpdateFolderFailure.Format(folders));
        if (folders.Length > 0)
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            output.WriteLine(WindowsUpdateFolderInstructions.Format(root, identity.Name));
        }
        return folders.Length == 0 ? 0 : 1;
    }

    private static async Task<int> RunDiagnosticsAsync(string[] args)
    {
        var action = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal)) ?? "export";
        if (!action.Equals("export", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("diagnostics supports only the export action.");
        var configPath = Get(args, "--config") ?? DoctorDefaultConfig();
        var requested = Get(args, "--output");
        var display = await ReadClientDisplayAsync(configPath);
        string? saved = null;
        async Task SaveAsync(QueryOutput output)
        {
            using var guard = BindQueryOutputDirectory(output.Path);
            CheckQueryOutputPath(output.Path);
            saved = await DiagnosticsExporter.ExportAsync(configPath, output.Path, createDirectory: false);
        }
        if (requested is not null)
        {
            await SaveAsync(PrepareQueryOutput(requested, configPath, display, createDirectory: true)!);
        }
        else if (!await TrySaveDefaultDoctorOutputAsync(configPath, display, "zip", missingConfig: false, SaveAsync)) return 1;
        Console.WriteLine("저장한 파일 " + saved);
        return 0;
    }

    internal static string QueryDoctorConfigPath(string[] args) => Get(args, "--config") ?? DoctorDefaultConfig();

    private static string DoctorDefaultConfig()
    {
        var conventional = LauncherSlotPaths.Default("launcher.config.json");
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

    private static async Task WriteDoctorReportAsync(string? requested, string configPath, LauncherConfig? display,
        string format, bool missingConfig, Action<TextWriter, string?> write, bool allowDefault = true)
    {
        var json = format == "json";
        if (requested is not null)
        {
            await WriteQueryOutputAsync(PrepareQueryOutput(requested, configPath, display), writer => write(writer, null), json);
            return;
        }
        string? saved = null;
        if (allowDefault && await TrySaveDefaultDoctorOutputAsync(configPath, display, format, missingConfig, async output =>
            {
                using var buffer = new StringWriter();
                write(buffer, output.Path);
                var content = buffer.ToString();
                await SaveQueryOutputAsync(output, content);
                saved = content;
            }))
        {
            (json ? MachineStdout() : Console.Out).Write(saved);
            return;
        }
        await WriteQueryOutputAsync(null, writer => write(writer, null), json);
    }

    private static async Task<bool> TrySaveDefaultDoctorOutputAsync(string configPath, LauncherConfig? display,
        string format, bool missingConfig, Func<QueryOutput, Task> save)
    {
        if (display is null && !missingConfig) return false;
        var extension = format == "text" ? "txt" : format;
        var file = $"launcher-diagnostics-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.{extension}";
        foreach (var folder in new[] { Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.MyDocuments })
        {
            try
            {
                var parent = DiagnosticFolderLookup.Value is { } lookup
                    ? lookup(folder, Environment.SpecialFolderOption.DoNotVerify)
                    : OperatingSystem.IsLinux() && folder == Environment.SpecialFolder.LocalApplicationData
                        ? LinuxUserData.DataHome()
                        : Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
                if (!Path.IsPathFullyQualified(parent)) continue;
                var output = PrepareQueryOutput(Path.Combine(parent, "DT Launcher Diagnostics", file), configPath,
                    display, createDirectory: true, missingConfig: missingConfig)!;
                await save(output);
                return true;
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error)) { }
        }
        Console.Error.WriteLine("진단을 파일에 저장하지 못했습니다. --output에 설정 및 설치 폴더 밖의 쓰기 가능한 기존 폴더와 새 파일 이름을 지정하세요.");
        return false;
    }
}
