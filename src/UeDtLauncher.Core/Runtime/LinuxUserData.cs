using System.Runtime.Versioning;

namespace UeDtLauncher;

[SupportedOSPlatform("linux")]
internal static class LinuxUserData
{
    internal static string Home()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        return Normalize(!string.IsNullOrEmpty(home) && Path.IsPathFullyQualified(home)
            ? home : LinuxFileAccess.AccountHome());
    }

    internal static string DataHome()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        return !string.IsNullOrEmpty(xdg) && Path.IsPathFullyQualified(xdg)
            ? Normalize(xdg) : Path.Combine(Home(), ".local", "share");
    }

    internal static string LauncherRoot() => LauncherSlotPaths.Default(Path.Combine(DataHome(), "UE-DT Launcher"));

    internal static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath("/" + path.TrimStart('/')));
}
