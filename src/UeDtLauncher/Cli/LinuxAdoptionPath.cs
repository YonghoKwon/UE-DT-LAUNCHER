using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

internal static class LinuxAdoptionPath
{
    internal const string WorkPrefix = ".uedt-adopt-";

    internal static bool IsReserved(string name) =>
        name.StartsWith(".uedt-", StringComparison.Ordinal) ||
        name.EndsWith(".previous", StringComparison.Ordinal) ||
        name.EndsWith(".launcher-lock", StringComparison.Ordinal) ||
        SimpleFolderSwap.IsWorkPath(name.Split(new[] { ".stage-", ".previous-", ".preserved-" }, 2,
            StringSplitOptions.None)[0], name);

    internal static string WorkNamePrefix(string root) => WorkPrefix + PortableInstallLocations.PathIdentity(root) + "-";

    internal static IEnumerable<string> WorkPaths(string root)
    {
        var prefix = WorkNamePrefix(root);
        foreach (var directory in new[] { root, Path.GetDirectoryName(root)! })
            foreach (var path in Directory.EnumerateFileSystemEntries(directory, prefix + "*"))
                if (Guid.TryParseExact(Path.GetFileName(path)[prefix.Length..], "N", out _))
                    yield return path;
    }

    private static readonly string[] SystemTrees =
        ["/bin", "/boot", "/dev", "/etc", "/lib", "/lib32", "/lib64", "/libx32", "/proc", "/root", "/run", "/sbin", "/sys", "/usr", "/var"];
    private static readonly string[] InfrastructureRoots =
        ["/home", "/media", "/mnt", "/opt", "/root", "/srv", "/tmp"];

