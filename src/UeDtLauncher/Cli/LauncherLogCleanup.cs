using System.Text.RegularExpressions;

namespace UeDtLauncher;

public static partial class Program
{
    private static Task<int> RunLogCleanupAsync(string[] args) =>
        LogCleanupCommand.RunAsync(args, async options =>
            PreviewLauncherLogCleanup(await ReadClientDisplayAsync(options.Config), options.Config, options.Keep), MachineStdout());

    internal static LogFileCleanup.Preview PreviewLauncherLogCleanup(LauncherConfig config, string configPath, int keep = 20)
    {
        var inventory = new LogFileCleanup.Inventory();
        var managed = config.IsManagedDeployment;
        var logs = managed ? ManagedClientContext.UserLogRoot(configPath) :
            LauncherPaths.ResolveConfigRelative(configPath, config.LogDir);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (managed || IsLauncherLogDirectory(config, configPath, logs, home, local))
            inventory.Add(logs, LogFileCleanup.RotationName().IsMatch, keep, LogFileCleanup.MinimumAge, protectToday: true);
        else inventory.Skip();
        var receipt = managed ? Path.Combine(logs, "log-cleanup") : Path.IsPathFullyQualified(local)
            ? Path.Combine(local, "UE-DT Launcher", "log-cleanup", LauncherBuildInfo.Profile) : null;
        if (receipt is not null)
            inventory.Add(receipt, LogFileCleanup.ReceiptName().IsMatch, keep, LogFileCleanup.MinimumAge);
        if (managed) return inventory.Plan() with { ReceiptDirectory = receipt };

        var crash = LauncherUpdateStartup.CrashLogDirectory(LauncherUpdateStartup.BaseDirectory);
        if (IsLauncherLogDirectory(config, configPath, crash, home, local))
            inventory.Add(crash, LogFileCleanup.CrashName().IsMatch, keep, LogFileCleanup.MinimumAge);
        else inventory.Skip();
        if (Path.IsPathFullyQualified(local))
            inventory.Add(Path.Combine(local, "UE-DT Launcher", "RuntimeAttempts"), AttemptLogName().IsMatch,
                keep, LogFileCleanup.MinimumAge);
        if (OperatingSystem.IsLinux() && Path.IsPathFullyQualified(home))
        {
            inventory.Add(Path.Combine(home, "uedt-update-logs"), LinuxUpdateLogName().IsMatch, keep, LogFileCleanup.MinimumAge);
            inventory.Add(home, LinuxRolloutLogName().IsMatch, keep, LogFileCleanup.MinimumAge);
        }
        var updateRoot = OperatingSystem.IsWindows() ? local : Path.Combine(home, "uedt-update-logs");
        if (Path.IsPathFullyQualified(updateRoot))
        {
            var verification = new List<List<LogFileCleanup.Item>>();
            foreach (var folder in Directory.Exists(updateRoot) ? Directory.EnumerateDirectories(updateRoot, "uedt-update-*") : [])
            {
                if (!UpdateFolderName().IsMatch(Path.GetFileName(folder))) continue;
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
    }

    private static bool IsLauncherLogDirectory(LauncherConfig config, string configPath, string directory, string home, string local)
    {
        var comparison = SafePath.FileSystemComparer;
        if (new[] { home, local, Path.GetPathRoot(directory), LauncherUpdateStartup.BaseDirectory }
            .Any(root => root is not null && comparison.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(directory))))
            return false;
        if (directory.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(segment =>
            segment.Equals("Saved", StringComparison.OrdinalIgnoreCase) ||
            segment.Equals("RuntimeData", StringComparison.OrdinalIgnoreCase) ||
            segment.Equals("UserDir", StringComparison.OrdinalIgnoreCase) ||
            segment.Equals("RuntimeAttempts", StringComparison.OrdinalIgnoreCase)))
            return false;
        var protectedPaths = new[] { config.InstallDir, config.StateRootDir, config.StagingDir, config.BackupDir,
            config.PortableShortInstallRoot, config.SelfUpdate?.InstallDir, config.ProjectAssetsDir,
            config.RuntimeData?.RootDirectory ?? RuntimeDataPolicy.DefaultRoot() }
            .Concat(config.Projects?.Select(project => project?.InstallPath) ?? [])
            .Concat(config.PortableInstallLocations?.Values.Select(location => location?.InstallDirectory) ?? [])
            .Concat(new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos }
                .Select(folder => Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify)))
            .Concat(Path.IsPathFullyQualified(home) ? new[] { "Desktop", "Documents", "Downloads", "Music", "Pictures", "Videos" }
                .Select(name => Path.Combine(home, name)) : []);
        return !protectedPaths.Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => LauncherPaths.ResolveConfigRelative(configPath, path!))
            .Any(root => LogFileCleanup.IsWithin(directory, root) || LogFileCleanup.IsWithin(root, directory));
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
