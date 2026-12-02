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
    internal const string DeveloperRegistrationRequired = "개발자용 등록 필요. 관리자에게 개발자용 등록 프로필 또는 관리형 설정을 요청하세요.";

    internal static void RequireEnrollmentRole(string role)
    {
        if (role != Profile)
            throw new CliArgumentException(Edition == LauncherEdition.Developer ? DeveloperRegistrationRequired :
                "일반용 등록 필요. 관리자에게 일반용 등록 프로필을 요청하세요.");
    }

    internal static void RequireGuiRegistration(LauncherConfig config)
    {
        RequireEnrollmentRole(config.ClientProfile);
        RequireClientRegistration(config);
    }

    internal static void RequireClientRegistration(LauncherConfig config)
    {
        if (Profile == "developer" && (config.ClientProfile != "developer" ||
            (!config.IsManagedDeployment &&
                (config.DeploymentMode != "portable" || config.SchemaVersion < 2 ||
                 !config.RequireSignedManifests || string.IsNullOrWhiteSpace(config.DistributionServerUrl) ||
                 config.Security?.AuthenticationMode is not ("request-signature-v1" or "bearer") ||
                 string.IsNullOrWhiteSpace(config.Security?.CredentialName)))))
            throw new CliArgumentException(DeveloperRegistrationRequired);
    }
    public static string Version => typeof(LauncherBuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    public static string Platform => OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
    public const string UpdateNotice = "이전 런처 자동 교체 기록을 보존하고 있습니다.";
}

public static partial class Program
{
    internal static async Task<LauncherConfig> ReadClientDisplayAsync(string path, CancellationToken token = default)
    {
        var config = await JsonFiles.ReadAsync<LauncherConfig>(path, token);
        LauncherBuildInfo.RequireClientRegistration(config);
        return config;
    }

    internal static Task<LauncherConfig> LoadClientConfigAsync(string path, CancellationToken token = default, bool readOnly = false) =>
        LauncherPaths.LoadResolvedAsync(path, token, readOnly, LauncherBuildInfo.RequireClientRegistration);
}
