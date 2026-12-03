using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

[CollectionDefinition("CLI output review", DisableParallelization = true)]
public sealed class CliOutputReviewCollection;

[Collection("CLI output review")]
public sealed class CliOutputReviewTests
{
    [Fact]
    public async Task UnknownCommandDoesNotEchoArbitraryInput()
    {
        var (code, output, error) = await CaptureAsync("secret-marker/unknown-command");
        Assert.Equal(1, code);
        Assert.DoesNotContain("secret-marker", error);
        Assert.DoesNotContain("secret-marker", output);
        if (OperatingSystem.IsLinux())
        {
            Assert.Empty(output);
            Assert.Contains("--help", Assert.Single(Lines(error)));
        }
    }

    [Fact]
    public async Task InvalidBaseUrlWarningDoesNotEchoCredentialsOrPaths()
    {
        var (_, _, error) = await CaptureAsync("generate-manifest", "--package-dir", "missing-review-package", "--base-url",
            "ftp://secret-marker:password@host/path", "--entry-point", "app.exe");
        Assert.DoesNotContain("secret-marker", error);
    }

    [Theory]
    [InlineData("run", "--no-launch")]
    [InlineData("doctor", "--format text")]
    public async Task LinuxCommandHelpShowsUsageAndSafeExampleFirst(string command, string exampleOption)
    {
        if (!OperatingSystem.IsLinux()) return;
        var (code, output, error) = await CaptureAsync(command, "--help");
        Assert.Equal(0, code);
        Assert.Empty(error);
        Assert.StartsWith($"사용법: UeDtLauncher {command} ", output);
        Assert.Contains($"예: UeDtLauncher {command} --config ./launcher.config.json {exampleOption}", output);
        Assert.DoesNotContain("upload --zip", output);
    }

    [Theory]
    [InlineData(1, "scheduled-check")]
    [InlineData(2, "scheduled-check", "--config")]
    public async Task LinuxMissingOptionKeepsExitCodeAndOutputsSeparateActionAndSupportId(int expected, params string[] args)
    {
        if (!OperatingSystem.IsLinux()) return;
        var (code, output, error) = await CaptureAsync(args);
        Assert.Equal(expected, code);
        Assert.Empty(output);
        Assert.Collection(Lines(error),
            cause => { Assert.StartsWith("ERROR [configuration-invalid]", cause); Assert.Contains("--config", cause); },
            action => Assert.StartsWith("다음 조치: --help", action),
            support => Assert.Matches("^지원 ID: [a-f0-9]{32}$", support));
    }

    [Fact]
    public async Task LinuxDoctorJsonRemainsAStandaloneDocumentWithItsOriginalFailureExit()
    {
        if (!OperatingSystem.IsLinux()) return;
        var (code, output, error) = await CaptureAsync("doctor", "--config",
            Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"), "--format", "json");
        Assert.Equal(1, code);
        Assert.Empty(error);
        using var document = JsonDocument.Parse(output);
        Assert.False(document.RootElement.GetProperty("healthy").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(document.RootElement.GetProperty("supportId").GetString()));
    }

    [Fact]
    public async Task DoctorSummaryProjectsOnlyVisibleUnfinishedWorkAndLeavesStateUntouched()
    {
        var root = Path.Combine(Path.GetTempPath(), "summary-" + Guid.NewGuid().ToString("N"));
        var config = Path.Combine(root, "설정.json");
        var state = Path.Combine(root, ".state", "operations");
        var visible = Guid.NewGuid().ToString("N");
        var completed = Guid.NewGuid().ToString("N");
        var malformed = Guid.NewGuid().ToString("N");
        const string secret = "secret-marker-summary";
        try
        {
            await JsonFiles.WriteAsync(config, new LauncherConfig
            {
                InstallDir = "새 설치", ManifestUrl = "http://127.0.0.1/" + secret,
                LaunchArguments = [secret], ClientProfile = LauncherBuildInfo.Profile
            });
            var owner = RuntimeIdentities.Current();
            var registry = new OperationRegistry(state);
            using (registry.Begin(visible, owner, null)) { }
            using (var operation = registry.Begin(completed, owner, null)) operation.Finish(committed: true);
            await File.WriteAllTextAsync(Path.Combine(state, malformed + ".json"), secret);
            var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
            var (code, output, error) = await CaptureAsync("doctor", "--summary", "--config", config, "--format", "json");
            Assert.Equal(1, code); // The corrupt record makes the summary incomplete.
            Assert.Empty(error);
            Assert.DoesNotContain(secret, output);
            using var document = JsonDocument.Parse(output);
            var report = document.RootElement;
            Assert.True(report.GetProperty("configReadable").GetBoolean());
            Assert.True(report.GetProperty("operationListIncomplete").GetBoolean());
            Assert.Contains("새 설치", report.GetProperty("installLocation")[0].GetString());
            var unfinished = Assert.Single(report.GetProperty("unfinishedOperations").EnumerateArray());
            Assert.Equal(visible, unfinished.GetProperty("id").GetString());
            Assert.Equal("Interrupted", unfinished.GetProperty("phase").GetString());
            Assert.Equal(2, unfinished.EnumerateObject().Count());
            Assert.Equal(before.Keys.Order(), Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order());
            foreach (var item in before) Assert.Equal(item.Value, await File.ReadAllBytesAsync(item.Key));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task DoctorSummaryDoesNotInspectManagedState()
    {
        var root = Path.Combine(Path.GetTempPath(), "summary-" + Guid.NewGuid().ToString("N"));
        var config = Path.Combine(root, "managed.json");
        try
        {
            await JsonFiles.WriteAsync(config, new LauncherConfig
            {
                DeploymentMode = "managed-agent", InstallDir = "secret-install", StateRootDir = "secret-state",
                ClientProfile = LauncherBuildInfo.Profile
            });
            var (code, output, error) = await CaptureAsync("doctor", "--summary", "--config", config, "--format", "json");
            Assert.Equal(0, code);
            Assert.Empty(error);
            Assert.DoesNotContain("secret-", output);
            using var document = JsonDocument.Parse(output);
            Assert.Equal("managed", document.RootElement.GetProperty("update").GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("installLocation").ValueKind);
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("unfinishedOperations").ValueKind);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static string[] Lines(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    private static async Task<(int Code, string Output, string Error)> CaptureAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var previousOutput = Console.Out;
        var previousError = Console.Error;
        try
        {
            Console.SetOut(output);
            Console.SetError(error);
            var code = await Program.MainAsync(args);
            return (code, output.ToString(), error.ToString());
        }
        finally { Console.SetOut(previousOutput); Console.SetError(previousError); }
    }
}
