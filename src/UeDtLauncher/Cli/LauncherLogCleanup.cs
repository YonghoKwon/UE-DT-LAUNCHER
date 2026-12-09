using System.Text.RegularExpressions;

namespace UeDtLauncher;

public static partial class Program
{
    private static Task<int> RunLogCleanupAsync(string[] args) =>
        LogCleanupCommand.RunAsync(args, async options =>
        {
            var config = await ReadClientDisplayAsync(options.Config);
            return PreviewLauncherLogCleanup(config, options.Config, options.Keep) with
            {
                Refresh = () => PreviewLauncherLogCleanup(ReadClientDisplayAsync(options.Config).GetAwaiter().GetResult(),
                    options.Config, options.Keep)
            };
        }, MachineStdout());

    internal static LogFileCleanup.Preview PreviewLauncherLogCleanup(LauncherConfig config, string configPath, int keep = 20)
    {
        var managed = config.IsManagedDeployment;
        var policy = new LauncherLogPaths(config, configPath);
        var inventory = new LogFileCleanup.Inventory(policy.AllowsFile, policy.FindMountNotice);
        var logs = managed ? ManagedClientContext.UserLogRoot(configPath) :
            LauncherPaths.ResolveConfigRelative(configPath, config.LogDir);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var configuredLogs = LauncherPaths.ResolveConfigRelative(configPath, config.LogDir);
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
            inventory.Skip("제품 기본 로그 위치가 아니거나 설치·사용자 보호 위치와 겹칩니다.");
            return inventory.Plan();
        }
        if (LogFileCleanup.DirectoryBoundaryReason(logs) is { } reason)
        {
            inventory.Skip(reason);
            return inventory.Plan();
        }
        inventory.Add(logs, LogFileCleanup.IsRotationName, keep, LogFileCleanup.MinimumAge, protectToday: true);
        var receipt = managed ? Path.Combine(logs, "log-cleanup") : Path.IsPathFullyQualified(local)
            ? Path.Combine(local, "UE-DT Launcher", "log-cleanup", LauncherBuildInfo.Profile) : null;
        if (receipt is not null && !policy.AllowsDirectory(receipt)) receipt = null;
        if (receipt is not null)
            inventory.Add(receipt, LogFileCleanup.ReceiptName().IsMatch, keep, LogFileCleanup.MinimumAge);
        if (managed) return inventory.Plan() with { ReceiptDirectory = receipt };

        var crash = LauncherUpdateStartup.CrashLogDirectory(LauncherUpdateStartup.BaseDirectory);
        if (policy.AllowsDirectory(crash))
            inventory.Add(crash, LogFileCleanup.IsCrashName, keep, LogFileCleanup.MinimumAge);
        else inventory.Skip();
        if (Path.IsPathFullyQualified(local))
            AddDedicated(Path.Combine(local, "UE-DT Launcher", "RuntimeAttempts"), AttemptLogName().IsMatch);
        if (OperatingSystem.IsLinux() && Path.IsPathFullyQualified(home))
        {
            AddDedicated(Path.Combine(home, "uedt-update-logs"), LinuxUpdateLogName().IsMatch);
            inventory.Add(home, LinuxRolloutLogName().IsMatch, keep, LogFileCleanup.MinimumAge, checkMount: false);
        }
        var updateRoot = OperatingSystem.IsWindows() ? local : Path.Combine(home, "uedt-update-logs");
        if (Path.IsPathFullyQualified(updateRoot))
        {
            var verification = new List<List<LogFileCleanup.Item>>();
            foreach (var folder in Directory.Exists(updateRoot) ? Directory.EnumerateDirectories(updateRoot, "uedt-update-*") : [])
            {
                if (!UpdateFolderName().IsMatch(Path.GetFileName(folder))) continue;
                if (!policy.AllowsDirectory(folder, dedicated: true)) { inventory.Skip("반영 로그 폴더가 보호 위치와 겹칩니다."); continue; }
                var capture = inventory.Read(folder, name => name == "verify.log" || OperatingSystem.IsWindows() &&
                    name is "active.err.log" or "active.stdout" or "build.err.log" or "build.stdout" or "verify.err.log" or "verify.stdout");
                if (capture.Count > 0) verification.Add(capture);
            }
            var ordered = verification.OrderByDescending(items => items.Max(item => item.Modified)).ToArray();
            var old = ordered.Skip(keep).Where(items => items.All(item => DateTimeOffset.UtcNow - item.Modified >= LogFileCleanup.MinimumAge))
                .SelectMany(items => items).ToArray();
            inventory.Include(old);
            inventory.Keep(ordered.Sum(items => items.Count) - old.Length);
        }
        return inventory.Plan() with { ReceiptDirectory = receipt };

        void AddDedicated(string path, Func<string, bool> matches)
        {
            if (policy.AllowsDirectory(path, dedicated: true)) inventory.Add(path, matches, keep, LogFileCleanup.MinimumAge);
            else inventory.Skip("로그 폴더가 보호 위치와 겹칩니다.");
        }
    }

    [GeneratedRegex(@"\A[a-f0-9]{32}\.log\z", RegexOptions.CultureInvariant)]
    private static partial Regex AttemptLogName();
    [GeneratedRegex(@"\Alinux-[a-z0-9_]{8}\.log\z", RegexOptions.CultureInvariant)]
    private static partial Regex LinuxUpdateLogName();
    [GeneratedRegex(@"\Auedt-linux-update\.[A-Za-z0-9]{8}\.log\z", RegexOptions.CultureInvariant)]
    private static partial Regex LinuxRolloutLogName();
    [GeneratedRegex(@"\Auedt-update-[a-f0-9]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex UpdateFolderName();
}
