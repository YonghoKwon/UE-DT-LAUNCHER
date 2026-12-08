using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

public static partial class Program
{
    [SupportedOSPlatform("windows")]
    private static int ReadSiteShortcutConfig(string[] args)
    {
        if (args is not [var encoded] || encoded.Length > 65536) return 2;
        try
        {
            if (JsonSerializer.Deserialize<string[]>(Convert.FromBase64String(encoded)) is not
                [var launcher, var workingDirectory, var arguments] ||
                !Path.IsPathFullyQualified(launcher) ||
                !string.Equals(Path.GetFileName(launcher), "UeDtLauncher.exe", StringComparison.OrdinalIgnoreCase) ||
                arguments is null || workingDirectory is null)
                return 2;

            var config = SiteShortcutConfig(Path.GetDirectoryName(launcher)!, workingDirectory, arguments);
            MachineStdout().WriteLine(JsonSerializer.Serialize(new { config }, JsonFiles.Options));
            Console.Out.Flush();
            return 0;
        }
        catch (Exception error) when (error is JsonException or FormatException || LauncherUpdateStartup.Expected(error))
        {
            return 2;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static string? SiteShortcutConfig(string launcherDirectory, string workingDirectory, string arguments)
    {
        var command = CommandLineToArgvW("UeDtLauncher.exe " + arguments, out var count);
        if (command == IntPtr.Zero) throw new ArgumentException("The shortcut command line could not be parsed.");
        string[] args;
        try
        {
            args = new string[count - 1];
            for (var index = 0; index < args.Length; index++)
                args[index] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(command, (index + 1) * IntPtr.Size))!;
        }
        finally { _ = LocalFree(command); }

        if (!StartsGui(args) || args.FirstOrDefault() is "--portable-install-info" or "--active-launcher-path" or
            "--site-verify" or "--site-check-input" or "--site-shortcut-config" or LauncherUpdateStartup.SlotArgument)
            return null;

        var guiArgs = GuiArgs(args);
        var explicitConfig = LauncherStartupOptions.ReadConfigArgument(guiArgs);
        var hasWorkingDirectory = Path.IsPathFullyQualified(workingDirectory);
        if (explicitConfig is not null && !Path.IsPathFullyQualified(explicitConfig) && !hasWorkingDirectory)
            return null;
        return LauncherStartupOptions.Discover(guiArgs, baseDirectory: launcherDirectory,
            currentDirectory: hasWorkingDirectory ? workingDirectory : launcherDirectory).ConfigPath;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
