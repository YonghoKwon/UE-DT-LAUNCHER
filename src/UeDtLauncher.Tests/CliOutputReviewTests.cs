using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.AccessControl;
using System.Security.Principal;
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

    [Theory]
    [InlineData("security")]
    [InlineData("trustedSigningKeys")]
    [InlineData("trustedSigningKeyEntry")]
    [InlineData("allowedDownloadHosts")]
    [InlineData("windowsIntegration")]
    public async Task DoctorKeepsSavedUpdateCheckWhenPathConfigurationIsNull(string member)
    {
        var root = Directory.CreateTempSubdirectory("doctor-config-");
        var configPath = Path.Combine(root.FullName, "launcher.json");
        var preferences = Environment.GetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride);
        Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, root.CreateSubdirectory("prefs").FullName);
        try
        {
            var config = JsonSerializer.SerializeToNode(new LauncherConfig
            {
                ClientProfile = LauncherBuildInfo.Profile, TargetPlatform = LauncherBuildInfo.Platform,
                SchemaVersion = 2, DistributionServerUrl = "https://127.0.0.1", RequireSignedManifests = true,
                Security = new() { CredentialName = "fixture" }
            }, JsonFiles.Options)!.AsObject();
            if (member is "security" or "windowsIntegration") config[member] = null;
            else if (member == "trustedSigningKeyEntry") config["security"]!["trustedSigningKeys"] = JsonNode.Parse("[null]");
            else config["security"]![member] = null;
            await File.WriteAllTextAsync(configPath, config.ToJsonString());

            const LauncherUpdateReason phase = LauncherUpdateReason.UpToDate;
            var saved = LauncherUpdateDiagnostics.Result(phase);
            var bootstrap = LauncherUpdateStartup.BaseDirectory;
            LauncherUpdateDiagnostics.Write(bootstrap, configPath, saved, phase, null);
            Assert.Equal(saved, LauncherUpdateDiagnostics.Read(bootstrap, configPath));

            foreach (var option in new[] { "--summary", "--online" })
            {
                var result = await CaptureAsync("doctor", option, "--config", configPath, "--format", "json");
                Assert.Empty(result.Error);
                using var document = JsonDocument.Parse(result.Output);
                var update = document.RootElement.GetProperty("launcherUpdate").Deserialize<LauncherUpdateCheck>(JsonFiles.Options);
                Assert.Equal(saved, update);
                if (option == "--online")
                {
                    Assert.Equal(1, result.Code);
                    Assert.False(document.RootElement.GetProperty("healthy").GetBoolean());
                }
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, preferences);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task DoctorSummaryReportsUnknownManagementWhenProgramFilesCannotBeResolved()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("doctor-unknown-management-");
        var configPath = Path.Combine(root.FullName, "launcher.json");
        var previousLookup = ManagedLauncherPathLayout.WindowsFolderLookup.Value;
        var preferences = Environment.GetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride);
        Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, root.CreateSubdirectory("prefs").FullName);
        try
        {
            await JsonFiles.WriteAsync(configPath, new LauncherConfig
            {
                ClientProfile = LauncherBuildInfo.Profile, TargetPlatform = LauncherBuildInfo.Platform,
                SchemaVersion = 2, DistributionServerUrl = "https://127.0.0.1", RequireSignedManifests = true,
                Security = new() { CredentialName = "fixture" }
            });
            const LauncherUpdateReason phase = LauncherUpdateReason.UpToDate;
            var saved = LauncherUpdateDiagnostics.Result(phase);
            LauncherUpdateDiagnostics.Write(LauncherUpdateStartup.BaseDirectory, configPath, saved, phase, null);
            ManagedLauncherPathLayout.WindowsFolderLookup.Value = (folder, options) =>
                folder == Environment.SpecialFolder.ProgramFiles ? "" : Environment.GetFolderPath(folder, options);
            var reportFile = Path.Combine(root.FullName, "report.json");
            var summary = await CaptureAsync("doctor", "--summary", "--config", configPath, "--format", "json", "--output", reportFile);
            Assert.Equal(1, summary.Code);
            Assert.Contains("관리형 여부를 확인할 수 없어", summary.Error);
            Assert.False(File.Exists(reportFile));
            using var document = JsonDocument.Parse(summary.Output);
            var report = document.RootElement;
            Assert.True(report.GetProperty("configReadable").GetBoolean());
            Assert.Equal(JsonValueKind.Null, report.GetProperty("managed").ValueKind);
            Assert.Equal("management-unverified", report.GetProperty("update").GetProperty("status").GetString());
            Assert.Equal(saved, report.GetProperty("launcherUpdate").Deserialize<LauncherUpdateCheck>(JsonFiles.Options));
            Assert.Equal(JsonValueKind.Null, report.GetProperty("installLocation").ValueKind);
            Assert.Equal(JsonValueKind.Null, report.GetProperty("unfinishedOperations").ValueKind);

            var text = await CaptureAsync("doctor", "--summary", "--config", configPath);
            Assert.Contains("관리형 여부를 확인할 수 없습니다.", text.Output);
            Assert.Empty(text.Error);
            var online = await CaptureAsync("doctor", "--online", "--config", configPath, "--format", "json");
            using var onlineDocument = JsonDocument.Parse(online.Output);
            Assert.Equal(saved, onlineDocument.RootElement.GetProperty("launcherUpdate").Deserialize<LauncherUpdateCheck>(JsonFiles.Options));
        }
        finally
        {
            ManagedLauncherPathLayout.WindowsFolderLookup.Value = previousLookup;
            Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, preferences);
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("doctor", "--summary")]
    [InlineData("doctor")]
    public async Task QueryOutputRequiresAReadableConfig(params string[] command)
    {
        var root = Directory.CreateTempSubdirectory("query-output-");
        try
        {
            var config = Path.Combine(root.FullName, "missing-config", "launcher.json");
            var file = Path.Combine(root.FullName, "result.json");
            var (code, output, error) = await CaptureAsync([.. command, "--config", config, "--output", file]);
            Assert.Equal(1, code);
            Assert.Empty(output);
            Assert.Contains("읽을 수 있는 런처 설정", error);
            Assert.False(File.Exists(file));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task QueryOutputStaysOutsideProtectedDirectories()
    {
        var root = Directory.CreateTempSubdirectory("query-output-");
        var oldManagedRoot = Environment.GetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT");
        try
        {
            var configFolder = root.CreateSubdirectory("config").FullName;
            var install = root.CreateSubdirectory("install").FullName;
            var moved = root.CreateSubdirectory("simple").FullName;
            var previous = root.CreateSubdirectory("simple.previous").FullName;
            var projectInstall = root.CreateSubdirectory("project-install").FullName;
            var relativeInstall = root.CreateSubdirectory("relative-install").FullName;
            var versionedRoot = root.CreateSubdirectory("moved-versioned").FullName;
            var state = root.CreateSubdirectory("state").FullName;
            var credential = root.CreateSubdirectory(Path.Combine("agent", "credentials")).FullName;
            Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", Path.GetDirectoryName(credential));
            var config = Path.Combine(configFolder, "launcher.json");
            var platform = LauncherBuildInfo.Platform;
            var defaultShort = root.CreateSubdirectory("default-short").FullName;
            var shortInstall = root.CreateSubdirectory(Path.Combine("track-short", "demo", ".tracks", "dev", "beta", platform)).FullName;
            var shortPrevious = Directory.CreateDirectory(SimpleInstallLayout.PreviousPath(shortInstall)).FullName;
            var shortStage = Directory.CreateDirectory(SimpleFolderSwap.Stage(shortInstall, Guid.NewGuid().ToString("N"))).FullName;
            var trackVersioned = root.CreateSubdirectory("track-versioned").FullName;
            await JsonFiles.WriteAsync(config, new LauncherConfig
            {
                ClientProfile = LauncherBuildInfo.Profile, ProjectId = "demo", InstallDir = install, StateRootDir = state,
                Projects =
                [
                    new() { ProjectId = "legacy", InstallPath = projectInstall },
                    new() { ProjectId = "legacy-relative", InstallPath = Path.Combine("..", "relative-install") }
                ],
                DistributionServerUrl = "http://127.0.0.1", PortableShortInstallRoot = Path.Combine("..", "default-short"),
                PortableInstallLayouts = new() { [PortableInstallLocations.ShortKey("demo", "prod", "beta", platform)] = trackVersioned },
                PortableInstallLocations = new()
                {
                    [PortableInstallLocations.SimpleKey("demo", platform)] = new(moved, Guid.NewGuid().ToString("N")),
                    [PortableInstallLocations.TrackSimpleKey("demo", "prod", "stable", platform)] = new(moved, Guid.NewGuid().ToString("N")),
                    [PortableInstallLocations.ShortKey("demo", "dev", "beta", platform)] = new(shortInstall, Guid.NewGuid().ToString("N")),
                    [$"demo/prod/stable/1.0.0/{platform}"] = new(
                        Path.Combine(versionedRoot, "demo", "prod", "stable", "1.0.0", platform), Guid.NewGuid().ToString("N"))
                }
            });

            foreach (var folder in new[] { configFolder, install, moved, previous, projectInstall, relativeInstall,
                versionedRoot, state, credential, defaultShort, shortInstall, shortPrevious, shortStage, trackVersioned })
            {
                var file = Path.Combine(folder, "report.json");
                var (code, output, error) = await CaptureAsync("doctor", "--summary", "--config", config, "--output", file);
                Assert.Equal(2, code);
                Assert.Empty(output);
                Assert.Contains("보관하는 폴더 밖에", error);
                Assert.False(File.Exists(file));
            }

            var legacyConfig = Path.Combine(configFolder, "legacy.json");
            await JsonFiles.WriteAsync(legacyConfig, new LauncherConfig
            {
                ClientProfile = LauncherBuildInfo.Profile, ProjectId = "legacy",
                Projects = [new() { ProjectId = "legacy", InstallPath = projectInstall }]
            });
            var legacyLocation = await CaptureAsync("install-location", "show", "--config", legacyConfig);
            Assert.Equal(0, legacyLocation.Code);
            Assert.Contains(projectInstall, legacyLocation.Output);
            var legacyFile = Path.Combine(projectInstall, "legacy-report.txt");
            var legacyOutput = await CaptureAsync("install-location", "show", "--config", legacyConfig, "--output", legacyFile);
            Assert.Equal(2, legacyOutput.Code);
            Assert.False(File.Exists(legacyFile));

            var missingFolder = Path.Combine(root.FullName, "missing-report-folder");
            var missing = await CaptureAsync("install-location", "show", "--config", config,
                "--output", Path.Combine(missingFolder, "report.txt"));
            Assert.Equal(2, missing.Code);
            Assert.False(Directory.Exists(missingFolder));

            if (OperatingSystem.IsLinux())
            {
                var physicalState = root.CreateSubdirectory("physical-state").FullName;
                var alias = Path.Combine(root.FullName, "state-alias");
                Directory.CreateSymbolicLink(alias, physicalState);
                var linkedConfig = Path.Combine(configFolder, "linked.json");
                await JsonFiles.WriteAsync(linkedConfig, new LauncherConfig { StateRootDir = alias, ClientProfile = LauncherBuildInfo.Profile });
                var protectedFile = Path.Combine(physicalState, "report.txt");
                var linked = await CaptureAsync("install-location", "show", "--config", linkedConfig, "--output", protectedFile);
                Assert.Equal(2, linked.Code);
                Assert.False(File.Exists(protectedFile));
            }

            var report = Path.Combine(root.FullName, "보고서.txt");
            var result = await CaptureAsync("install-location", "show", "--config", config, "--output", report);
            Assert.Equal(0, result.Code);
            Assert.Equal("저장한 파일 " + report, Assert.Single(Lines(result.Output)));
            Assert.Empty(result.Error);
            Assert.Contains(moved, await File.ReadAllTextAsync(report));
        }
        finally
        {
            Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", oldManagedRoot);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void OperationEnumerationOnlyOmitsRecordsWithVerifiedForeignOwnership()
    {
        var root = Directory.CreateTempSubdirectory("query-owner-");
        try
        {
            var registry = new OperationRegistry(root.FullName);
            var peer = RuntimeIdentities.Current() with { Administrator = false };
            var id = Guid.NewGuid().ToString("N");
            using (registry.Begin(id, peer with { Session = "different-fixture-session" }, null)) { }
            Assert.Throws<UnauthorizedAccessException>(() => registry.Inspect(id, peer));
            var (visible, incomplete) = registry.InspectUnfinished(peer);
            Assert.Empty(visible);
            Assert.False(incomplete);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task DoctorSummaryReturnsFailureForAnUnreadableOperationRecord()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("query-owner-");
        var config = Path.Combine(root.FullName, "launcher.json");
        try
        {
            await JsonFiles.WriteAsync(config, new LauncherConfig { ClientProfile = LauncherBuildInfo.Profile });
            var state = Path.Combine(root.FullName, ".state", "operations");
            var registry = new OperationRegistry(state);
            var peer = RuntimeIdentities.Current();
            var id = Guid.NewGuid().ToString("N");
            using (registry.Begin(id, peer, null)) { }
            var record = new FileInfo(Path.Combine(state, id + ".json"));
            var original = record.GetAccessControl();
            var restricted = record.GetAccessControl();
            using var identity = WindowsIdentity.GetCurrent();
            restricted.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.ReadData, AccessControlType.Deny));
            try
            {
                record.SetAccessControl(restricted);
                Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(record.FullName));
                var summary = await CaptureAsync("doctor", "--summary", "--config", config, "--format", "json");
                Assert.Equal(1, summary.Code);
                using var json = JsonDocument.Parse(summary.Output);
                Assert.True(json.RootElement.GetProperty("operationListIncomplete").GetBoolean());
                Assert.Empty(json.RootElement.GetProperty("unfinishedOperations").EnumerateArray());
            }
            finally { record.SetAccessControl(original); }
        }
        finally { root.Delete(recursive: true); }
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
