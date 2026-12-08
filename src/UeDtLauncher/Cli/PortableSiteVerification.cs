using System.Text.RegularExpressions;

namespace UeDtLauncher;

public static partial class Program
{
    private static async Task<int> VerifyPortableSiteAsync(string[] args, bool verify, string? snapshotRoot = null)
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
            if (OperatingSystem.IsLinux() && snapshotRoot is not null) RequirePrivateSiteFile(configPath);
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
            if (OperatingSystem.IsLinux() && snapshotRoot is not null)
            {
                RequirePrivateSiteSnapshot(snapshotRoot, config);
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                MachineStdout().WriteLine(await update.CopyVerifiedActiveAsync(config, version, snapshotRoot, commit, timeout.Token));
                return 0;
            }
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

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static void RequirePrivateSiteSnapshot(string path, LauncherConfig config)
    {
        var owner = RuntimeIdentities.Current().Owner;
        if (!Path.IsPathFullyQualified(path) || RuntimeIdentities.DirectoryOwner(path) != owner ||
            File.GetUnixFileMode(path) != (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute) ||
            Directory.EnumerateFileSystemEntries(path).Any())
            throw new UnauthorizedAccessException("운영 계정 전용 임시 폴더를 확인하세요.");
        for (var directory = new DirectoryInfo(path); directory is not null; directory = directory.Parent)
            RuntimeDataPolicy.ValidateDirectory(directory.FullName, owner, trustedAncestor: true);
        foreach (var key in config.Security.TrustedSigningKeys.Select(key => key.PublicKeyPath)
                     .Concat([config.ManifestPublicKeyPath, config.CatalogPublicKeyPath, config.Security.CustomCaCertificatePath]))
            if (!string.IsNullOrWhiteSpace(key)) RequirePrivateSiteFile(key);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static void RequirePrivateSiteFile(string path)
    {
        var owner = RuntimeIdentities.Current().Owner;
        for (var directory = new FileInfo(path).Directory; directory is not null; directory = directory.Parent)
            RuntimeDataPolicy.ValidateDirectory(directory.FullName, owner, trustedAncestor: true);
        using var input = LinuxFileAccess.OpenRegularRead(path);
        var info = LinuxFileAccess.Inspect(input.SafeFileHandle);
        if ((info.Uid != 0 && info.Uid.ToString() != owner) || (info.Mode & 0x12) != 0)
            throw new UnauthorizedAccessException("공유 경로 실행에는 보호된 설정과 서명 키가 필요합니다.");
    }
}
