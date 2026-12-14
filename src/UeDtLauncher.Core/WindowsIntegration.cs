using System.ComponentModel;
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
public sealed record LauncherShortcutsResult(IReadOnlyList<string> Paths, IReadOnlyList<LauncherShortcutFailure> Failures)
{
    internal IReadOnlyDictionary<string, string> PathsByLocation { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> BackupPaths { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> PreservedPaths { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> ConflictPaths { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> UnreadableRegistrationPaths { get; init; } = new Dictionary<string, string>();
    internal IReadOnlyDictionary<string, string> PreservedRegistrationPaths { get; init; } = new Dictionary<string, string>();
}

public static class WindowsIntegration
{
    internal const string ShortcutGuiCommand = "shortcut-gui";
    private const string ConfigBoundShortcutDescription = "UE-DT Launcher config-bound-shortcuts-v1";

    [SupportedOSPlatform("windows")]
    internal static void SelectFileInExplorer(string path, Func<IntPtr, int>? selectItem = null)
    {
        var fullPath = Path.GetFullPath(path);
        var folder = PortableMaintenance.ExistingFolder(Path.GetDirectoryName(fullPath)!);
        using var paths = new WindowsPathLease();
        paths.PinDirectory(folder);
        using var file = WindowsPathLease.OpenBoundFile(fullPath);

        Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero, 0)); // Thread pool MTA
        try
        {
            Marshal.ThrowExceptionForHR(SHParseDisplayName(fullPath, IntPtr.Zero, out var item, 0, out _));
            try
            {
                // With an absolute item ID and a zero count, Explorer selects the item in its parent.
                Marshal.ThrowExceptionForHR(selectItem?.Invoke(item) ??
                    SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0));
            }
            finally { Marshal.FreeCoTaskMem(item); }
        }
        finally { CoUninitialize(); }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, IntPtr bindContext, out IntPtr item,
        uint attributesIn, out uint attributesOut);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(IntPtr folder, uint itemCount, IntPtr items, uint flags);

    internal static bool SupportsConfigBoundShortcuts(string executable)
    {
        try
        {
            return ReadConfigBoundShortcutSupport(executable);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool ReadConfigBoundShortcutSupport(string executable)
    {
        if (!OperatingSystem.IsWindows())
            return FileVersionInfo.GetVersionInfo(executable).Comments == ConfigBoundShortcutDescription;

        using var readable = File.Open(executable, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (readable.ReadByte() != 'M' || readable.ReadByte() != 'Z') return false;
        // FileVersionInfo hides native read errors as empty strings. Only a missing
        // version resource, or a successfully read resource with no marker, is conclusive.
        var nativePath = SafePath.ToWindowsExtendedPath(executable);
        var size = GetFileVersionInfoSizeW(nativePath, out _);
        if (size == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            // ERROR_RESOURCE_{DATA,TYPE,NAME,LANG}_NOT_FOUND.
            if (error is >= 1812 and <= 1815) return false;
            throw VersionReadFailure(error);
        }
        if (size > 1024 * 1024) throw new IOException("Launcher version resource exceeds the verification limit.");
        var data = Marshal.AllocHGlobal((int)size);
        try
        {
            if (!GetFileVersionInfoW(nativePath, 0, size, data))
                throw VersionReadFailure(Marshal.GetLastPInvokeError());
            var translations = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "040904B0", "040904E4", "04090000" };
            if (VerQueryValueW(data, @"\VarFileInfo\Translation", out var table, out var bytes) && bytes <= size)
            {
                for (var offset = 0; offset + 4 <= bytes; offset += 4)
                {
                    translations.Add($"{unchecked((ushort)Marshal.ReadInt16(table, offset)):X4}" +
                        $"{unchecked((ushort)Marshal.ReadInt16(table, offset + 2)):X4}");
                }
            }
            foreach (var translation in translations)
            {
                if (VerQueryValueW(data, $@"\StringFileInfo\{translation}\Comments", out var comments, out var length) &&
                    length == ConfigBoundShortcutDescription.Length + 1 &&
                    Marshal.PtrToStringUni(comments, (int)length - 1) == ConfigBoundShortcutDescription)
                    return true;
            }
            return false;
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    private static IOException VersionReadFailure(int error) =>
        new("Launcher version resource could not be read.", new Win32Exception(error));

    [DllImport("version.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetFileVersionInfoSizeW(string path, out uint handle);

    [DllImport("version.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileVersionInfoW(string path, uint handle, uint length, IntPtr data);

    [DllImport("version.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool VerQueryValueW(IntPtr data, string entry, out IntPtr value, out uint length);

    public static LauncherShortcutsResult CreateLauncherShortcuts(string configPath) =>
        CreateLauncherShortcuts(configPath, switchProfile: false);

    public static LauncherShortcutsResult CreateLauncherShortcuts(string configPath, bool switchProfile)
        => CreateLauncherShortcuts(configPath, switchProfile, replaceVerified: false);

    internal static LauncherShortcutsResult CreateLauncherShortcuts(string configPath, bool switchProfile, bool replaceVerified,
        bool disambiguateRegistration = false)
    {
        if (!OperatingSystem.IsWindows()) return new([], [new("windows", "unsupported-platform")]);
        return CreateLauncherShortcuts(configPath, Environment.ProcessPath,
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs), switchProfile, replaceVerified, disambiguateRegistration);
    }

    [SupportedOSPlatform("windows")]
    internal static LauncherShortcutsResult CreateLauncherShortcuts(string configPath, string? executable, string desktop,
        string programs, bool switchProfile = false, bool replaceVerified = false, bool disambiguateRegistration = false)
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
        var label = RegisteredShortcutLabel(fileName);
        if (label is null) return new([], [new("launcher", "launcher-unavailable")]);
        var legacyLabel = fileName == "UeDtLauncher.Developer.exe" ? "DT Launcher 개발자" : label;
        executable = LauncherSlotPaths.BootstrapExecutable(executable);
        if (!File.Exists(executable)) return new([], [new("launcher", "launcher-unavailable")]);
        if (!SupportsConfigBoundShortcuts(executable!))
            return new([], [new("launcher", "shortcut-launcher-upgrade-required")]);

        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(configPath.ToUpperInvariant())));
        var legacyLinkName = $"{legacyLabel} - {digest[..12]}.lnk";
        var configArgument = NativeProcessFamily.QuoteWindows(configPath);
        var arguments = ShortcutArgumentPrefix + configArgument;
        var legacyArguments = "gui --config " + configArgument;
        var paths = new List<string>(2);
        var pathsByLocation = new Dictionary<string, string>(2);
        var failures = new List<LauncherShortcutFailure>(2);
        var backups = new Dictionary<string, string>();
        var preserved = new Dictionary<string, string>();
        var conflicts = new Dictionary<string, string>();
        var unreadableRegistrations = new Dictionary<string, string>();
        var preservedRegistrations = new Dictionary<string, string>();
        var targetLinkNames = new Dictionary<string, string>(2);
        var workingDirectory = Path.GetDirectoryName(configPath)!;
        var locations = new[] { (Folder: desktop, Location: "desktop", BaseName: "DT Launcher"),
            (Folder: programs, Location: "start-menu", BaseName: label) };
        using var gate = ShortcutMutex();
        if (!WaitForShortcutMutex(gate, TimeSpan.FromSeconds(5))) return new([], [new("launcher", "shortcuts-busy")]);
        try
        {
            // Discover profile conflicts before creating either link. An unrelated file at
            // one location still permits a partial result at the other location.
            foreach (var (folder, location, baseName) in locations)
            {
                var linkName = baseName + ".lnk";
                targetLinkNames[location] = linkName;
                if (string.IsNullOrWhiteSpace(folder)) continue;
                var path = Path.Combine(folder, linkName);
                var code = LinkFailure(() =>
                {
                    LauncherSlotPaths.CheckWrite(folder);
                    _ = LinkFailure(() => CleanInterruptedLinks(folder, executable));
                    try { _ = ReadRegisteredLink(path, executable, arguments, workingDirectory); }
                    catch (ShortcutConflictException error) when (replaceVerified ||
                        disambiguateRegistration && error.Code == "shortcut-conflict")
                    {
                        using var identity = WindowsIdentity.GetCurrent();
                        using var scope = new WindowsPathLease();
                        scope.PinDirectory(folder);
                        bool otherRegistration;
                        OtherRegistrationState otherState = OtherRegistrationState.NotVerified;
                        string? otherConfigPath = null;
                        using (var file = WindowsPathLease.OpenBoundFile(path))
                        using (var link = new WindowsShellLink(path))
                        {
                            otherRegistration = IsOtherRegistrationLink(link, arguments, legacyArguments);
                            if (otherRegistration)
                                otherState = InspectOtherRegistration(link, out otherConfigPath);
                            if (!replaceVerified && (!otherRegistration ||
                                !identity.User!.Equals(file.GetAccessControl().GetOwner(typeof(SecurityIdentifier))) ||
                                otherState == OtherRegistrationState.NotVerified)) throw;
                            if (!otherRegistration)
                            {
                                if (!identity.User!.Equals(file.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))) throw;
                                if (!IsReplaceableLink(link, executable, arguments, legacyArguments, workingDirectory)) throw;
                            }
                        }
                        if (otherRegistration)
                        {
                            preserved[location] = path;
                            if (otherConfigPath is not null)
                            {
                                preservedRegistrations[location] = otherConfigPath;
                                if (otherState == OtherRegistrationState.UnreadableOrCorruptedConfig)
                                    unreadableRegistrations[location] = otherConfigPath;
                            }
                            var fallbackName = DisambiguatedShortcutName(baseName, executable, folder);
                            var fallbackPath = Path.Combine(folder, fallbackName);
                            try { _ = ReadRegisteredLink(fallbackPath, executable, arguments, workingDirectory); }
                            catch (ShortcutConflictException)
                            {
                                if (!replaceVerified || LinkAttributes(fallbackPath) is not { } fallbackAttributes ||
                                    (fallbackAttributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                                {
                                    conflicts[location] = fallbackPath;
                                    throw new ShortcutConflictException("shortcut-fallback-conflict");
                                }
                                using var fallbackFile = WindowsPathLease.OpenBoundFile(fallbackPath);
                                using var fallbackLink = new WindowsShellLink(fallbackPath);
                                if (!identity.User!.Equals(fallbackFile.GetAccessControl().GetOwner(typeof(SecurityIdentifier))) ||
                                    !IsReplaceableLink(fallbackLink, executable, arguments, legacyArguments, workingDirectory))
                                {
                                    conflicts[location] = fallbackPath;
                                    throw new ShortcutConflictException("shortcut-fallback-conflict");
                                }
                            }
                            targetLinkNames[location] = fallbackName;
                        }
                    }
                });
                if (code is not null) failures.Add(new(location, code));
            }
            if (!replaceVerified && failures.Any(failure => failure.Code == "shortcut-profile-conflict"))
                return new([], failures.AsReadOnly());

            foreach (var (folder, location, baseName) in locations)
            {
                if (failures.Any(failure => failure.Location == location)) continue;
                if (string.IsNullOrWhiteSpace(folder))
                {
                    failures.Add(new(location, "folder-unavailable"));
                    continue;
                }
                var linkName = targetLinkNames[location];
                var path = Path.Combine(folder, linkName);
                var writeFailure = LinkFailure(() =>
                {
                    using var scope = new WindowsPathLease();
                    scope.PinDirectory(folder, create: true);
                    SaveRegisteredLauncherLink(path, executable!, arguments, workingDirectory,
                        replaceVerified ? legacyArguments : null, backup => backups[location] = backup);
                });
                if (writeFailure is not null)
                {
                    conflicts.TryAdd(location, path);
                    failures.Add(new(location, writeFailure));
                    continue;
                }

                paths.Add(path);
                pathsByLocation[location] = path;
                var legacyPath = Path.Combine(folder, legacyLinkName);
                var cleanupFailure = LinkFailure(() =>
                {
                    RemoveLegacyLink(legacyPath, executable, arguments, legacyArguments, workingDirectory);
                    if (location == "desktop" && linkName != label + ".lnk")
                        RemoveLegacyLink(Path.Combine(folder, label + ".lnk"), executable, arguments, legacyArguments,
                            workingDirectory);
                });
                if (cleanupFailure is not null) failures.Add(new(location, "shortcut-cleanup-failed"));
            }
            return new(paths.AsReadOnly(), failures.AsReadOnly())
            {
                PathsByLocation = pathsByLocation,
                BackupPaths = backups,
                PreservedPaths = preserved,
                ConflictPaths = conflicts,
                UnreadableRegistrationPaths = unreadableRegistrations,
                PreservedRegistrationPaths = preservedRegistrations
            };
        }
        finally { gate.ReleaseMutex(); }
    }

    private const string ShortcutArgumentPrefix = ShortcutGuiCommand + " --config ";
    private const string LegacyShortcutArgumentPrefix = "gui --config ";
    private const string RegisteredShortcutDescription = "UE-DT Launcher per-user shortcut";

    private const int MaxFolderLabelLength = 48;
    private const int MaxShortcutPathLength = 240;

    internal static string DisambiguatedShortcutName(string baseName, string executable, string? targetFolder = null)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(executable)) ?? "";
        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
        var invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(folderName.Where(c => Array.IndexOf(invalid, c) < 0).ToArray()).Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(sanitized)) sanitized = "새 설치";
        var candidate = $"{baseName} ({sanitized}).lnk";
        var fullPathLength = string.IsNullOrEmpty(targetFolder) ? candidate.Length : targetFolder.Length + 1 + candidate.Length;
        if (sanitized.Length <= MaxFolderLabelLength && fullPathLength <= MaxShortcutPathLength)
            return candidate;

        var hash8 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())))[..8].ToLowerInvariant();
        var maxNameLength = string.IsNullOrEmpty(targetFolder)
            ? baseName.Length + " (".Length + MaxFolderLabelLength + ").lnk".Length
            : Math.Min(120, Math.Max(baseName.Length + " ().lnk".Length + hash8.Length, MaxShortcutPathLength - targetFolder.Length - 1));
        var overhead = baseName.Length + " (-).lnk".Length + hash8.Length;
        var maxPrefix = Math.Min(32, Math.Max(0, maxNameLength - overhead));
        if (maxPrefix <= 0) return $"{baseName} ({hash8}).lnk";
        var prefix = sanitized[..Math.Min(sanitized.Length, maxPrefix)].TrimEnd(' ', '.');
        return string.IsNullOrEmpty(prefix) ? $"{baseName} ({hash8}).lnk" : $"{baseName} ({prefix}-{hash8}).lnk";
    }

    [SupportedOSPlatform("windows")]
    internal static bool WithRegisteredLauncherShortcut(string executable, string configPath, Func<string, bool> use,
        string? desktop = null, string? programs = null, string? startup = null)
    {
        if (!File.Exists(executable) || !SupportsConfigBoundShortcuts(executable)) return false;
        var label = RegisteredShortcutLabel(Path.GetFileName(executable));
        if (label is null) return false;
        var arguments = ShortcutArgumentPrefix + NativeProcessFamily.QuoteWindows(configPath);
        var startupFolder = startup ?? Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        var folders = new List<(string Directory, string Name)>(4)
        {
            (desktop ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DT Launcher"),
            (programs ?? Environment.GetFolderPath(Environment.SpecialFolder.Programs), label),
            (startupFolder, "DT Launcher")
        };
        if (label != "DT Launcher") folders.Add((startupFolder, label));

        foreach (var (directory, name) in folders)
        {
            if (string.IsNullOrEmpty(directory)) continue;
            var candidates = new[] { name + ".lnk", DisambiguatedShortcutName(name, executable, directory) };
            foreach (var fileName in candidates)
            {
                var path = Path.Combine(directory, fileName);
                if (!File.Exists(path)) continue;
                var matched = false;
                using var paths = new WindowsPathLease();
                var failure = LinkFailure(() =>
                {
                    paths.PinDirectory(directory);
                    matched = ReadRegisteredLink(path, executable, arguments, Path.GetDirectoryName(configPath)!);
                });
                if (failure is not null || !matched) continue;
                using var file = WindowsPathLease.OpenBoundFile(path);
                if (ReadRegisteredLink(path, executable, arguments, Path.GetDirectoryName(configPath)!) && use(path))
                    return true;
            }
        }
        return false;
    }

    private static string? RegisteredShortcutLabel(string executableName) => executableName switch
    {
        "UeDtLauncher.exe" => "DT Launcher",
        "UeDtLauncher.Developer.exe" => "DT Launcher (개발자)",
        _ => null
    };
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
                _ = LinkFailure(() =>
                {
                    var path = Environment.GetFolderPath(folder);
                    if (!string.IsNullOrWhiteSpace(path)) LauncherSlotPaths.CheckWrite(path);
                    CleanInterruptedLinks(path, executable);
                });
        }
        finally { gate.ReleaseMutex(); }
    }

    [SupportedOSPlatform("windows")]
    internal static void CleanInterruptedLinks(string folder, string executable)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return;
        using var scope = new WindowsPathLease();
        scope.PinDirectory(folder);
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
        DeleteVerifiedLink(path, owner, link =>
        {
            if (link.Description != RegisteredShortcutDescription ||
                !SafePath.FileSystemComparer.Equals(link.TargetPath, executable) ||
                !link.Arguments.StartsWith(ShortcutArgumentPrefix, StringComparison.Ordinal)) return false;
            return IsConfigArgument(link.Arguments[ShortcutArgumentPrefix.Length..], link.WorkingDirectory);
        });
    }

