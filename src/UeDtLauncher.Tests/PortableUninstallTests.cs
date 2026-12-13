using System.Runtime.Versioning;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class PortableUninstallTests
{
    [Fact]
    public async Task ShortcutToSettingsOutsideTheInstallDiscoversSharedPaths()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var desktop = Directory.CreateDirectory(Path.Combine(fixture.Path, "desktop")).FullName;
        var alternate = Directory.CreateDirectory(Path.Combine(fixture.Path, "alternate")).FullName;
        var alternateConfig = Path.Combine(alternate, "other.json");
        var app = Path.Combine(fixture.Path, "app");
        var state = Path.Combine(fixture.Path, "state");
        await JsonFiles.WriteAsync(alternateConfig, new LauncherConfig
        {
            InstallDir = app, StateRootDir = state,
            Security = new LauncherSecurityConfig { CredentialName = "shared-test-key" }
        });
        var selected = Path.Combine(fixture.Path, "launcher.config.json");
        var executable = Path.Combine(fixture.Path, "UeDtLauncher.exe");
        var shortcut = Path.Combine(desktop, "DT Launcher 이전 42cd4c471658490aba2685b01f7d60b2.lnk");
        SaveShortcut(shortcut, executable, alternateConfig);

        var known = new UninstallRegistrations(selected, fixture.Path);
        known.ReadShortcuts(desktop, recursive: false);

        Assert.True(known.Shares(app));
        Assert.True(known.Shares(state));
        Assert.True(known.SharesCredential("shared-test-key"));
        Assert.True(known.ReferencesExecutable(executable));
        Assert.Equal(alternateConfig, Assert.Single(known.Shortcuts).Configuration);
        Assert.True(File.Exists(shortcut));
    }

    [Fact]
    public void FileChangedAfterApprovalIsPreserved()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Path, "launcher.json");
        File.WriteAllText(path, "approved");
        var file = LogFileCleanup.ReadUninstallFile(path);
        File.WriteAllText(path, "modified");
        Assert.False(LogFileCleanup.DeleteUninstallFile(file));
        Assert.Equal("modified", File.ReadAllText(path));
    }

    [SupportedOSPlatform("windows")]
    private static void SaveShortcut(string path, string executable, string config)
    {
        using var link = new WindowsShellLink
        {
            TargetPath = executable,
            WorkingDirectory = Path.GetDirectoryName(config)!,
            Arguments = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(config),
            Description = "UE-DT Launcher per-user shortcut"
        };
        link.Save(path);
    }

    private sealed class Fixture : IDisposable
    {
        internal string Path { get; } = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uedt-r12-4a-" + Guid.NewGuid().ToString("N"));

        internal Fixture() => Directory.CreateDirectory(Path);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
