using System.Runtime.InteropServices;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class LauncherShortcutTests
{
    [Fact]
    public void ShortcutTargetsFixedEntryAndKeepsExistingArgumentsWhenTheTargetMoves()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory();
        var desktop = Path.Combine(root.Path, "desktop");
        var programs = Path.Combine(root.Path, "programs");
        var first = MakeFile("처음 설치", "UeDtLauncher.exe");
        var slot = MakeFile(Path.Combine("처음 설치", "launcher-versions", "2.0.0"), "UeDtLauncher.exe");
        var second = MakeFile("새 설치", "UeDtLauncher.exe");
        var config = MakeFile("설정 폴더", "사용자.json");
        var arguments = "gui --config \"" + config + "\"";

        var registered = WindowsIntegration.CreateLauncherShortcuts(config, slot, desktop, programs);
        Assert.Empty(registered.Failures);
        Assert.Equal(2, registered.Paths.Count);
        foreach (var path in registered.Paths)
        {
            Assert.Equal((first, arguments, Path.GetDirectoryName(config)), ReadShortcut(path));
        }

        var repeated = WindowsIntegration.CreateLauncherShortcuts(config, slot, desktop, programs);
        Assert.Empty(repeated.Failures);
        Assert.Equal(registered.Paths, repeated.Paths);
        var moved = WindowsIntegration.CreateLauncherShortcuts(config, second, desktop, programs);
        Assert.Empty(moved.Failures);
        Assert.Equal(registered.Paths, moved.Paths);
        foreach (var path in moved.Paths)
        {
            Assert.Equal((second, arguments, Path.GetDirectoryName(config)), ReadShortcut(path));
        }

        var collision = File.ReadAllBytes(registered.Paths[0]);
        File.Delete(registered.Paths[0]);
        WindowsIntegration.CreateLauncherShortcut(registered.Paths[0], second, "run", null);
        var differentLink = File.ReadAllBytes(registered.Paths[0]);
        Assert.NotEqual(collision, differentLink);
        var partial = WindowsIntegration.CreateLauncherShortcuts(config, second, desktop, programs);
        Assert.Equal(new LauncherShortcutFailure("desktop", "shortcut-conflict"), Assert.Single(partial.Failures));
        Assert.Equal(registered.Paths[1], Assert.Single(partial.Paths));
        Assert.Equal(differentLink, File.ReadAllBytes(registered.Paths[0]));

        string MakeFile(string folder, string name)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root.Path, folder));
            var file = Path.Combine(directory.FullName, name);
            File.WriteAllText(file, "{}");
            return file;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (string, string, string?) ReadShortcut(string path)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")!;
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic? shortcut = null;
        try
        {
            shortcut = shell.CreateShortcut(path);
            return ((string)shortcut.TargetPath, (string)shortcut.Arguments, (string?)shortcut.WorkingDirectory);
        }
        finally
        {
            if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("uedt-shortcut-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
