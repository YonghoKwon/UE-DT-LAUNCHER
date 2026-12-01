using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher;

public sealed record LauncherShortcutFailure(string Location, string Code);
public sealed record LauncherShortcutsResult(IReadOnlyList<string> Paths, IReadOnlyList<LauncherShortcutFailure> Failures);

public static class WindowsIntegration
{
    internal const string ShortcutGuiCommand = "shortcut-gui";
    private const string ConfigBoundShortcutDescription = "UE-DT Launcher config-bound-shortcuts-v1";

    internal static bool SupportsConfigBoundShortcuts(string executable)
    {
        try
        {
            return string.Equals(FileVersionInfo.GetVersionInfo(executable).Comments,
                ConfigBoundShortcutDescription, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static LauncherShortcutsResult CreateLauncherShortcuts(string configPath)
    {
        if (!OperatingSystem.IsWindows()) return new([], [new("windows", "unsupported-platform")]);
        return CreateLauncherShortcuts(configPath, Environment.ProcessPath,
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs));
    }

    [SupportedOSPlatform("windows")]
    internal static LauncherShortcutsResult CreateLauncherShortcuts(string configPath, string? executable, string desktop, string programs)
    {
        if (string.IsNullOrWhiteSpace(configPath)) return new([], [new("configuration", "not-configured")]);
        try { configPath = Path.GetFullPath(configPath); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { return new([], [new("configuration", "configuration-invalid")]); }
        if (!File.Exists(configPath)) return new([], [new("configuration", "not-configured")]);

        var fileName = Path.GetFileName(executable);
        var label = fileName switch
        {
            "UeDtLauncher.exe" => "DT Launcher",
            "UeDtLauncher.Developer.exe" => "DT Launcher 개발자",
            _ => null
        };
        if (label is null) return new([], [new("launcher", "launcher-unavailable")]);
        var launcherDirectory = Directory.GetParent(executable!)!;
        if (launcherDirectory.Parent is { Name: PortableLauncherUpdate.VersionsDirectory, Parent: { } fixedRoot })
            executable = Path.Combine(fixedRoot.FullName, fileName!);
        if (!File.Exists(executable)) return new([], [new("launcher", "launcher-unavailable")]);
        if (!SupportsConfigBoundShortcuts(executable!))
            return new([], [new("launcher", "shortcut-launcher-upgrade-required")]);

        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(configPath.ToUpperInvariant())));
        var linkName = $"{label} - {digest[..12]}.lnk";
        var configArgument = NativeProcessFamily.QuoteWindows(configPath);
        var arguments = ShortcutGuiCommand + " --config " + configArgument;
        var paths = new List<string>(2);
        var failures = new List<LauncherShortcutFailure>(2);
        Save(desktop, "desktop");
        Save(programs, "start-menu");
        return new(paths.AsReadOnly(), failures.AsReadOnly());

        void Save(string folder, string location)
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                failures.Add(new(location, "folder-unavailable"));
                return;
            }
            var path = Path.Combine(folder, linkName);
            try
            {
                Directory.CreateDirectory(folder);
                SaveRegisteredLauncherLink(path, executable!, arguments, "gui --config " + configArgument,
                    Path.GetDirectoryName(configPath)!);
                paths.Add(path);
            }
            catch (UnauthorizedAccessException) { failures.Add(new(location, "file-access-denied")); }
            catch (Exception error) when (error is IOException or COMException or ArgumentException or PlatformNotSupportedException)
            { failures.Add(new(location, error is ShortcutConflictException ? "shortcut-conflict" : "storage-failed")); }
        }
    }

    private sealed class ShortcutConflictException : IOException;

    [SupportedOSPlatform("windows")]
    private static void SaveRegisteredLauncherLink(string path, string executable, string arguments,
        string previousArguments, string workingDirectory)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $"{Guid.NewGuid():N}.lnk");
        try
        {
            if (!File.Exists(path))
            {
                using (var shortcut = new WindowsShellLink())
                {
                    shortcut.TargetPath = executable;
                    shortcut.Arguments = arguments;
                    shortcut.WorkingDirectory = workingDirectory;
                    shortcut.Save(temporary);
                }
                try { File.Move(temporary, path); return; }
                catch (IOException) when (File.Exists(path)) { }
            }

            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new ShortcutConflictException();
            using (var shortcut = new WindowsShellLink(path))
            {
                var hasCurrentArguments = string.Equals(shortcut.Arguments, arguments, StringComparison.OrdinalIgnoreCase);
                if ((!hasCurrentArguments && !string.Equals(shortcut.Arguments, previousArguments, StringComparison.OrdinalIgnoreCase)) ||
                    !string.Equals(Path.GetFileName(shortcut.TargetPath), Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase))
                    throw new ShortcutConflictException();
                var hasCurrentTarget = string.Equals(shortcut.TargetPath, executable, StringComparison.OrdinalIgnoreCase);
                if (hasCurrentArguments && hasCurrentTarget) return;
                if (!hasCurrentTarget) shortcut.TargetPath = executable;
                if (!hasCurrentArguments) shortcut.Arguments = arguments;
                shortcut.Save(temporary);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public static void ApplyManaged(ManagedClientPresentation presentation,string launcherTargetPath)
    {
        presentation.Validate();
        if(!OperatingSystem.IsWindows() || !(presentation.Shortcuts.Desktop||presentation.Shortcuts.StartMenu||presentation.Shortcuts.Registration))return;
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"UE-DT Launcher","shortcuts",presentation.InstallationId);
        var profile=CreateManagedLaunchProfile(presentation,root);
        var arguments="run --config "+NativeProcessFamily.QuoteWindows(profile);
        var options=presentation.Shortcuts;
        var name=options.Name+" - "+presentation.Selection!.Version;
        var icon=options.IconRelativePath is not null&&presentation.InstallDirectory is not null?SafePath.ResolveInsideChecked(presentation.InstallDirectory,options.IconRelativePath):null;
        if(options.Desktop)CreateLauncherShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),name+".lnk"),launcherTargetPath,arguments,icon);
        if(options.StartMenu)CreateLauncherShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),"Programs",options.Publisher,name+".lnk"),launcherTargetPath,arguments,icon);
        if(options.Registration)File.WriteAllText(SafePath.ResolveInsideChecked(root,"registration.txt"),$"AppName={options.Name}{System.Environment.NewLine}Version={presentation.Selection.Version}{System.Environment.NewLine}");
    }
    internal static string CreateManagedLaunchProfile(ManagedClientPresentation presentation,string root)
    {
        presentation.Validate();
        var release=presentation.Selection??throw new InvalidDataException("An exact release is required for managed shortcuts.");
        var value=new {schemaVersion=3,deploymentMode="managed-agent",manifestUrl="",projectId=release.ProjectId,environment=release.Environment,channel=release.Channel,targetPlatform=release.Platform,versionPolicy="exact",requestedVersion=release.Version};
        var expected=JsonSerializer.Serialize(value,JsonFiles.Options);
        Directory.CreateDirectory(root);
        var path=SafePath.ResolveInsideChecked(root,release.Version+".client.json");
        if(File.Exists(path))
        {
            if(File.ReadAllText(path)!=expected)throw new InvalidDataException("Existing shortcut profile differs; it was preserved.");
        }
        else File.WriteAllText(path,expected);
        return path;
    }
    public static void Apply(LauncherConfig config, string launcherTargetPath, Action<string, string, double?>? log = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            log?.Invoke("Integration", "Windows integration skipped on non-Windows OS.", null);
            return;
        }

        var integration = config.WindowsIntegration;
        var shortcutName = string.IsNullOrWhiteSpace(integration.ShortcutName) ? integration.AppName : integration.ShortcutName!;
        if (shortcutName != Path.GetFileName(shortcutName) || shortcutName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("Shortcut name must be a file name, not a path.");
        var manifest = JsonFiles.ReadAsync<LauncherManifest>(config.InstalledManifestPath).GetAwaiter().GetResult();
        var version = config.SelectedRelease?.Version ?? manifest.Version;
        ReleaseSidecar.Segment(version);
        shortcutName += " - " + version;
        var profileRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UE-DT Launcher", "shortcuts", RuntimeStore.InstallationId(config));
        var profile = CreateLaunchProfile(config, version, profileRoot);
        var arguments = "run --config " + NativeProcessFamily.QuoteWindows(profile);

        if (integration.CreateDesktopShortcut)
        {
            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            CreateLauncherShortcut(Path.Combine(desktop, shortcutName + ".lnk"), launcherTargetPath, arguments, integration.IconPath);
            log?.Invoke("Integration", "Desktop shortcut created.", null);
        }

        if (integration.CreateStartMenuShortcut)
        {
            var startMenu = Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
            var folder = Path.Combine(startMenu, "Programs", integration.Publisher);
            Directory.CreateDirectory(folder);
            CreateLauncherShortcut(Path.Combine(folder, shortcutName + ".lnk"), launcherTargetPath, arguments, integration.IconPath);
            log?.Invoke("Integration", "Start menu shortcut created.", null);
        }

        if (integration.RegisterAppEntry)
        {
            var registrationPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(launcherTargetPath))!, "windows-app-registration.txt");
            File.WriteAllText(registrationPath,
                $"AppName={integration.AppName}{Environment.NewLine}" +
                $"Publisher={integration.Publisher}{Environment.NewLine}" +
                $"InstallLocation={Path.GetFullPath(config.InstallDir)}{Environment.NewLine}" +
                $"Launcher={launcherTargetPath}{Environment.NewLine}");
            log?.Invoke("Integration", "Windows app registration descriptor written. Use an installer/MSIX for production registry registration.", null);
        }
    }

    internal static string CreateLaunchProfile(LauncherConfig config, string version, string root)
    {
        ReleaseSidecar.Segment(version);
        var clone = JsonSerializer.Deserialize<LauncherConfig>(JsonSerializer.Serialize(config, JsonFiles.Options), JsonFiles.Options)!;
        clone.InstallDir = config.VersionedInstallRoot ?? config.InstallDir;
        clone.VersionPolicy = "exact"; clone.RequestedVersion = version;
        clone.WindowsIntegration = new();
        var path = Path.Combine(root, version + ".json");
        Directory.CreateDirectory(root);
        if (!File.Exists(path)) JsonFiles.WriteAsync(path, clone).GetAwaiter().GetResult();
        return path;
    }

    [SupportedOSPlatform("windows")]
    internal static void CreateLauncherShortcut(string shortcutPath, string targetPath, string arguments, string? iconPath)
    {
        // Never overwrite or delete an existing user/legacy shortcut.
        if (File.Exists(shortcutPath)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);
        var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new PlatformNotSupportedException("Windows shortcut support is unavailable.");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic? shortcut = null;
        try
        {
            shortcut = shell.CreateShortcut(Path.GetFullPath(shortcutPath));
            shortcut.TargetPath = Path.GetFullPath(targetPath);
            shortcut.Arguments = arguments;
            shortcut.WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(targetPath));
            if (!string.IsNullOrWhiteSpace(iconPath)) shortcut.IconLocation = Path.GetFullPath(iconPath);
            shortcut.Save();
        }
        finally
        {
            if (shortcut is not null) Marshal.FinalReleaseComObject(shortcut);
            Marshal.FinalReleaseComObject(shell);
        }
    }
}
