using System.Security.Cryptography;
using System.Diagnostics;
using System.Text;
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
            _ = new FileLogger(logs, new LauncherConfig { InstallStatePath = state },
                Path.Combine(root.FullName, "launcher.json"));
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
            var configPath = Path.Combine(root.FullName, "launcher.json");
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
            Assert.Equal(1, await ServiceRunner.RunOnceAsync(config, CancellationToken.None,
                Path.Combine(root.FullName, "launcher.json"), logs));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LateScratchChildReplacementWithSameSizeAndMtimeIsPreserved(bool replaceDirectory)
    {
        if (!OperatingSystem.IsLinux()) return;
        var root = Directory.CreateTempSubdirectory("uedt-clean-race-");
        try
        {
            var scratch = Path.Combine(root.FullName, ".uedt-site-preview-fixture");
            var bundle = Path.Combine(scratch, "ue-dt-server-rhel84");
            string[] names = ["dt-setup.sh", "update-site.py", "server-linux-x64/UeDtLauncher.DistributionServer", "linux-x64/UeDtLauncher"];
            var digest = Convert.ToHexString(SHA256.HashData("old"u8)).ToLowerInvariant();
            foreach (var name in names)
            {
                var path = Path.Combine(bundle, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "old");
            }
            var manifest = Encoding.ASCII.GetBytes(string.Join('\n', names.Select(name => $"{digest}  {name}")) + "\n");
            File.WriteAllBytes(Path.Combine(bundle, "SHA256SUMS"), manifest);
            var manifestHash = Convert.ToHexString(SHA256.HashData(manifest)).ToLowerInvariant();
            var approved = LogFileCleanup.ReadApprovedScratch(scratch, new Dictionary<string, string?> { [manifestHash] = null });
            var parked = Path.Combine(root.FullName, "approved-child");
            var victim = replaceDirectory ? "linux-x64" : "update-site.py";
            var raced = false;
            var result = LogFileCleanup.Apply(new([], 0, 0, Scratch: [approved]), path =>
            {
                if (raced || Path.GetFileName(path) != victim) return;
                var mtime = File.GetLastWriteTimeUtc(path);
                if (replaceDirectory)
                {
                    Directory.Move(path, parked);
                    Directory.CreateDirectory(path);
                }
                else
                {
                    File.Move(path, parked);
                    File.WriteAllText(path, "new");
                }
                File.SetLastWriteTimeUtc(path, mtime);
                raced = true;
            });
            Assert.True(raced);
            Assert.True(result.Skipped > 0);
            if (replaceDirectory)
            {
                Assert.Empty(Directory.EnumerateFileSystemEntries(parked));
                Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(bundle, victim)));
            }
            else
            {
                Assert.Equal(0, result.Removed);
                Assert.Equal("old", File.ReadAllText(parked));
                Assert.Equal("new", File.ReadAllText(Path.Combine(bundle, victim)));
            }
        }
        finally { root.Delete(recursive: true); }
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
