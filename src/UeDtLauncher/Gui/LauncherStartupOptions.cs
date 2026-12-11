namespace UeDtLauncher.Gui;

public enum LauncherConfigSource
{
    Explicit,
    Managed,
    Portable,
    Missing
}

public sealed record LauncherStartupOptions(
    string ConfigPath,
    LauncherConfigSource ConfigSource,
    bool ConfigExists)
{
    public static LauncherStartupOptions Discover(
        IReadOnlyList<string> args,
        ManagedLauncherPathLayout? managedLayout = null,
        string? baseDirectory = null,
        string? currentDirectory = null)
    {
        baseDirectory ??= AppContext.BaseDirectory;
        currentDirectory ??= Environment.CurrentDirectory;

        var explicitPath = ReadConfigArgument(args);
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var resolved = Path.GetFullPath(explicitPath, currentDirectory);
            return new LauncherStartupOptions(resolved, LauncherConfigSource.Explicit, ConfigMayExist(resolved));
        }

        // A service-only configuration is not a GUI display configuration.
        var portablePath = Path.GetFullPath(Path.Combine(baseDirectory, "launcher.config.json"));
        if (ConfigMayExist(portablePath))
            return new LauncherStartupOptions(portablePath, LauncherConfigSource.Portable, true);
        if (OperatingSystem.IsWindows() && LauncherBuildInfo.Edition == LauncherEdition.General &&
            !LauncherUpdateStartup.IsManagedRoot(baseDirectory))
        {
            try
            {
                var registration = EnrollmentWizard.WindowsUserConfiguration(baseDirectory);
                if (WindowsFirstLaunch.IsKnown(registration) && ConfigMayExist(registration))
                    return new LauncherStartupOptions(registration, LauncherConfigSource.Portable, true);
            }
            catch (UnauthorizedAccessException) { }
        }
        return new LauncherStartupOptions(portablePath, LauncherConfigSource.Missing, false);
    }

    private static bool ConfigMayExist(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException) { return true; }
    }

    private static string? ReadConfigArgument(IReadOnlyList<string> args)
    {
        for (var index = 0; index < args.Count; index++)
        {
            var value = args[index];
            if (value.StartsWith("--config=", StringComparison.OrdinalIgnoreCase))
                return value["--config=".Length..].Trim();
            if (!value.Equals("--config", StringComparison.OrdinalIgnoreCase)) continue;
            if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
                throw new ArgumentException("--config requires a path.");
            return args[index + 1].Trim();
        }

        return null;
    }
}
