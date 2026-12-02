using System.Reflection;

namespace UeDtLauncher;

internal static class LauncherAssemblyVersion
{
    internal static string Read(Assembly assembly) =>
        assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? assembly.GetName().Version?.ToString()
        ?? "0.0.0";
}