    private static bool IsConfigArgument(string argument, string workingDirectory)
    {
        var config = argument.Length > 2 && argument[0] == '"' && argument[^1] == '"' ? argument[1..^1] : argument;
        return !config.Contains('"') && Path.IsPathFullyQualified(config) && argument == NativeProcessFamily.QuoteWindows(config) &&
            SafePath.FileSystemComparer.Equals(Path.GetDirectoryName(config), workingDirectory);
    }

    [SupportedOSPlatform("windows")]
    private static void DeleteVerifiedLink(string path, SecurityIdentifier owner, Func<WindowsShellLink, bool> matches)
        => _ = ChangeVerifiedLink(path, matches, owner, null, WindowsPathLease.DeleteVerifiedFile);

    [SupportedOSPlatform("windows")]
    internal static bool ChangeVerifiedLink(string path, Func<WindowsShellLink, bool> matches,
        SecurityIdentifier? requiredOwner, SecurityIdentifier? newOwner, Action<FileStream> change,
        Action? afterInspection = null)
    {
        if (LinkAttributes(path) is not { } attributes ||
            (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return false;
        using var scope = new WindowsPathLease();
        scope.PinDirectory(Path.GetDirectoryName(path)!);
        WindowsPathLease.FileIdentity expected;
        IdentityReference? owner;
        byte[] hash;
        const int maxLinkBytes = 1024 * 1024;
        using (var original = WindowsPathLease.OpenBoundFile(path))
        {
            owner = original.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
            if (requiredOwner is not null && !requiredOwner.Equals(owner)) return false;
            using var link = new WindowsShellLink(path);
            if (!matches(link)) return false;
            expected = WindowsPathLease.ReadIdentity(original.SafeFileHandle);
            hash = WindowsPathLease.SmallFileHash(original, maxLinkBytes);
        }
        afterInspection?.Invoke();
        var setOwner = newOwner is not null && !newOwner.Equals(owner);
        using var replacement = WindowsPathLease.OpenBoundFile(path, delete: true, setOwner);
        var security = replacement.GetAccessControl();
        if (!Equals(owner, security.GetOwner(typeof(SecurityIdentifier))) ||
            WindowsPathLease.ReadIdentity(replacement.SafeFileHandle) != expected ||
            !hash.AsSpan().SequenceEqual(WindowsPathLease.SmallFileHash(replacement, maxLinkBytes))) return false;
        if (setOwner)
        {
            security.SetOwner(newOwner!);
            replacement.SetAccessControl(security);
        }
        change(replacement);
        return true;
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
    private static bool ReadRegisteredLink(string path, string executable, string arguments, string workingDirectory)
    {
        if (LinkAttributes(path) is not { } attributes) return false;
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new ShortcutConflictException("shortcut-conflict");
        using var file = WindowsPathLease.OpenBoundFile(path);
        using var link = new WindowsShellLink(path);
        var targetMatches = SafePath.FileSystemComparer.Equals(link.TargetPath, executable);
        if (link.Description != RegisteredShortcutDescription || !targetMatches)
            throw new ShortcutConflictException("shortcut-conflict");
        if (!SafePath.FileSystemComparer.Equals(link.Arguments, arguments))
            throw new ShortcutConflictException("shortcut-profile-conflict");
        if (!SafePath.FileSystemComparer.Equals(link.WorkingDirectory, workingDirectory))
            throw new ShortcutConflictException("shortcut-conflict");
        return true;
    }

    [SupportedOSPlatform("windows")]
    private static bool IsOtherRegistrationLink(WindowsShellLink link, string arguments, string legacyArguments)
    {
        if (link.Description != RegisteredShortcutDescription) return false;
        if (link.Arguments.StartsWith(ShortcutArgumentPrefix, StringComparison.Ordinal))
            return IsConfigArgument(link.Arguments[ShortcutArgumentPrefix.Length..], link.WorkingDirectory) &&
                !SafePath.FileSystemComparer.Equals(link.Arguments, arguments);
        if (link.Arguments.StartsWith(LegacyShortcutArgumentPrefix, StringComparison.Ordinal))
            return IsConfigArgument(link.Arguments[LegacyShortcutArgumentPrefix.Length..], link.WorkingDirectory) &&
                !SafePath.FileSystemComparer.Equals(link.Arguments, legacyArguments);
        return false;
    }

    private enum OtherRegistrationState
    {
        NotVerified,
        Verified,
        UnreadableOrCorruptedConfig
    }

    [SupportedOSPlatform("windows")]
    private static OtherRegistrationState InspectOtherRegistration(WindowsShellLink link, out string? configPath)
    {
        configPath = null;
        var target = link.TargetPath;
        if (!Path.IsPathFullyQualified(target) || RegisteredShortcutLabel(Path.GetFileName(target)) is null)
            return OtherRegistrationState.NotVerified;
        var prefix = link.Arguments.StartsWith(ShortcutArgumentPrefix, StringComparison.Ordinal)
            ? ShortcutArgumentPrefix : LegacyShortcutArgumentPrefix;
        var config = link.Arguments[prefix.Length..].Trim('"');
        configPath = config;
        var assemblyName = Path.GetFileNameWithoutExtension(target);
        try
        {
            using var launcher = WindowsPortableStorage.OpenUpdateRegistration(target);
            if (!SupportsConfigBoundShortcuts(target) ||
                !string.Equals(FileVersionInfo.GetVersionInfo(target).OriginalFilename, assemblyName + ".dll", StringComparison.Ordinal))
                return OtherRegistrationState.NotVerified;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            InvalidOperationException or FormatException)
        { return OtherRegistrationState.NotVerified; }

        try
        {
            using var registration = WindowsPortableStorage.OpenUpdateRegistration(config);
            if (registration.Length > 1024 * 1024)
                return OtherRegistrationState.UnreadableOrCorruptedConfig;
            var settings = JsonSerializer.Deserialize<LauncherConfig>(registration, JsonFiles.Options);
            var profile = assemblyName == "UeDtLauncher.Developer" ? "developer" : "general";
            if (settings is null || settings.Security is null || settings.Security.TrustedSigningKeys is null ||
                settings.Security.TrustedSigningKeys.Any(key => key is null) || settings.Security.AllowedDownloadHosts is null ||
                settings.TargetPlatform != "windows-x64" || settings.ClientProfile != profile)
                return OtherRegistrationState.UnreadableOrCorruptedConfig;
            LauncherConfigValidator.Validate(settings);
            return OtherRegistrationState.Verified;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            JsonException or InvalidOperationException or FormatException)
        { return OtherRegistrationState.UnreadableOrCorruptedConfig; }
    }

    [SupportedOSPlatform("windows")]
    private static bool IsReplaceableLink(WindowsShellLink link, string executable, string arguments, string legacyArguments,
        string workingDirectory)
    {
        if (link.Description != RegisteredShortcutDescription ||
            !SafePath.FileSystemComparer.Equals(link.WorkingDirectory, workingDirectory) ||
            !(SafePath.FileSystemComparer.Equals(link.Arguments, arguments) ||
              SafePath.FileSystemComparer.Equals(link.Arguments, legacyArguments)) ||
            !Path.IsPathFullyQualified(link.TargetPath) ||
            !SafePath.FileSystemComparer.Equals(Path.GetFileName(link.TargetPath), Path.GetFileName(executable)))
            return false;
        try
        {
            using var oldTarget = WindowsPortableStorage.OpenUpdateRegistration(link.TargetPath);
            return SupportsConfigBoundShortcuts(link.TargetPath);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static bool HasIdenticalBackup(string path, SecurityIdentifier owner)
    {
        const int maxLinkBytes = 1024 * 1024;
        var folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return false;
        byte[] currentHash;
        using (var currentFile = WindowsPathLease.OpenBoundFile(path))
        {
            if (!owner.Equals(currentFile.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))) return false;
            currentHash = WindowsPathLease.SmallFileHash(currentFile, maxLinkBytes);
        }
        var prefix = Path.GetFileNameWithoutExtension(path) + " - 이전 ";
        foreach (var candidate in Directory.EnumerateFiles(folder, prefix + "*.lnk"))
        {
            if (LinkAttributes(candidate) is not { } attributes ||
                (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) continue;
            var matched = false;
            _ = LinkFailure(() =>
            {
                using var file = WindowsPathLease.OpenBoundFile(candidate);
                if (!owner.Equals(file.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))) return;
                var candidateHash = WindowsPathLease.SmallFileHash(file, maxLinkBytes);
                matched = currentHash.AsSpan().SequenceEqual(candidateHash);
            });
            if (matched) return true;
        }
        return false;
    }

    [SupportedOSPlatform("windows")]
    private static void SaveRegisteredLauncherLink(string path, string executable, string arguments,
        string workingDirectory, string? legacyArguments = null, Action<string>? backedUp = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User!;
        string? backup = null;
        var replaceWithoutNewBackup = false;
        try
        {
            if (ReadRegisteredLink(path, executable, arguments, workingDirectory)) return;
        }
        catch (ShortcutConflictException) when (legacyArguments is not null)
        {
            if (HasIdenticalBackup(path, owner))
                replaceWithoutNewBackup = true;
            else
                backup = Path.Combine(Path.GetDirectoryName(path)!,
                    $"{Path.GetFileNameWithoutExtension(path)} - 이전 {Guid.NewGuid():N}.lnk");
        }

        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $"{TemporaryShortcutPrefix}{Guid.NewGuid():N}.lnk");
        var replacedTemporary = replaceWithoutNewBackup
            ? Path.Combine(Path.GetDirectoryName(path)!, $"{TemporaryShortcutPrefix}{Guid.NewGuid():N}.lnk")
            : null;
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
            if (!ChangeVerifiedLink(temporary, link =>
                    link.Description == RegisteredShortcutDescription &&
                    SafePath.FileSystemComparer.Equals(link.TargetPath, executable) &&
                    SafePath.FileSystemComparer.Equals(link.Arguments, arguments) &&
                    SafePath.FileSystemComparer.Equals(link.WorkingDirectory, workingDirectory),
                    requiredOwner: null, newOwner: owner, file =>
                    {
                        var displaced = backup ?? replacedTemporary;
                        if (displaced is not null)
                        {
                            if (!ChangeVerifiedLink(path,
                                    link => IsReplaceableLink(link, executable, arguments, legacyArguments!, workingDirectory),
                                    owner, null, original => WindowsPathLease.PublishVerifiedFile(original, displaced)))
                                throw new ShortcutConflictException("shortcut-conflict");
                            if (backup is not null) backedUp?.Invoke(backup);
                        }
                        try { WindowsPathLease.PublishVerifiedFile(file, path); }
                        catch (IOException) when (displaced is not null)
                        {
                            _ = LinkFailure(() => ChangeVerifiedLink(displaced,
                                link => IsReplaceableLink(link, executable, arguments, legacyArguments!, workingDirectory),
                                owner, null, original => WindowsPathLease.PublishVerifiedFile(original, path)));
                            throw;
                        }
                        if (replacedTemporary is not null)
                        {
                            _ = LinkFailure(() => DeleteVerifiedLink(replacedTemporary, owner,
                                link => IsReplaceableLink(link, executable, arguments, legacyArguments!, workingDirectory)));
                        }
                    }))
                throw new IOException("The staged launcher shortcut changed before publication.");
            if (!ReadRegisteredLink(path, executable, arguments, workingDirectory))
                throw new IOException("The saved launcher shortcut did not round-trip.");
        }
        finally
        {
            _ = LinkFailure(() => RemoveOwnedTemporaryLink(temporary, executable, owner));
            if (replacedTemporary is not null)
                _ = LinkFailure(() => DeleteVerifiedLink(replacedTemporary, owner,
                    link => IsReplaceableLink(link, executable, arguments, legacyArguments!, workingDirectory)));
        }

    }

    [SupportedOSPlatform("windows")]
    private static void RemoveLegacyLink(string path, string executable, string arguments, string legacyArguments,
        string workingDirectory)
    {
        using var user = WindowsIdentity.GetCurrent();
        DeleteVerifiedLink(path, user.User!, link => link.Description == RegisteredShortcutDescription &&
            SafePath.FileSystemComparer.Equals(link.TargetPath, executable) &&
            SafePath.FileSystemComparer.Equals(link.WorkingDirectory, workingDirectory) &&
            (SafePath.FileSystemComparer.Equals(link.Arguments, arguments) ||
             SafePath.FileSystemComparer.Equals(link.Arguments, legacyArguments)));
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
        LauncherSlotPaths.CheckWrite(root);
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
            CreateLauncherShortcut(Path.Combine(folder, shortcutName + ".lnk"), launcherTargetPath, arguments, integration.IconPath);
            log?.Invoke("Integration", "Start menu shortcut created.", null);
        }

        if (integration.RegisterAppEntry)
        {
            var registrationPath = LauncherSlotPaths.Default(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(launcherTargetPath))!, "windows-app-registration.txt"));
            LauncherSlotPaths.CheckWrite(registrationPath);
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
        LauncherSlotPaths.CheckWrite(root);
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
        LauncherSlotPaths.CheckWrite(shortcutPath);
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
