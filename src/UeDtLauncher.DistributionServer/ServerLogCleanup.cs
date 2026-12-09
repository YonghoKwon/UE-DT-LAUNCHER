using System.Runtime.InteropServices;
using System.Text.Json;

namespace UeDtLauncher.Distribution;

internal static class ServerLogCleanup
{
    internal static Task<int> RunAsync(string[] args, string crashDirectory)
    {
        var checksOnly = args is ["clean", "--checks-only", ..];
        if (checksOnly) args = ["clean", ..args[2..]];
        return LogCleanupCommand.RunAsync(args, async options =>
        {
            if (!OperatingSystem.IsLinux() || getuid() == 0 || getuid() != geteuid())
                throw new UnauthorizedAccessException();
            var home = LinuxFileAccess.AccountHome();
            async Task<LogFileCleanup.Preview> ReadPreview()
            {
                try
                {
                    var config = await JsonFiles.ReadAsync<DistributionSettings>(options.Config);
                    return Preview(home, options, crashDirectory, Path.GetFullPath(config.Root), checksOnly);
                }
                catch (Exception error) when (LogFileCleanup.Inaccessible(error) || error is JsonException or InvalidOperationException)
                {
                    return LogFileCleanup.SettingsUnavailable();
                }
            }
            return (await ReadPreview()) with { Guard = home, Refresh = () => ReadPreview().GetAwaiter().GetResult() };
        });
    }

    private static LogFileCleanup.Preview Preview(string home, LogCleanupCommand.Options options, string crashDirectory,
        string store, bool checksOnly)
    {
        // The live key and policy loaders resolve relative paths against the process working directory.
        var policy = new LauncherLogPaths(configPath: options.Config, protectedRoots: [store, "/dt/publish"],
            accountHome: home, resolveRuntimePath: Path.GetFullPath);
        if (policy.ConfigurationNotice is not null) return LogFileCleanup.SettingsUnavailable();
        var inventory = new LogFileCleanup.Inventory(policy.AllowsFile, policy.FindMountNotice);
        if (checksOnly)
        {
            inventory.Skip("점검 기록을 보존합니다. 배포 서버의 log clean 명령은 기본 crash 로그를 확인합니다.");
            return inventory.Plan();
        }
        if (policy.FindMountNotice(crashDirectory) is { } mount)
        {
            inventory.Skip(mount);
            return inventory.Plan();
        }
        if (!policy.AllowsDirectory(crashDirectory))
        {
            inventory.Skip("crash 폴더가 보호 위치와 겹칩니다.");
            return inventory.Plan();
        }
        inventory.Add(crashDirectory, LogFileCleanup.IsCrashName, options.Keep, LogFileCleanup.MinimumAge);
        var receipt = Path.Combine(home, "uedt-update-logs", "log-cleanup");
        return inventory.Plan() with { ReceiptDirectory = policy.AllowsDirectory(receipt) ? receipt : null };
    }

    [DllImport("libc")] private static extern uint getuid();
    [DllImport("libc")] private static extern uint geteuid();
}
