using System.Diagnostics;

namespace UeDtLauncher;

internal static class UninstallProcesses
{
    internal static void WaitForLauncherController(string executable, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { RequireLauncherStopped(executable); return; }
            catch (PortableUninstall.Refused) when (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(4))
            {
                Task.Delay(100, token).GetAwaiter().GetResult();
            }
        }
    }

    internal static void RequireLauncherStopped(string executable)
    {
        var store = Path.Combine(Path.GetDirectoryName(executable)!, PortableLauncherUpdate.VersionsDirectory);
        var identity = OperatingSystem.IsWindows() ? LogDirectoryIdentity.Read(store) : null;
        foreach (var image in LauncherImages(executable))
        {
            if (RuntimeIdentities.MatchesExecutable(executable, image) ||
                SafePath.IsInside(store, image, SafePath.FileSystemComparison) ||
                identity is not null && ImageIsInside(identity, image))
                throw new PortableUninstall.Refused("이 설치의 런처를 완전히 종료한 뒤 다시 실행하세요. " + image);
        }
    }

    internal static bool ImageIsInside(LogDirectoryIdentity location, string image)
    {
        try { return LogDirectoryIdentity.Read(Path.GetDirectoryName(image)!).IsInside(location); }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { return false; }
    }

    private static IEnumerable<string> LauncherImages(string executable)
    {
        if (OperatingSystem.IsWindows())
        {
            foreach (var image in WindowsImages(["UeDtLauncher", "UeDtLauncher.Developer"], executable))
                yield return image;
        }
        else if (OperatingSystem.IsLinux())
        {
            const string deleted = " (deleted)";
            foreach (var process in Directory.EnumerateDirectories("/proc"))
            {
                if (!int.TryParse(Path.GetFileName(process), out var pid) || pid == Environment.ProcessId) continue;
                string? image;
                try
                {
                    // Linux comm is limited to 15 bytes and can be changed by the process.
                    var name = File.ReadAllText(Path.Combine(process, "comm")).TrimEnd();
                    if (!name.StartsWith("UeDtLauncher", StringComparison.Ordinal)) continue;
                    image = new FileInfo(Path.Combine(process, "exe")).LinkTarget;
                }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
                {
                    if (!Directory.Exists(process) || LinuxFileAccess.InspectPathIdentity(process)?.Uid != LinuxFileAccess.EffectiveUserId) continue;
                    throw new PortableUninstall.Refused($"런처 실행 상태를 확인할 수 없습니다. 프로세스 {pid} · {executable}");
                }
                if (image is { } path && Path.IsPathFullyQualified(path))
                    yield return path.EndsWith(deleted, StringComparison.Ordinal) ? path[..^deleted.Length] : path;
            }
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static IEnumerable<string> WindowsImages(IEnumerable<string?> names, string checkedPath)
    {
        foreach (var name in names.OfType<string>().Distinct(SafePath.FileSystemComparer))
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    if (process.Id == Environment.ProcessId || process.HasExited) continue;
                    string image;
                    try { image = RuntimeIdentities.ReadWindowsImage(process.Id); }
                    catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
                    {
                        if (process.HasExited) continue;
                        throw new PortableUninstall.Refused($"프로세스의 실행 위치를 확인할 수 없습니다. {name} ({process.Id}) · {checkedPath}");
                    }
                    yield return image;
                }
            }
    }
}
