using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

public static partial class Program
{
    private static bool MatchesUpdateBuild(string version, string commit) =>
        Version.TryParse(version, out var parsed) && parsed.Build >= 0 && parsed.Revision < 0 &&
        parsed.ToString() == version && Regex.IsMatch(commit, @"\A[a-f0-9]{40}\z") &&
        LauncherBuildInfo.Version == version + "+" + commit;

    private static async Task<int> RunUpdateCheckAsync(string[] args)
    {
        if (args is ["--help"] or ["-h"])
        {
            MachineStdout().WriteLine("update-check --expect <버전> --commit <커밋> --config <설정>");
            return 0;
        }

        var logPath = "-";
        var rc = 2;
        string? activeVersion = null;
        if (args is ["--expect", var version, "--commit", var commit, "--config", var configPath] &&
            Path.IsPathFullyQualified(configPath) && MatchesUpdateBuild(version, commit) &&
            Environment.ProcessPath is { } executable)
        {
            rc = 5;
            if (LauncherSlotPaths.Find(Path.GetDirectoryName(executable)!) is { } slot)
            {
                try
                {
                    var directory = CreateUpdateCheckLogDirectory();
                    logPath = Path.Combine(directory, "verify.log");
                    var logOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read };
                    if (OperatingSystem.IsLinux()) logOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    using var log = new StreamWriter(OperatingSystem.IsWindows() ? WindowsPortableStorage.CreatePrivateLog(logPath) :
                        new FileStream(logPath, logOptions));
                    var bootstrap = Path.Combine(slot.Bootstrap, Path.GetFileName(executable));
                    rc = await CheckPortableSiteAsync(bootstrap, configPath, version, commit, true, log, executable);
                    await log.WriteLineAsync($"update-check rc={rc}");
                    if (rc == 0) activeVersion = version;
                }
                catch (Exception error) when (LauncherUpdateStartup.Expected(error))
                {
                    rc = 7;
                    CliErrors.Write(Console.Error, error);
                }
            }
        }
        var stage = rc switch { 2 => "input", 3 => "config", 4 => "path", 5 => "active", 6 => "doctor", _ => "log" };
        MachineStdout().WriteLine(rc == 0
            ? $"OK active={activeVersion} doctor=ok log={logPath}"
            : $"FAIL stage={stage} rc={rc} log={logPath}");
        return rc;
    }

    private static string CreateUpdateCheckLogDirectory()
    {
        var basePath = OperatingSystem.IsWindows() ? Environment.SpecialFolder.LocalApplicationData : Environment.SpecialFolder.UserProfile;
        var root = Environment.GetFolderPath(basePath);
        if (!Path.IsPathFullyQualified(root)) throw new IOException("The update log root is unavailable.");
        if (!OperatingSystem.IsWindows()) root = Path.Combine(root, "uedt-update-logs");
        var directory = Path.Combine(root, "uedt-update-" + Guid.NewGuid().ToString("N"));
        LauncherSlotPaths.CheckWrite(directory);
        ProtectedCredentialFile.CheckAncestors(directory);
        if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return directory;
    }

    private static async Task<int> VerifyPortableSiteAsync(string[] args, bool verify)
    {
        if (args is not [var bootstrap, var configPath, var version, var commit] ||
            !Path.IsPathFullyQualified(bootstrap) || !Path.IsPathFullyQualified(configPath) ||
            !MatchesUpdateBuild(version, commit) || LauncherBuildInfo.Edition != LauncherEdition.General)
            return 2;

        var rc = await CheckPortableSiteAsync(bootstrap, configPath, version, commit, verify, Console.Error);
        if (rc == 0 && verify) MachineStdout().WriteLine($"active={version} doctor=ok");
        return rc;
    }

    private static async Task<int> CheckPortableSiteAsync(string bootstrap, string configPath, string version,
        string commit, bool verify, TextWriter diagnostics, string? invokedSlot = null)
    {
        var stage = 3;
        try
        {
            var root = Path.GetDirectoryName(Path.GetFullPath(bootstrap))!;
            var update = new PortableLauncherUpdate(root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
            if (!string.Equals(Path.GetFileName(bootstrap), update.ExecutableName, StringComparison.Ordinal) ||
                !File.Exists(bootstrap) || LauncherSlotPaths.Find(root) is not null || LauncherUpdateStartup.IsManagedRoot(root))
                return stage;
            if (invokedSlot is not null && OperatingSystem.IsLinux())
            {
                stage = 4;
                CheckLinuxUpdatePath(bootstrap, configPath);
                stage = 3;
            }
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
                    diagnostics.WriteLine(LauncherUpdateFolderFailure.Format(failures));
                    return stage;
                }
            }
            if (invokedSlot is not null) stage = 4;
            using var paths = update.BindProtectedPaths(config, configPath);
            if (!verify) return 0;
            stage = 5;
            if (!update.TryLock(out var lease)) return stage;
            using (lease)
            {
                var state = update.ReadState();
                if (state.Active is not { } active || active.Version != version || state.Pending is not null ||
                    state.Trial is not null || !update.IsCommitted(state.AcceptedAttempt ?? "", active) ||
                    invokedSlot is not null && !SafePath.FileSystemComparer.Equals(invokedSlot, update.Executable(active)))
                    return stage;
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                var build = await update.VerifySlotAsync(config, active, deadline.Token);
                if (build.Commit != commit) return stage;

                stage = 6;
                var report = await LauncherDoctor.RunAsync(configPath, online: true, cancellationToken: deadline.Token);
                if (!report.Healthy || !report.Checks.Any(check => check.Name == "catalog-online" && check.Success))
                {
                    diagnostics.WriteLine(DoctorPresentation.FormatText(report));
                    return stage;
                }
                var final = update.ReadState();
                if (final.Active != active ||
                    final.AcceptedAttempt != state.AcceptedAttempt || final.Pending is not null || final.Trial is not null)
                    return 5;
                return 0;
            }
        }
        catch (LauncherUpdateAncestorException error)
        {
            diagnostics.WriteLine(error.Message);
            return stage;
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error) || error is OperationCanceledException)
        {
            CliErrors.Write(diagnostics, error);
            return stage;
        }
    }

    [SupportedOSPlatform("linux")]
    private static void CheckLinuxUpdatePath(string bootstrap, string configPath)
    {
        var owner = RuntimeIdentities.Current().Owner;
        var uid = uint.Parse(owner, CultureInfo.InvariantCulture);
        foreach (var (path, allowRoot) in new[] { (bootstrap, true), (configPath, false) })
        {
            var file = new FileInfo(path);
            var folder = file.Directory!;
            for (var entry = folder; entry is not null; entry = entry.Parent)
            {
                var actual = RuntimeIdentities.DirectoryOwner(entry.FullName);
                var mode = File.GetUnixFileMode(entry.FullName);
                var writes = mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite);
                if (writes != 0 && !(entry != folder && actual == "0" && (mode & UnixFileMode.StickyBit) != 0))
                {
                    var bits = writes == UnixFileMode.OtherWrite ? "o-w" : writes == UnixFileMode.GroupWrite ? "g-w" : "go-w";
                    var quoted = "'" + entry.FullName.Replace("'", "'\\''") + "'";
                    var command = $"chmod {bits} -- {quoted}";
                    throw new LauncherUpdateAncestorException($"공유 쓰기 폴더 {quoted} · {(actual == owner ? command : "관리자에게 요청: " + command)}");
                }
                if (actual != owner && actual != "0")
                    throw new UnauthorizedAccessException($"업데이트 폴더의 소유자를 확인하세요 · {entry.FullName}");
            }
            using var stream = LinuxFileAccess.OpenRegularRead(file.FullName);
            var (identity, links) = LinuxFileAccess.InspectWithLinks(stream.SafeFileHandle);
            if (links != 1 || (identity.Uid != uid && !(allowRoot && identity.Uid == 0)) ||
                ((UnixFileMode)identity.Mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
                throw new UnauthorizedAccessException($"설정과 런처 파일의 소유권과 권한을 확인하세요 · {file.FullName}");
        }
    }

    private sealed class LauncherUpdateAncestorException(string message) : IOException(message);
}