    [SupportedOSPlatform("linux")]
    internal static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Contains('\\') || path.Any(character => char.IsControl(character) || char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.Format) ||
            path.Split('/').Any(part => part is "." or ".." || IsReserved(part)))
            throw new CliArgumentException("설치 경로는 . 또는 .. 없는 절대 경로로 지정하세요.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        RequireSafeTarget(full);
        return LauncherSlotPaths.WritableTree(full);
    }

    [SupportedOSPlatform("linux")]
    internal static void RequireSafeTarget(string path)
    {
        if (path == "/" || InfrastructureRoots.Contains(path, StringComparer.Ordinal) ||
            Path.GetDirectoryName(path) == "/home" ||
            SystemTrees.Any(root => SafePath.IsInside(root, path, StringComparison.Ordinal)))
            throw new CliArgumentException("시스템 디렉터리를 설치 전환 대상으로 사용할 수 없습니다.");
        var homes = new[] { LinuxFileAccess.AccountHome(), Environment.GetEnvironmentVariable("HOME"),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) };
        foreach (var home in homes.OfType<string>().Where(Path.IsPathFullyQualified).Distinct(StringComparer.Ordinal))
        {
            var full = Path.GetFullPath(home);
            if (SafePath.IsInside(path, full, StringComparison.Ordinal) ||
                Directory.Exists(full) && SafePath.IsInside(path, LinuxFileAccess.ResolveRealPath(full), StringComparison.Ordinal))
                throw new CliArgumentException("홈 디렉터리 또는 그 상위 폴더를 설치 전환 대상으로 사용할 수 없습니다.");
        }
    }

    [SupportedOSPlatform("linux")]
    internal static (bool Exists, bool Writable) Inspect(string path)
    {
        SafePath.EnsureNoReparsePoints("/", path);
        var anchor = path;
        for (;;)
        {
            try
            {
                if ((File.GetAttributes(anchor) & FileAttributes.Directory) == 0)
                    throw new IOException("설치 경로에 폴더가 아닌 파일이 있습니다.");
                break;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                anchor = Path.GetDirectoryName(anchor) ?? throw new IOException("설치 폴더의 상위 경로를 확인할 수 없습니다.");
            }
        }
        RequireNoMount(path);
        return (anchor == path, LinuxFileAccess.CanWriteDirectory(anchor) &&
            LinuxFileAccess.CanWriteDirectory(Path.GetDirectoryName(path) is { } parent && Directory.Exists(parent) ? parent : anchor));
    }

    internal static void RequireNoMount(string path)
    {
        // mountinfo includes same-device bind mounts, which st_dev comparisons miss.
        foreach (var line in File.ReadLines("/proc/self/mountinfo"))
        {
            var fields = line.Split(' ', 6);
            if (fields.Length < 6) throw new IOException("파일시스템 마운트를 확인할 수 없습니다.");
            var mount = Regex.Replace(fields[4], @"\\([0-7]{3})",
                match => ((char)Convert.ToInt32(match.Groups[1].Value, 8)).ToString());
            if (SafePath.IsInside(path, mount, StringComparison.Ordinal))
                throw new IOException("설치 폴더 또는 그 안에 별도 마운트가 있습니다.");
        }
    }

    internal static void RequireNoLinksOrReservedEntries(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                if (SafePath.IsReparsePoint(path) ||
                    Path.GetFileName(path).Any(char.IsControl) ||
                    IsReserved(Path.GetFileName(path)))
                    throw new IOException("??? ??, ???? ?? ?? ?? ??? ????.");
                if (Directory.Exists(path)) pending.Push(path);
            }
        }
    }

    [SupportedOSPlatform("linux")]
    internal static bool HasRunningApp(string destination, IEnumerable<string> current)
    {
        var roots = current.Append(destination).Distinct(StringComparer.Ordinal).ToArray();
        var owner = LinuxFileAccess.EffectiveUserId;
        foreach (var process in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(process), out var pid) || pid == Environment.ProcessId) continue;
            var executable = Link("exe");
            if (Matches(executable) || Matches(Link("cwd"))) return true;
            try
            {
                // Interpreted UE wrappers may have /bin/bash as the process image.
                using var command = File.OpenRead(Path.Combine(process, "cmdline"));
                using var reader = new StreamReader(command);
                var buffer = new char[8192];
                var count = reader.ReadBlock(buffer, 0, buffer.Length);
                var args = new string(buffer, 0, count).Split('\0');
                if (Path.IsPathFullyQualified(args[0]) && MatchesResolved(args[0])) return true;
                if (count != 0 && executable is null && IsSameAccount(process, owner))
                    throw new InvalidOperationException("실행 계정의 프로세스를 확인할 수 없습니다. 앱 종료 상태를 점검해 주세요.");
                if (args.Length < 2) continue;
                var image = Path.GetFileName(executable ?? args[0]);
                if (image is not ("bash" or "sh" or "dash" or "zsh" or "env" or "python" or "python3") &&
                    !image.StartsWith("python3.", StringComparison.Ordinal)) continue;
                var script = ScriptArgument(args);
                if (script is null) continue;
                if (Path.IsPathFullyQualified(script) ? MatchesResolved(script) :
                    Link("cwd") is { } cwd && Path.IsPathFullyQualified(cwd) && MatchesResolved(Path.GetFullPath(script, cwd))) return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* Exited or another user. */ }

            string? Link(string name)
            {
                try { return new FileInfo(Path.Combine(process, name)).LinkTarget; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
            }
        }
        return false;

        [SupportedOSPlatform("linux")]
        bool MatchesResolved(string path) => Matches(Path.GetFullPath(path)) ||
            (File.Exists(path) || Directory.Exists(path)) && Matches(LinuxFileAccess.ResolveRealPath(path));

        bool Matches(string? path)
        {
            if (path is null) return false;
            const string deleted = " (deleted)";
            if (path.EndsWith(deleted, StringComparison.Ordinal)) path = path[..^deleted.Length];
            return roots.Any(root => SafePath.IsInside(root, path, StringComparison.Ordinal));
        }
    }

    private static bool IsSameAccount(string process, uint owner)
    {
        var uid = File.ReadLines(Path.Combine(process, "status")).FirstOrDefault(line =>
            line.StartsWith("Uid:", StringComparison.Ordinal));
        return uid?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is [_, _, var effective, ..] &&
            uint.TryParse(effective, out var found) && found == owner;
    }

    private static string? ScriptArgument(string[] args)
    {
        for (var index = 1; index < args.Length; index++)
        {
            var arg = args[index];
            if (arg.Length == 0) return null;
            if (arg == "--") return index + 1 < args.Length ? args[index + 1] : null;
            if (!arg.StartsWith('-')) return arg;
            if (arg is "-" or "--command" || !arg.StartsWith("--") && arg.Contains('c')) return null;
            if (arg is "-o" or "-O" or "--rcfile" or "--init-file") index++;
        }
        return null;
    }

    internal static string Quote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
