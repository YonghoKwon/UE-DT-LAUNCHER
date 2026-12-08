using System.Text.RegularExpressions;

namespace UeDtLauncher;

public static partial class Program
{
    private static async Task<int> VerifyPortableSiteAsync(string[] args, bool verify)
    {
        if (args is not [var bootstrap, var configPath, var version, var commit] ||
            !Path.IsPathFullyQualified(bootstrap) || !Path.IsPathFullyQualified(configPath) ||
            !Version.TryParse(version, out var parsed) || parsed.Build < 0 || parsed.Revision >= 0 ||
            parsed.ToString() != version || !Regex.IsMatch(commit, @"\A[a-f0-9]{40}\z") ||
            LauncherBuildInfo.Edition != LauncherEdition.General || LauncherBuildInfo.Version != version + "+" + commit)
            return 2;

        var stage = 3;
        try
        {
            var root = Path.GetDirectoryName(Path.GetFullPath(bootstrap))!;
            var update = new PortableLauncherUpdate(root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
            if (!string.Equals(Path.GetFileName(bootstrap), update.ExecutableName, StringComparison.Ordinal) ||
                !File.Exists(bootstrap) || LauncherSlotPaths.Find(root) is not null || LauncherUpdateStartup.IsManagedRoot(root))
                return stage;
            var config = await LoadClientConfigAsync(configPath, readOnly: true);
            LauncherBuildInfo.RequireGuiRegistration(config);
            if (!PortableLauncherUpdate.Eligible(config) || config.TargetPlatform != LauncherBuildInfo.Platform)
                return stage;
            if (OperatingSystem.IsWindows())
            {
                stage = 4;
                var failures = update.InspectWindowsUpdateFolders();
                if (failures.Length != 0)
                {
                    Console.Error.WriteLine(LauncherUpdateFolderFailure.Format(failures));
                    return stage;
                }
            }
            using var paths = update.BindProtectedPaths(config, configPath);
            if (!verify) return 0;
            stage = 5;
            if (!update.TryLock(out var lease)) return stage;
            using (lease)
            {
                var state = update.ReadState();
                if (state.Active is not { } active || active.Version != version || state.Pending is not null ||
                    state.Trial is not null || !update.IsCommitted(state.AcceptedAttempt ?? "", active))
                    return stage;
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                var build = await update.VerifySlotAsync(config, active, deadline.Token);
                if (build.Commit != commit) return stage;

                stage = 6;
                var report = await LauncherDoctor.RunAsync(configPath, online: true, cancellationToken: deadline.Token);
                if (!report.Healthy || !report.Checks.Any(check => check.Name == "catalog-online" && check.Success))
                {
                    Console.Error.WriteLine(DoctorPresentation.FormatText(report));
                    return stage;
                }
                var final = update.ReadState();
                if (final.Active != active ||
                    final.AcceptedAttempt != state.AcceptedAttempt || final.Pending is not null || final.Trial is not null)
                    return 5;
                MachineStdout().WriteLine($"active={active.Version} doctor=ok");
                return 0;
            }
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error) || error is OperationCanceledException)
        {
            CliErrors.Write(Console.Error, error);
            return stage;
        }
    }
}
