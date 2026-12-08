using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

internal static class LinuxAdoptionPath
{
    internal static string Normalize(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Any(char.IsControl) ||
            path.Split('/').Any(part => part is "." or ".."))
            throw new CliArgumentException("설치 경로는 . 또는 .. 없는 절대 경로로 지정하세요.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full == "/") throw new CliArgumentException("루트(/) 아래의 설치 폴더를 지정하세요.");
        return LauncherSlotPaths.WritableTree(full);
    }

    [SupportedOSPlatform("linux")]
    internal static (string Anchor, bool Exists, uint Owner, bool Writable) Inspect(string path)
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
        var owner = LinuxFileAccess.InspectDirectory(anchor).Uid;
        return (anchor, anchor == path, owner, LinuxFileAccess.CanWriteDirectory(anchor) &&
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

    internal static bool HasRunningApp(string destination, IEnumerable<string> current)
    {
        var roots = current.Append(destination).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var process in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(process), out var pid) || pid == Environment.ProcessId) continue;
            var executable = Link("exe");
            if (Matches(executable)) return true;
            try
            {
                // Interpreted UE wrappers may have /bin/bash as the process image.
                using var command = File.OpenRead(Path.Combine(process, "cmdline"));
                using var reader = new StreamReader(command);
                var buffer = new char[8192];
                var count = reader.ReadBlock(buffer, 0, buffer.Length);
                var args = new string(buffer, 0, count).Split('\0');
                if (Path.IsPathFullyQualified(args[0]) && Matches(Path.GetFullPath(args[0]))) return true;
                if (args.Length < 2) continue;
                var image = Path.GetFileName(executable ?? args[0]);
                if (image is not ("bash" or "sh" or "dash" or "zsh" or "env" or "python" or "python3") &&
                    !image.StartsWith("python3.", StringComparison.Ordinal)) continue;
                var script = ScriptArgument(args);
                if (script is null) continue;
                if (Path.IsPathFullyQualified(script) ? Matches(Path.GetFullPath(script)) :
                    Link("cwd") is { } cwd && Path.IsPathFullyQualified(cwd) && Matches(Path.GetFullPath(script, cwd))) return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* Exited or another user. */ }

            string? Link(string name)
            {
                try { return new FileInfo(Path.Combine(process, name)).LinkTarget; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
            }
        }
        return false;

        bool Matches(string? path)
        {
            if (path is null) return false;
            const string deleted = " (deleted)";
            if (path.EndsWith(deleted, StringComparison.Ordinal)) path = path[..^deleted.Length];
            return roots.Any(root => SafePath.IsInside(root, path, StringComparison.Ordinal));
        }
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
