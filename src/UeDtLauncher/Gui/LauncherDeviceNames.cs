namespace UeDtLauncher.Gui;

internal static class LauncherDeviceNames
{
    internal const string DistributionServer = "Linux 패키징 배포 서버";
    internal const string WindowsClient = "Windows 런처 클라이언트";
    internal const string LinuxClient = "Linux 런처 클라이언트";

    internal static string Client => OperatingSystem.IsWindows() ? WindowsClient : LinuxClient;
}
