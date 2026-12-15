using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private static Task<int> RunLogCleanupAsync(string[] args) =>
        LogCleanupCommand.RunAsync(args, async options =>
        {
            async Task<LogFileCleanup.Preview> ReadPreview()
            {
                try
                {
                    var config = await ReadClientDisplayAsync(options.Config);
                    return PreviewLauncherLogCleanup(config, options.Config, options.Keep);
                }
                catch (Exception error) when (LogFileCleanup.Inaccessible(error) || error is JsonException or InvalidOperationException)
                {
                    return LogFileCleanup.SettingsUnavailable();
                }
            }
            return (await ReadPreview()) with { Refresh = () => ReadPreview().GetAwaiter().GetResult() };
        }, MachineStdout());

    internal static LogFileCleanup.Preview PreviewLauncherLogCleanup(LauncherConfig config, string configPath, int keep = 20,
        string? executable = null)
    {
        var launcherDirectory = LauncherUpdateStartup.LogCleanupLauncherDirectory(executable ?? Environment.ProcessPath, configPath);
        if (launcherDirectory is null || string.IsNullOrWhiteSpace(config.LogDir)) return LogFileCleanup.SettingsUnavailable();
        var policy = new LauncherLogPaths(config, configPath, registrationDirectory: launcherDirectory);
        if (policy.ConfigurationNotice is not null) return LogFileCleanup.SettingsUnavailable();
        var managed = config.IsManagedDeployment;
        var configuredLogs = LauncherPaths.ResolveConfigRelative(configPath, config.LogDir);
        var logs = managed ? ManagedClientContext.UserLogRoot(configPath) : configuredLogs;
        var inventory = new LogFileCleanup.Inventory(policy.AllowsFile, policy.FindMountNotice);
        if (!LauncherLogPaths.IsDefaultLogDirectory(configuredLogs, configPath))
        {
            inventory.Skip("제품 기본 로그 위치가 아닙니다. 지정한 보호 위치의 기록을 보존합니다.");
            return inventory.Plan();
        }
        if (policy.FindMountNotice(logs) is { } mount)
        {
            inventory.Skip(mount);
            return inventory.Plan();
        }
        if (!policy.AllowsDirectory(logs))
        {
            inventory.Skip("기본 로그 폴더가 설치·사용자 보호 위치와 겹칩니다.");
            return inventory.Plan();
        }
        inventory.Add(logs, LogFileCleanup.IsRotationName, keep, LogFileCleanup.MinimumAge, protectToday: true);
        if (!managed)
        {
            // Cleanup must inspect this entry as-is before following any path identity.
            var crash = Path.Combine(launcherDirectory, "logs");
            if (policy.AllowsDirectory(crash)) inventory.Add(crash, LogFileCleanup.IsCrashName, keep, LogFileCleanup.MinimumAge);
            else inventory.Skip("crash 폴더가 보호 위치와 겹칩니다.");
        }
        var local = OperatingSystem.IsLinux() ? LinuxUserData.DataHome() :
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var receipt = managed ? Path.Combine(logs, "log-cleanup") : Path.IsPathFullyQualified(local)
            ? Path.Combine(local, "UE-DT Launcher", "log-cleanup", LauncherBuildInfo.Profile) : null;
        if (receipt is not null && !policy.AllowsDirectory(receipt)) receipt = null;
        return inventory.Plan() with { ReceiptDirectory = receipt };
    }
}
