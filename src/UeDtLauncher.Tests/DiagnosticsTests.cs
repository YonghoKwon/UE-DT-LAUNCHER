using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public class DiagnosticsTests
{
    [Fact]
    public void LoggerRetainsOldRotationsInsideInstallationAndSavedLogs()
    {
        using var temp = new TempDirectory();
        var app = Path.Combine(temp.Path, "app");
        var config = new LauncherConfig { InstallDir = app };
        foreach (var directory in new[] { Path.Combine(app, "logs"), Path.Combine(temp.Path, "Saved", "Logs") })
        {
            Directory.CreateDirectory(directory);
            var old = Path.Combine(directory, "launcher-20000101.log");
            File.WriteAllText(old, "keep");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-40));
            var configPath = Path.Combine(Path.GetDirectoryName(directory)!, "launcher.config.json");
            File.WriteAllText(configPath, JsonSerializer.Serialize(config, JsonFiles.Options));
            _ = new FileLogger(directory, config, configPath);
            Assert.Equal("keep", File.ReadAllText(old));
        }
    }

    [Fact]
    public void LoggerPrunesClosedTodayRotationsOverBudget()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        using var temp = new TempDirectory();
        var directory = Path.Combine(temp.Path, "logs");
        if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(directory);
        else Directory.CreateDirectory(directory);
        var stem = $"launcher-{DateTime.Now:yyyyMMdd}";
        for (var index = 0; index < 21; index++)
        {
            var suffix = index == 0 ? "" : $"-{index:00}";
            var path = Path.Combine(directory, stem + suffix + ".log");
            using var file = OperatingSystem.IsWindows() ? WindowsPortableStorage.CreatePrivateLog(path) : File.Create(path);
            file.SetLength(10L * 1024 * 1024);
        }
        var config = new LauncherConfig();
        var configPath = Path.Combine(temp.Path, "launcher.config.json");
        File.WriteAllText(configPath, JsonSerializer.Serialize(config, JsonFiles.Options));
        _ = new FileLogger(directory, config, configPath);
        Assert.Equal(20, Directory.EnumerateFiles(directory, "launcher-*.log").Count());
    }

    [Fact]
    public void RequestProofsAndPrivateKeyJsonAreRedacted()
    {
        var input = "Signature: secret-proof\nSignature-Input: secret-input\nX-UE-DT-Challenge: secret-challenge\n" +
            "{\"privateKeyPem\":\"secret-private\",\"challenge\":\"secret-json-challenge\",\"signature\":\"secret-json-proof\"}";
        var redacted = DiagnosticRedactor.Redact(input);
        Assert.DoesNotContain("secret-", redacted);
        Assert.Contains("<redacted>", redacted);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var serialized = System.Text.Json.JsonSerializer.Serialize(new { path = profile + "/support" });
        Assert.DoesNotContain(System.Text.Json.JsonSerializer.Serialize(profile)[1..^1], DiagnosticRedactor.Redact(serialized));
    }
    [Fact]
    public void Redactor_RemovesBearerUrlCredentialsJsonSecretsAndUserProfile()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var input = $"Authorization: Bearer secret-token https://user:pass@example.com/a {{\"password\":\"pw\"}} {profile}\\file";

        var redacted = DiagnosticRedactor.Redact(input);

        Assert.DoesNotContain("secret-token", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("user:pass", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("\"pw\"", redacted, StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(profile)) Assert.DoesNotContain(profile, redacted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<redacted>", redacted);
    }

    [Fact]
    public void DiagnosticRedactor_MasksSensitiveJsonValuesOfEveryKind()
    {
        const string json = """{"passcode":91763,"items":[{"token":false,"password":null,"authorization":{"value":91361},"signature":[48173],"challenge":"sensitive"}],"timestamp":42}""";
        using var document = JsonDocument.Parse(DiagnosticRedactor.Redact(json));
        var root = document.RootElement;
        Assert.Equal("<redacted>", root.GetProperty("passcode").GetString());
        foreach (var field in root.GetProperty("items")[0].EnumerateObject())
            Assert.Equal("<redacted>", field.Value.GetString());
        Assert.Equal(42, root.GetProperty("timestamp").GetInt32());
        Assert.Equal("""stderr: {"passcode":"<redacted>","signature":"<redacted>","count":42}""",
            DiagnosticRedactor.Redact("""stderr: {"passcode":-1.6e+5,"signature":false,"count":42}"""));
    }

    [Fact]
    public void FileLogger_WritesHumanAndStructuredLogsWithoutSecrets()
    {
        using var temp = new TempDirectory();
        var logger = new FileLogger(temp.Path);

        logger.Log(LauncherLogLevel.Error, "Auth", "Bearer secret-token failed", eventId: "auth.failed", operationId: "op-1");

        var human = File.ReadAllText(logger.CurrentLogPath);
        var json = File.ReadAllText(logger.CurrentJsonLogPath);
        Assert.Contains("auth.failed", json);
        Assert.Contains("op-1", json);
        Assert.Contains("Error", human);
        Assert.Contains(" UTC=", human);
        using var document = JsonDocument.Parse(json);
        var utc = DateTimeOffset.Parse(document.RootElement.GetProperty("timestampUtc").GetString()!);
        Assert.Equal(TimeSpan.Zero, utc.Offset);
        Assert.StartsWith(FileLogger.Timestamp(utc), human);
        Assert.DoesNotContain("secret-token", human);
        Assert.DoesNotContain("secret-token", json);
    }

    [Fact]
    public void CrashReporter_WritesSanitizedLocalReport()
    {
        using var temp = new TempDirectory();
        CrashReporter.Install(temp.Path);

        var path = CrashReporter.Report(new InvalidOperationException("Bearer crash-secret failed"), "test");

        Assert.NotNull(path);
        var report = File.ReadAllText(path!);
        Assert.Contains("InvalidOperationException", report);
        Assert.DoesNotContain("crash-secret", report);
        using var json = JsonDocument.Parse(report);
        Assert.Equal(BuildVersion, json.RootElement.GetProperty("launcherVersion").GetString());
    }

    [Fact]
    public async Task Doctor_RecordsBuildVersionWhenAgentIsUnavailable()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "launcher.config.json");
        await JsonFiles.WriteAsync(path, new LauncherConfig { DeploymentMode = "managed-agent", ProjectId = "demo" });
        const string endpointVariable = "UE_DT_AGENT_ENDPOINT";
        var previous = Environment.GetEnvironmentVariable(endpointVariable);
        var endpointName = "ud-" + Guid.NewGuid().ToString("N");
        var endpoint = OperatingSystem.IsWindows() ? endpointName : Path.Combine(Path.GetTempPath(), endpointName);
        try
        {
            Environment.SetEnvironmentVariable(endpointVariable, endpoint);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var report = await LauncherDoctor.RunAsync(path, online: false, deadline.Token);
            Assert.False(report.Healthy);
            Assert.Contains(report.Checks, check => check.Name == "agent" && check.Code == "service-unavailable");
            Assert.Equal(BuildVersion, report.LauncherVersion);
        }
        finally
        {
            Environment.SetEnvironmentVariable(endpointVariable, previous);
        }
    }

    [Fact]
    public async Task DiagnosticsExport_CreatesSanitizedSupportBundle()
    {
        using var temp = new TempDirectory();
        var configPath = Path.Combine(temp.Path, "launcher.config.json");
        var logDir = Path.Combine(temp.Path, "logs");
        await JsonFiles.WriteAsync(configPath, new LauncherConfig
        {
            ProjectId = "diagnostics-test",
            InstallDir = "app",
            StateRootDir = ".state",
            LogDir = "logs"
        });
        var logger = new FileLogger(logDir);
        logger.Log("Network", "Authorization: Bearer bundle-secret");
        var output = Path.Combine(temp.Path, "support.zip");

        await DiagnosticsExporter.ExportAsync(configPath, output);

        Assert.True(File.Exists(output));
        using var archive = ZipFile.OpenRead(output);
        Assert.Contains(archive.Entries, entry => entry.FullName == "doctor.json");
        Assert.Contains(archive.Entries, entry => entry.FullName == "config.sanitized.json");
        using (var doctorStream = archive.GetEntry("doctor.json")!.Open())
        using (var doctor = JsonDocument.Parse(doctorStream))
            Assert.Equal(BuildVersion, doctor.RootElement.GetProperty("launcherVersion").GetString());
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            Assert.DoesNotContain("bundle-secret", await reader.ReadToEndAsync());
        }
    }

    private static string BuildVersion => typeof(LauncherDoctor).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "uedt-diagnostics-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }
        public string Path { get; }
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); }
    }
}
