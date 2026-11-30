using System.Reflection;

namespace UeDtLauncher;

public enum LauncherEdition { General, Developer }

public static class LauncherBuildInfo
{
#if LAUNCHER_DEVELOPER
    public const LauncherEdition Edition = LauncherEdition.Developer;
#else
    public const LauncherEdition Edition = LauncherEdition.General;
#endif
    public static string Profile => Edition == LauncherEdition.Developer ? "developer" : "general";
    public static string Version => typeof(LauncherBuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    public static string Platform => OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
    public const string UpdateNotice = "이전 런처 자동 교체 기록을 보존하고 있습니다.";
}
