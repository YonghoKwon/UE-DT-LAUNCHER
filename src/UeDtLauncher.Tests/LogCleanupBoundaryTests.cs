using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class LogCleanupBoundaryTests
{
    [Fact]
    public void AutomaticRotationPreservesConfiguredStateFileWithRotationName()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("uedt-log-state-");
        try
        {
            var logs = Path.Combine(root.FullName, "logs");
            EnsureLogDirectory(logs);
            var state = Path.Combine(logs, "launcher-20000101.log");
            var old = Path.Combine(logs, "launcher-20000102.log");
            WriteExpiredLog(state);
            WriteExpiredLog(old);
            var config = new LauncherConfig { InstallStatePath = state };
            var configPath = WriteConfiguration(root.FullName, config);
            _ = new FileLogger(logs, config, configPath);
            Assert.Equal("preserve", File.ReadAllText(state));
            Assert.False(File.Exists(old));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("logs")]
    [InlineData("logs-child")]
    [InlineData("install-child")]
    public void WindowsJunctionStopsManualAndAutomaticCleanup(string location)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("uedt-log-junction-");
        var logs = Path.Combine(root.FullName, "logs");
        var install = Path.Combine(root.FullName, "app");
        var target = location == "install-child" ? logs : Path.Combine(root.FullName, "target");
        var junction = location switch
        {
            "logs-child" => Path.Combine(logs, "nested"),
            "install-child" => Path.Combine(install, "logs-alias"),
            _ => logs
        };
        var linked = false;
        try
        {
            EnsureLogDirectory(target);
            if (location == "logs-child") EnsureLogDirectory(logs);
            if (location == "install-child") Directory.CreateDirectory(install);
            var path = Path.Combine(location == "logs" ? target : logs, "launcher-20000101.log");
            WriteExpiredLog(path);
            using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{junction}\" \"{target}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
            })!;
            var output = process.StandardOutput.ReadToEnd();
            Assert.True(process.WaitForExit(5000) && process.ExitCode == 0, output);
            linked = true;
            var config = new LauncherConfig();
            var configPath = WriteConfiguration(root.FullName, config);
            var preview = Program.PreviewLauncherLogCleanup(config, configPath, keep: 1);
            Assert.Equal(0, preview.Count);
            Assert.Contains(LogMountBoundary.Notice, preview.Lines());
            var originalError = Console.Error;
            using var messages = new StringWriter();
            try
            {
                Console.SetError(messages);
                _ = new FileLogger(logs, config, configPath);
                Assert.Contains(LogMountBoundary.Notice, messages.ToString());
            }
            finally { Console.SetError(originalError); }
            Assert.Equal("preserve", File.ReadAllText(path));
        }
        finally
        {
            if (linked) Directory.Delete(junction);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ServiceRunProtectsOriginalAndResolvedInstallationStatePaths()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("uedt-service-state-");
        try
        {
            var logs = Path.Combine(root.FullName, "logs");
            EnsureLogDirectory(logs);
            var legacy = Path.Combine(logs, "launcher-20000101.log");
            var expired = Path.Combine(logs, "launcher-20000102.log");
            WriteExpiredLog(legacy);
            WriteExpiredLog(expired);
            var configPath = Path.Combine(root.FullName, "launcher.json");
            var config = new LauncherConfig
            {
                ProjectId = "proof",
                InstallStatePath = Path.Combine("logs", Path.GetFileName(legacy)),
                ServiceMode = new() { HealthCheckUrl = "invalid-before-network" }
            };
            var projectState = LauncherPaths.For(config, configPath).InstallStatePath;
            // Exercise the service loader with an already migrated installation.
            Directory.CreateDirectory(Path.GetDirectoryName(projectState)!);
            File.WriteAllText(projectState, "normalized state");
            await JsonFiles.WriteAsync(configPath, config);

            Assert.Equal(1, await ServiceRunner.RunAsync(configPath, intervalSecondsOverride: null, once: true,
                CancellationToken.None));
            Assert.Equal("preserve", File.ReadAllText(legacy));
            Assert.Equal("normalized state", File.ReadAllText(projectState));
            Assert.False(File.Exists(expired));
        }
        finally { root.Delete(recursive: true); }
    }

    private static void EnsureLogDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(path);
        else Directory.CreateDirectory(path);
    }

    private static void WriteExpiredLog(string path)
    {
        using (var file = OperatingSystem.IsWindows() ? WindowsPortableStorage.CreatePrivateLog(path) : File.Create(path))
            file.Write("preserve"u8);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-40));
    }

    [Fact]
    public async Task ManagedServiceCyclePrunesOldAndOverBudgetDefaultLogs()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("uedt-service-log-");
        try
        {
            var logs = Path.Combine(root.FullName, "managed-logs");
            if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(logs);
            else Directory.CreateDirectory(logs);
            var old = Path.Combine(logs, "launcher-20000101.log");
            using (var file = OpenLog(old)) file.Write("old"u8);
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-40));
            const long rotationSize = 10L * 1024 * 1024;
            for (var index = 0; index < 21; index++)
            {
                var suffix = index == 0 ? "" : $"-{index:00}";
                using var file = OpenLog(Path.Combine(logs, $"launcher-{DateTime.Now:yyyyMMdd}{suffix}.log"));
                file.SetLength(rotationSize);
            }
            var config = new LauncherConfig
            {
                DeploymentMode = "managed-agent",
                LogDir = logs,
                ServiceMode = new() { HealthCheckUrl = "invalid-before-network" }
            };
            var configPath = WriteConfiguration(root.FullName, config);
            Assert.Equal(1, await ServiceRunner.RunOnceAsync(config, CancellationToken.None, configPath, logs));
            Assert.False(File.Exists(old));
            Assert.Equal(20, Directory.EnumerateFiles(logs, "launcher-*.log").Count(path => new FileInfo(path).Length == rotationSize));
        }
        finally { root.Delete(recursive: true); }

        static FileStream OpenLog(string path) =>
            OperatingSystem.IsWindows() ? WindowsPortableStorage.CreatePrivateLog(path) : File.Create(path);
    }

    [Theory]
    [InlineData("custom", false)]
    [InlineData("uedt-upload", true)]
    [InlineData("uedt-bundle", true)]
    [InlineData("uedt-tools-proof", true)]
    public void CustomOrProtectedLogsArePreservedByPreviewAndAutomaticRotation(string name, bool isDefault)
    {
        var root = Directory.CreateTempSubdirectory("uedt-clean-boundary-");
        try
        {
            var configPath = Path.Combine(isDefault ? Path.Combine(root.FullName, name) : root.FullName, "launcher.json");
            var config = new LauncherConfig { LogDir = isDefault ? "logs" : name };
            var logs = LauncherPaths.ResolveConfigRelative(configPath, config.LogDir);
            if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(logs);
            else Directory.CreateDirectory(logs);
            File.WriteAllText(configPath, JsonSerializer.Serialize(config, JsonFiles.Options));
            var old = Path.Combine(logs, "launcher-20000101.log");
            var latest = Path.Combine(logs, "launcher-20000102.log");
            foreach (var path in new[] { old, latest })
            {
                using (var file = OperatingSystem.IsWindows() ? WindowsPortableStorage.CreatePrivateLog(path) : File.Create(path))
                    file.Write("keep"u8);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(path == old ? -50 : -40));
            }
            var preview = Program.PreviewLauncherLogCleanup(config, configPath, keep: 1);
            Assert.Equal(0, preview.Count);
            Assert.Contains(preview.Lines(), line => line.Contains("보호 위치", StringComparison.Ordinal));
            _ = new FileLogger(logs, config, configPath);
            Assert.Equal("keep", File.ReadAllText(old));
            Assert.Equal("keep", File.ReadAllText(latest));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void CleanupOnlyDeletesRecognizedNamesDirectlyInTheLogDirectory()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("uedt-clean-allowlist-");
        try
        {
            var logs = Path.Combine(root.FullName, "logs");
            EnsureLogDirectory(logs);
            var nested = Path.Combine(logs, "nested");
            EnsureLogDirectory(nested);
            var allowed = Path.Combine(logs, "launcher-20000101.log");
            var nestedLog = Path.Combine(nested, "launcher-20000101.log");
            var unrelated = Path.Combine(logs, "verify.log");
            foreach (var file in new[] { allowed, nestedLog, unrelated }) WriteExpiredLog(file);
            var inventory = new LogFileCleanup.Inventory();
            inventory.Add(logs, _ => true, 0, TimeSpan.Zero);
            var result = LogFileCleanup.Apply(inventory.Plan());
            Assert.Equal(1, result.Removed);
            Assert.False(File.Exists(allowed));
            Assert.Equal("preserve", File.ReadAllText(nestedLog));
            Assert.Equal("preserve", File.ReadAllText(unrelated));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public void ManualAndAutomaticCleanupProtectAllSettingsFileIdentities()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("uedt-log-references-");
        var alias = Path.Combine(root.FullName, "state-alias");
        try
        {
            var logs = Path.Combine(root.FullName, "logs");
            EnsureLogDirectory(logs);
            var paths = Enumerable.Range(1, 5).Select(number => Path.Combine(logs, $"launcher-2000010{number}.log")).ToArray();
            foreach (var path in paths) WriteExpiredLog(path);
            string state;
            if (OperatingSystem.IsWindows())
            {
                using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{alias}\" \"{logs}\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
                var output = process.StandardOutput.ReadToEnd();
                Assert.True(process.WaitForExit(5000) && process.ExitCode == 0, output);
                state = Path.Combine("state-alias", Path.GetFileName(paths[0]));
            }
            else
            {
                File.CreateSymbolicLink(alias, paths[0]);
                state = "state-alias";
            }
            var config = new LauncherConfig { InstallStatePath = state };
            var configPath = Path.Combine(root.FullName, "launcher.json");
            File.WriteAllText(configPath, JsonSerializer.Serialize(new
            {
                installStatePath = state,
                security = new { customCaCertificatePath = Path.GetRelativePath(root.FullName, paths[1]),
                    trustedSigningKeys = new[] { new { publicKeyPath = paths[2] } } },
                unknown = new[] { new { path = Path.GetRelativePath(root.FullName, paths[3]) } }
            }));
            File.WriteAllText(Path.Combine(root.FullName, LogConfigurationProtection.RegistrationFileName),
                JsonSerializer.Serialize(new { trust = new { extra = new[] { paths[4] } } }));

            Assert.Equal(0, Program.PreviewLauncherLogCleanup(config, configPath, keep: 0).Count);
            _ = new FileLogger(logs, config, configPath);
            Assert.All(paths, path => Assert.Equal("preserve", File.ReadAllText(path)));
        }
        finally
        {
            if (OperatingSystem.IsWindows() && Directory.Exists(alias)) Directory.Delete(alias);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void MissingOrMalformedConfigurationPreventsRotation()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("uedt-log-missing-config-");
        try
        {
            var logs = Path.Combine(root.FullName, "logs");
            EnsureLogDirectory(logs);
            var old = Path.Combine(logs, "launcher-20000101.log");
            WriteExpiredLog(old);
            _ = new FileLogger(logs);
            var file = Path.Combine(root.FullName, "launcher.json");
            foreach (var malformed in new[] { false, true })
            {
                if (malformed) File.WriteAllText(file, "{invalid");
                var config = new LauncherConfig();
                var preview = Program.PreviewLauncherLogCleanup(config, file, keep: 0);
                Assert.Equal(0, preview.Count);
                Assert.Contains(LogConfigurationProtection.Notice, preview.Lines());
                _ = new FileLogger(logs, config, file);
                Assert.Equal("preserve", File.ReadAllText(old));
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private static string WriteConfiguration(string directory, LauncherConfig config)
    {
        var path = Path.Combine(directory, "launcher.json");
        File.WriteAllText(path, JsonSerializer.Serialize(config, JsonFiles.Options));
        return path;
    }

    [Fact]
    public void ApprovedLogReplacedBeforeDeletionIsPreserved()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("uedt-clean-file-race-");
        try
        {
            var logs = Path.Combine(root.FullName, "logs");
            if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(logs);
            else Directory.CreateDirectory(logs);
            var path = Path.Combine(logs, "launcher-20000101.log");
            WriteLog(path, "old");
            var originalTime = File.GetLastWriteTimeUtc(path);
            var inventory = new LogFileCleanup.Inventory();
            inventory.Add(logs, LogFileCleanup.IsRotationName, 0, TimeSpan.Zero);
            var preview = inventory.Plan();
            Assert.Single(preview.Items);
            var original = Path.Combine(root.FullName, "approved");
            void Replace(string _)
            {
                File.Move(path, original);
                WriteLog(path, "new");
                File.SetLastWriteTimeUtc(path, originalTime);
            }

            if (OperatingSystem.IsWindows()) Replace(path);
            var result = LogFileCleanup.Apply(preview, OperatingSystem.IsLinux() ? Replace : null);
            Assert.Equal(0, result.Removed);
            Assert.Equal(1, result.Skipped);
            Assert.Equal("old", File.ReadAllText(original));
            Assert.Equal("new", File.ReadAllText(path));
        }
        finally { root.Delete(recursive: true); }

        static void WriteLog(string path, string text)
        {
            using var file = OperatingSystem.IsWindows() ? WindowsPortableStorage.CreatePrivateLog(path) : File.Create(path);
            file.Write(Encoding.ASCII.GetBytes(text));
        }
    }
}
