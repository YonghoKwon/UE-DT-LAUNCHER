using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class ConsoleStreamsTests : IDisposable
{
    private readonly string temporary = Path.Combine(Path.GetTempPath(), "console-stream-tests-" + Guid.NewGuid().ToString("N"));
    private static string Root
    {
        get
        {
            var path = new DirectoryInfo(AppContext.BaseDirectory);
            while (path is not null && !File.Exists(Path.Combine(path.FullName, "UeDtLauncher.sln"))) path = path.Parent;
            return path!.FullName;
        }
    }
    private static string Configuration => typeof(ConsoleStreamsTests).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
    private static string Harness => Path.Combine(Root, "tools/ConsoleStreamHarness/bin", Configuration, "net8.0/ConsoleStreamHarness.dll");
    internal static string Launcher => Path.Combine(Root, "src/UeDtLauncher/bin", typeof(Program).Assembly.GetName().Name!.EndsWith(".Developer") ? "Developer" : "General", Configuration, "net8.0", typeof(Program).Assembly.GetName().Name + ".exe");

    private async Task<(int Code, string Output, string Error)> RunAsync(string executable, IEnumerable<string> arguments, string? input = null)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = new UTF8Encoding(false, true), StandardErrorEncoding = new UTF8Encoding(false, true), StandardInputEncoding = new UTF8Encoding(false) };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        start.Environment["UE_DT_OUTPUT_ENCODING"] = "utf-8";
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        if (input is not null) await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await stdout.WaitAsync(timeout.Token), await stderr.WaitAsync(timeout.Token));
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            throw new TimeoutException("The owned console harness did not exit and close its redirected streams.");
        }
    }

    private static async Task AssertConsoleCaptureSucceeded(int code, string report)
    {
        var failure = report + ".failure";
        var diagnostic = File.Exists(failure) ? await File.ReadAllTextAsync(failure) : "No fixture diagnostic was written.";
        Assert.True(code == 0, $"Console capture exited with code {code}. {diagnostic}");
    }

    private static void AssertConsoleChildExited(JsonElement capture, int expectedExitCode, bool expectLauncherSignal = false)
    {
        Assert.Equal(expectedExitCode, capture.GetProperty("exitCode").GetInt32());
        if (expectLauncherSignal)
            Assert.True(capture.GetProperty("launcherExitSignaled").GetBoolean(), "PowerShell did not observe the launcher exit signal.");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("invalid")]
    [InlineData("closed")]
    public async Task UnusableStandardHandlesNeverReplaceExistingWriters(string kind)
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(temporary); var report = Path.Combine(temporary, "guard.json");
        var process = await RunAsync("dotnet", [Harness, "guard", kind, report]);
        Assert.Equal(0, process.Code);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report));
        Assert.True(json.RootElement.GetProperty("outputWriterPreserved").GetBoolean());
        Assert.True(json.RootElement.GetProperty("errorWriterPreserved").GetBoolean());
    }

    [Fact]
    public async Task ValidPipesKeepLosslessUtf8Korean()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(temporary); var report = Path.Combine(temporary, "pipe.json");
        var process = await RunAsync("dotnet", [Harness, "guard", "pipe", report]);
        Assert.Equal(0, process.Code);
        Assert.Equal("한글 출력\n", process.Output.Replace("\r\n", "\n"));
        Assert.Equal("한글 오류\n", process.Error.Replace("\r\n", "\n"));
    }

    [Theory]
    [InlineData("control", "--help", "CONSOLE_POSITIVE_CONTROL")]
    [InlineData("native", "--help", "UE-DT-LAUNCHER")]
    [InlineData("native", "--version", "<version>")]
    [InlineData("native", "unknown-review-command", "Unknown command")]
    [InlineData("powershell", "--help", "UE-DT-LAUNCHER")]
    [InlineData("powershell", "--version", "<version>")]
    [InlineData("powershell", "unknown-review-command", "Unknown command")]
    [InlineData("cmd", "--help", "UE-DT-LAUNCHER")]
    [InlineData("cmd", "--version", "<version>")]
    [InlineData("cmd", "unknown-review-command", "Unknown command")]
    public async Task NonInheritedTerminalOutputReachesThePrivateConsoleScreen(string shell, string command, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(temporary); var report = Path.Combine(temporary, "screen.json");
        var process = await RunAsync("dotnet", [Harness, "console", Launcher, shell, report, command]);
        await AssertConsoleCaptureSucceeded(process.Code, report);
        Assert.Empty(process.Output); Assert.Empty(process.Error); // Target output was never captured by redirected pipes.
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report));
        var expectedText = expected == "<version>" ? typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion : expected;
        Assert.Contains(expectedText, json.RootElement.GetProperty("text").GetString());
        Assert.False(json.RootElement.GetProperty("standardHandlesInherited").GetBoolean());
        var expectedExitCode = (shell is "native" or "cmd") && command == "unknown-review-command" ? 1 : 0;
        AssertConsoleChildExited(json.RootElement, expectedExitCode, expectLauncherSignal: shell == "powershell");
    }

    [Theory]
    [InlineData("cmd-file")]
    [InlineData("powershell-file")]
    public async Task FileRedirectionKeepsUtf8AndTheRuntimeProtocolStaysOneJsonLine(string shell)
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(temporary); var prefix = Path.Combine(temporary, "native"); var report = prefix + ".json";
        var result = await RunAsync("dotnet", [Harness, "console", Launcher, shell, report, prefix, "run", "--config", Path.Combine(temporary, "missing.json")]);
        await AssertConsoleCaptureSucceeded(result.Code, report);
        using var console = JsonDocument.Parse(await File.ReadAllTextAsync(report));
        AssertConsoleChildExited(console.RootElement, 1);
        var error = new UTF8Encoding(false, true).GetString(await File.ReadAllBytesAsync(shell == "cmd-file" ? prefix + ".err" : prefix));
        Assert.Contains("지원 ID:", error);
        var runtime = await RunAsync(Launcher, ["runtime-host"], "{}\n");
        Assert.Equal(1, runtime.Code);
        Assert.Empty(runtime.Error);
        var line = Assert.Single(runtime.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        using var json = JsonDocument.Parse(line); Assert.Equal("unknown", json.RootElement.GetProperty("state").GetString());
    }

    [Fact]
    public async Task RuntimeSessionWithoutProtocolPipesDoesNotAttachToTheParentTerminal()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(temporary); var report = Path.Combine(temporary, "runtime-screen.json");
        var result = await RunAsync("dotnet", [Harness, "console", Launcher, "native", report, "runtime-host"]);
        await AssertConsoleCaptureSucceeded(result.Code, report);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report));
        Assert.Empty(json.RootElement.GetProperty("text").GetString()!);
        AssertConsoleChildExited(json.RootElement, 1);
    }

    [Theory]
    [InlineData("powershell-korean")]
    [InlineData("pwsh-korean")]
    public async Task PowerShellDecodesKoreanWithAnUnrelatedConsoleCodePage(string shell)
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(temporary);
        var report = Path.Combine(temporary, "report.json");
        var file = Path.Combine(temporary, "captured.txt");
        var missing = Path.Combine(temporary, "한글 설정.json");
        var launcher = Environment.GetEnvironmentVariable("UE_DT_TEST_PUBLISHED_LAUNCHER") ?? Launcher;
        var process = await RunAsync("dotnet", [Harness, "console", launcher, shell, report, file, missing]);
        await AssertConsoleCaptureSucceeded(process.Code, report);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(report));
        AssertConsoleChildExited(json.RootElement, 0, expectLauncherSignal: true);
        var screen = json.RootElement.GetProperty("text").GetString();
        var directScreen = json.RootElement.GetProperty("directScreen").GetString();
        Assert.Contains("런처 설정을 읽거나 검증할 수 없습니다.", directScreen);
        Assert.True(screen!.Contains("KOREAN_PIPE_FILE_JSON_OK"),
            string.Join('\n', screen.Split('\n').TakeLast(30)));
        Assert.Contains("지원 ID", await File.ReadAllTextAsync(file));
    }

    [Theory]
    [InlineData("powershell-query", "949")]
    [InlineData("powershell-query", "65001")]
    [InlineData("pwsh-query", "949")]
    [InlineData("pwsh-query", "65001")]
    public async Task WindowsQueryOutputWorksInPowerShellScriptBlocks(string shell, string codePage)
    {
        if (!OperatingSystem.IsWindows()) return;
        var config = await WriteQueryConfigAsync();
        var capture = Path.Combine(temporary, "capture.json");
        var launcher = CopyLauncherToPrivateRoot();
        var result = await RunAsync("dotnet", [Harness, "console", launcher, shell, capture,
            codePage, config, Path.Combine(temporary, "redirected")]);
        await AssertConsoleCaptureSucceeded(result.Code, capture);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(capture));
        var screen = json.RootElement.GetProperty("text").GetString()!;
        Assert.True(json.RootElement.GetProperty("exitCode").GetInt32() == 0, screen);
        AssertConsoleChildExited(json.RootElement, 0, expectLauncherSignal: true);
        var directScreen = json.RootElement.GetProperty("directScreen").GetString();
        Assert.Contains("런처 버전", directScreen);
        Assert.Contains("한글 설치", directScreen);
        Assert.Contains("QUERY_SCREEN_PIPE_FILE_OK", screen);
    }

    [Fact]
    public async Task CmdShowsKoreanAndReturnsLauncherExitCode()
    {
        if (!OperatingSystem.IsWindows()) return;
        var config = await WriteQueryConfigAsync();
        var capture = Path.Combine(temporary, "cmd.json");
        var result = await RunAsync("dotnet", [Harness, "console", CopyLauncherToPrivateRoot(), "cmd", capture,
            "doctor", "--summary", "--config", config]);
        await AssertConsoleCaptureSucceeded(result.Code, capture);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(capture));
        AssertConsoleChildExited(json.RootElement, 0);
        Assert.Contains("한글 설치", json.RootElement.GetProperty("text").GetString());
    }

    [Fact]
    public async Task HeadlessLauncherSavesAReportAndSignalsAnExistingOutputPath()
    {
        if (!OperatingSystem.IsWindows()) return;
        var config = await WriteQueryConfigAsync();
        var output = Path.Combine(temporary, "한글 보고서.txt");
        string[] args = [Harness, "headless", CopyLauncherToPrivateRoot(), "doctor", "--summary", "--config", config, "--output", output];
        var saved = await RunAsync("dotnet", args);
        Assert.Equal(0, saved.Code);
        Assert.Empty(saved.Output);
        Assert.Empty(saved.Error);
        var bytes = await File.ReadAllBytesAsync(output);
        Assert.Contains("한글 설치", new UTF8Encoding(false, true).GetString(bytes));
        var duplicate = await RunAsync("dotnet", args);
        Assert.Equal(2, duplicate.Code);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(output));
    }

    [Fact]
    public async Task HeadlessPipesKeepQueryStdoutStderrAndExitCodeSeparate()
    {
        if (!OperatingSystem.IsWindows()) return;
        var config = await WriteQueryConfigAsync();
        var saved = await RunAsync(Launcher, ["install-location", "show", "--config", config]);
        Assert.Equal(0, saved.Code);
        Assert.Contains("한글 설치", saved.Output);
        Assert.Empty(saved.Error);

        var missing = await RunAsync(Launcher, ["operation", "status", "--config", config, "--id", Guid.NewGuid().ToString("N")]);
        Assert.Equal(1, missing.Code);
        Assert.Empty(missing.Output);
        Assert.Contains("지원 ID", missing.Error);
    }

    private async Task<string> WriteQueryConfigAsync()
    {
        var config = Path.Combine(temporary, "config", "한글 설정.json");
        await JsonFiles.WriteAsync(config, new LauncherConfig { InstallDir = "한글 설치", ClientProfile = LauncherBuildInfo.Profile });
        return config;
    }

    [SupportedOSPlatform("windows")]
    private string CopyLauncherToPrivateRoot()
    {
        var source = Environment.GetEnvironmentVariable("UE_DT_TEST_PUBLISHED_LAUNCHER") ?? Launcher;
        var root = Path.Combine(temporary, "launcher");
        using var identity = WindowsIdentity.GetCurrent();
        var acl = new DirectorySecurity();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        acl.SetOwner(identity.User!);
        acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(root).Create(acl);

        // The checkout volume can inherit broad write ACLs. Exercise the existing update-store
        // policy with an isolated copy on the same NTFS volume as the config.
        foreach (var path in Directory.EnumerateFiles(Path.GetDirectoryName(source)!))
        {
            var name = Path.GetFileName(path);
            if (name == Path.GetFileName(source) || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
                File.Copy(path, Path.Combine(root, name));
        }
        return Path.Combine(root, Path.GetFileName(source));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(true, "--gui")]
    [InlineData(true, "gui")]
    [InlineData(false, "--help")]
    [InlineData(false, "--version")]
    [InlineData(false, "--build-info")]
    [InlineData(false, "--gui", "--cli")]
    [InlineData(false, "runtime-host")]
    public void GuiRoutingIsPureAndDoesNotStartOrAttachAConsole(bool expected, params string[] arguments)
        => Assert.Equal(expected, Program.StartsGui(arguments));

    public void Dispose() { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
}
