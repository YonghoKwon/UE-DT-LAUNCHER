using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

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


    public static LauncherShortcutsResult CreateLauncherShortcuts(string configPath) =>
        CreateLauncherShortcuts(configPath, switchProfile: false);

    public static LauncherShortcutsResult CreateLauncherShortcuts(string configPath, bool switchProfile)
    {
        if (!OperatingSystem.IsWindows()) return new([], [new("windows", "unsupported-platform")]);
        return CreateLauncherShortcuts(configPath, Environment.ProcessPath,
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), switchProfile);
    }

    [SupportedOSPlatform("windows")]
    internal static LauncherShortcutsResult CreateLauncherShortcuts(string configPath, string? executable, string desktop,
        string programs, bool switchProfile = false)
    {
        if (string.IsNullOrWhiteSpace(configPath)) return new([], [new("configuration", "not-configured")]);
        try
        {
            configPath = Path.GetFullPath(configPath);
            using var config = File.OpenRead(configPath);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { return new([], [new("configuration", "not-configured")]); }
        catch (UnauthorizedAccessException) { return new([], [new("configuration", "configuration-access-denied")]); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        { return new([], [new("configuration", "configuration-invalid")]); }

        if (string.IsNullOrWhiteSpace(executable)) return new([], [new("launcher", "launcher-unavailable")]);
        executable = Path.GetFullPath(executable);
        var fileName = Path.GetFileName(executable);
        var (label, legacyLabel) = fileName switch
        {
            "UeDtLauncher.exe" => ("DT Launcher", "DT Launcher"),
            "UeDtLauncher.Developer.exe" => ("DT Launcher (개발자)", "DT Launcher 개발자"),
            _ => (null, null)
        };
        if (label is null) return new([], [new("launcher", "launcher-unavailable")]);
        var launcherDirectory = Directory.GetParent(executable!)!;
        if (launcherDirectory.Parent is { Name: PortableLauncherUpdate.VersionsDirectory, Parent: { } fixedRoot })
            executable = Path.Combine(fixedRoot.FullName, fileName!);
        if (!File.Exists(executable)) return new([], [new("launcher", "launcher-unavailable")]);
        if (!SupportsConfigBoundShortcuts(executable!))
            return new([], [new("launcher", "shortcut-launcher-upgrade-required")]);

        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(configPath.ToUpperInvariant())));
        var legacyLinkName = $"{legacyLabel} - {digest[..12]}.lnk";
        var configArgument = NativeProcessFamily.QuoteWindows(configPath);
        var arguments = ShortcutArgumentPrefix + configArgument;
        var legacyArguments = "gui --config " + configArgument;
        var paths = new List<string>(2);
        var failures = new List<LauncherShortcutFailure>(2);
        var locations = new[] { (Folder: desktop, Location: "desktop", Name: "DT Launcher.lnk"),
            (Folder: programs, Location: "start-menu", Name: label + ".lnk") };
        using var gate = ShortcutMutex();
        if (!WaitForShortcutMutex(gate, TimeSpan.FromSeconds(5))) return new([], [new("launcher", "shortcuts-busy")]);
        try
        {
            // Discover profile conflicts before creating either link. An unrelated file at
            // one location still permits a partial result at the other location.
            foreach (var (folder, location, linkName) in locations)
            {
                if (string.IsNullOrWhiteSpace(folder)) continue;
                var path = Path.Combine(folder, linkName);
                var code = LinkFailure(() =>
                {
                    _ = LinkFailure(() => CleanInterruptedLinks(folder, executable));
                    if (!switchProfile && ReadRegisteredLink(path, executable, arguments) is { } current &&
                        !string.Equals(current.Arguments, arguments, StringComparison.OrdinalIgnoreCase))
                        throw new ShortcutConflictException("shortcut-profile-conflict");
                });
                if (code is not null) failures.Add(new(location, code));
            }
            if (failures.Any(failure => failure.Code == "shortcut-profile-conflict")) return new([], failures.AsReadOnly());

            foreach (var (folder, location, linkName) in locations)
            {
                if (failures.Any(failure => failure.Location == location)) continue;
                if (string.IsNullOrWhiteSpace(folder))
                {
                    failures.Add(new(location, "folder-unavailable"));
                    continue;
                }
                var path = Path.Combine(folder, linkName);
                var writeFailure = LinkFailure(() =>
                {
                    Directory.CreateDirectory(folder);
                    SaveRegisteredLauncherLink(path, executable!, arguments, Path.GetDirectoryName(configPath)!, switchProfile);
                });
                if (writeFailure is not null)
                {
                    failures.Add(new(location, writeFailure));
                    continue;
                }

                paths.Add(path);
                var legacyPath = Path.Combine(folder, legacyLinkName);
                var cleanupFailure = LinkFailure(() =>
                {
                    var workingDirectory = Path.GetDirectoryName(configPath)!;
                    RemoveLegacyLink(legacyPath, executable, arguments, legacyArguments, workingDirectory);
                    if (location == "desktop" && linkName != label + ".lnk")
                        RemoveLegacyLink(Path.Combine(folder, label + ".lnk"), executable, arguments, legacyArguments,
                            workingDirectory, requireRegisteredDescription: true);
                });
                if (cleanupFailure is not null) failures.Add(new(location, "shortcut-cleanup-failed"));
            }
            return new(paths.AsReadOnly(), failures.AsReadOnly());
        }
        finally { gate.ReleaseMutex(); }
    }

    private const string ShortcutArgumentPrefix = ShortcutGuiCommand + " --config ";
    private const string RegisteredShortcutDescription = "UE-DT Launcher per-user shortcut";
    private const string TemporaryShortcutPrefix = ".dt-launcher-";

    [SupportedOSPlatform("windows")]
    private static Mutex ShortcutMutex()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new(false, @"Global\UE-DT Launcher shortcuts v2 " + identity.User!.Value);
    }

    private static bool WaitForShortcutMutex(Mutex gate, TimeSpan timeout)
    {
        try { return gate.WaitOne(timeout); }
        catch (AbandonedMutexException) { return true; }
    }

    [SupportedOSPlatform("windows")]
    internal static void CleanInterruptedLauncherShortcuts(string launcherDirectory, string executableName)
    {
        using var gate = ShortcutMutex();
        if (!WaitForShortcutMutex(gate, TimeSpan.Zero)) return;
        try
        {
            var executable = Path.Combine(launcherDirectory, executableName);
            foreach (var folder in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.Programs })
                _ = LinkFailure(() => CleanInterruptedLinks(Environment.GetFolderPath(folder), executable));
        }
        finally { gate.ReleaseMutex(); }
    }

    [SupportedOSPlatform("windows")]
    internal static void CleanInterruptedLinks(string folder, string executable)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(folder)!, folder);
        using var identity = WindowsIdentity.GetCurrent();
        foreach (var path in Directory.EnumerateFiles(folder, "*.lnk"))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (name.StartsWith(TemporaryShortcutPrefix, StringComparison.Ordinal)) name = name[TemporaryShortcutPrefix.Length..];
            if (!Guid.TryParseExact(name, "N", out _)) continue;
            _ = LinkFailure(() => RemoveOwnedTemporaryLink(path, executable, identity.User!));
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RemoveOwnedTemporaryLink(string path, string executable, SecurityIdentifier owner)
    {
        if (LinkAttributes(path) is not { } attributes ||
            (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
            !Equals(new FileInfo(path).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)), owner)) return;
        using (var link = new WindowsShellLink(path))
        {
            if (link.Description != RegisteredShortcutDescription ||
                !SafePath.FileSystemComparer.Equals(link.TargetPath, executable) ||
                !link.Arguments.StartsWith(ShortcutArgumentPrefix, StringComparison.Ordinal)) return;
            var argument = link.Arguments[ShortcutArgumentPrefix.Length..];
            var config = argument.Length > 2 && argument[0] == '"' && argument[^1] == '"' ? argument[1..^1] : argument;
            if (config.Contains('"') || !Path.IsPathFullyQualified(config) || argument != NativeProcessFamily.QuoteWindows(config) ||
                !SafePath.FileSystemComparer.Equals(Path.GetDirectoryName(config), link.WorkingDirectory)) return;
        }
        File.Delete(path);
    }
    private sealed class ShortcutConflictException(string code) : IOException
    {
        internal string Code { get; } = code;
    }

    private static string? LinkFailure(Action action)
    {
        try { action(); return null; }
        catch (ShortcutConflictException error) { return error.Code; }
        catch (UnauthorizedAccessException) { return "file-access-denied"; }
        catch (Exception error) when (error is IOException or COMException or ArgumentException or
            PlatformNotSupportedException or InvalidOperationException or System.Security.SecurityException)
        { return "storage-failed"; }
    }

    private static FileAttributes? LinkAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    [SupportedOSPlatform("windows")]
    private static (string Target, string Arguments, string Directory)? ReadRegisteredLink(string path, string executable, string arguments)
    {
        if (LinkAttributes(path) is not { } attributes) return null;
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new ShortcutConflictException("shortcut-conflict");
        using var link = new WindowsShellLink(path);
        var targetMatches = SafePath.FileSystemComparer.Equals(link.TargetPath, executable);
        if (targetMatches && SafePath.FileSystemComparer.Equals(link.Arguments, arguments))
            return (link.TargetPath, link.Arguments, link.WorkingDirectory);
        if (link.Description != RegisteredShortcutDescription ||
            !string.Equals(Path.GetFileName(link.TargetPath), Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase) ||
            !link.Arguments.StartsWith(ShortcutArgumentPrefix, StringComparison.Ordinal) ||
            !targetMatches && (!Path.IsPathFullyQualified(link.TargetPath) || !SupportsConfigBoundShortcuts(link.TargetPath)))
            throw new ShortcutConflictException("shortcut-conflict");
        return (link.TargetPath, link.Arguments, link.WorkingDirectory);
    }

    [SupportedOSPlatform("windows")]
    private static void SaveRegisteredLauncherLink(string path, string executable, string arguments,
        string workingDirectory, bool switchProfile)
    {
        var existing = ReadRegisteredLink(path, executable, arguments);
        if (existing is { } link)
        {
            if (!switchProfile && !string.Equals(link.Arguments, arguments, StringComparison.OrdinalIgnoreCase))
                throw new ShortcutConflictException("shortcut-profile-conflict");
            if (Matches(link)) return;
            using var shortcut = new WindowsShellLink(path);
            if (shortcut.Description != RegisteredShortcutDescription)
            {
                if (SafePath.FileSystemComparer.Equals(link.Target, executable) &&
                    SafePath.FileSystemComparer.Equals(link.Arguments, arguments)) return;
                throw new ShortcutConflictException("shortcut-conflict");
            }
        }

        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $"{TemporaryShortcutPrefix}{Guid.NewGuid():N}.lnk");
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User!;
        try
        {
            using (var shortcut = new WindowsShellLink())
            {
                shortcut.TargetPath = executable;
                shortcut.Arguments = arguments;
                shortcut.WorkingDirectory = workingDirectory;
                shortcut.Description = RegisteredShortcutDescription;
                shortcut.Save(temporary);
            }
            if (ReadRegisteredLink(temporary, executable, arguments) is not { } staged || !Matches(staged))
                throw new IOException("The staged launcher shortcut did not round-trip.");
            var file = new FileInfo(temporary);
            var security = file.GetAccessControl(AccessControlSections.Owner);
            if (!owner.Equals(security.GetOwner(typeof(SecurityIdentifier))))
            {
                security.SetOwner(owner);
                file.SetAccessControl(security);
            }
            if (ReadRegisteredLink(path, executable, arguments) != existing)
                throw new ShortcutConflictException("shortcut-conflict");
            File.Move(temporary, path, overwrite: existing is not null);
            if (ReadRegisteredLink(path, executable, arguments) is not { } published || !Matches(published))
                throw new IOException("The saved launcher shortcut did not round-trip.");
        }
        finally
        {
            _ = LinkFailure(() => RemoveOwnedTemporaryLink(temporary, executable, owner));
        }

        bool Matches((string Target, string Arguments, string Directory) link) =>
            string.Equals(link.Target, executable, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(link.Arguments, arguments, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(link.Directory, workingDirectory, StringComparison.OrdinalIgnoreCase);
    }

    [SupportedOSPlatform("windows")]
    private static void RemoveLegacyLink(string path, string executable, string arguments, string legacyArguments,
        string workingDirectory, bool requireRegisteredDescription = false)
    {
        if (LinkAttributes(path) is not { } attributes ||
            (attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return;
        using (var link = new WindowsShellLink(path))
        {
            if (!string.Equals(link.TargetPath, executable, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(link.WorkingDirectory, workingDirectory, StringComparison.OrdinalIgnoreCase) ||
                (requireRegisteredDescription && link.Description != RegisteredShortcutDescription) ||
                !(string.Equals(link.Arguments, arguments, StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(link.Arguments, legacyArguments, StringComparison.OrdinalIgnoreCase))) return;
        }
        File.Delete(path);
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
        var clone = JsonSerializer.SerializeToNode(config, JsonFiles.Options)!.AsObject();
        clone["installDir"] = config.VersionedInstallRoot ?? config.InstallDir;
        clone["versionPolicy"] = "exact";
        clone["requestedVersion"] = version;
        clone["windowsIntegration"] = JsonSerializer.SerializeToNode(new WindowsIntegrationConfig(), JsonFiles.Options);
        if (!config.HasExplicitClientProfile) clone.Remove("clientProfile");
        var path = Path.Combine(root, version + ".json");
        Directory.CreateDirectory(root);
        if (!File.Exists(path))
        {
            JsonFiles.WriteAsync(path, clone).GetAwaiter().GetResult();
            return path;
        }

        SafePath.EnsureNoReparsePoints(root, path);
        var existing = JsonFiles.ReadAsync<JsonObject>(path).GetAwaiter().GetResult();
        if (existing["requestedVersion"]?.GetValue<string>() != version ||
            existing["versionPolicy"]?.GetValue<string>() != "exact")
            throw new InvalidDataException("The existing shortcut profile does not match the expected version.");
        var changed = clone.ContainsKey("clientProfile")
            ? !existing.ContainsKey("clientProfile") || !JsonNode.DeepEquals(existing["clientProfile"], clone["clientProfile"])
            : existing.Remove("clientProfile");
        if (changed)
        {
            if (clone.ContainsKey("clientProfile")) existing["clientProfile"] = clone["clientProfile"]?.DeepClone();
            JsonFiles.WriteAsync(path, existing).GetAwaiter().GetResult();
        }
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
