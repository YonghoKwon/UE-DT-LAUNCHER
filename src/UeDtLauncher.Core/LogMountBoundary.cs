using System.Text.RegularExpressions;
using System.Runtime.Versioning;

namespace UeDtLauncher;

internal static partial class LogMountBoundary
{
    internal const string Notice = "로그 폴더 또는 설치 폴더에 마운트가 있어 자동 정리하지 않음";

    internal static string? FindNotice(string logs, IEnumerable<string> installRoots)
    {
        if (OperatingSystem.IsLinux()) return FindLinuxNotice(logs, installRoots);
        return OperatingSystem.IsWindows() && installRoots.Append(logs).Distinct(SafePath.FileSystemComparer)
            .Any(HasWindowsReparsePoint) ? Notice : null;
    }

    [SupportedOSPlatform("linux")]
    private static string? FindLinuxNotice(string logs, IEnumerable<string> installRoots)
    {
        var roots = installRoots.Append(logs).SelectMany(path => Directory.Exists(path)
            ? new[] { path, LinuxFileAccess.ResolveRealPath(path) } : new[] { path }).Distinct().ToArray();
        foreach (var line in File.ReadLines("/proc/self/mountinfo"))
        {
            var fields = line.Split(' ', 6);
            if (fields.Length != 6) throw new IOException("마운트 정보를 확인할 수 없습니다.");
            var mount = MountEscape().Replace(fields[4], match => ((char)Convert.ToInt32(match.Value[1..], 8)).ToString());
            if (roots.Any(root => LogFileCleanup.IsWithin(mount, root))) return Notice;
        }
        return null;
    }

    private static bool HasWindowsReparsePoint(string path)
    {
        for (DirectoryInfo? directory = new(path); directory is not null; directory = directory.Parent)
        {
            try
            {
                if ((File.GetAttributes(directory.FullName) & FileAttributes.ReparsePoint) != 0) return true;
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        if (!Directory.Exists(path)) return false;
        var remaining = new Stack<string>();
        remaining.Push(path);
        while (remaining.TryPop(out var parent))
        {
            foreach (var child in Directory.EnumerateFileSystemEntries(parent))
            {
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0) return true;
                if ((attributes & FileAttributes.Directory) != 0) remaining.Push(child);
            }
        }
        return false;
    }

    [GeneratedRegex(@"\\[0-7]{3}")]
    private static partial Regex MountEscape();
}
