using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

internal sealed record WindowsUninstallAccount(string DataRoot, string ReceiptRoot, string Profile,
    string Desktop, string Programs, string Startup, string? VerificationRoot = null)
{
    [SupportedOSPlatform("windows")]
    internal static WindowsUninstallAccount Current() => new(
        WindowsPortableStorage.LocalDataRoot(), Path.Combine(WindowsPortableStorage.LocalDataRoot(), "uninstall-receipts"),
        LauncherBuildInfo.Profile, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs), Environment.GetFolderPath(Environment.SpecialFolder.Startup),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal string ConfigurationFor(string launcherRoot) =>
        EnrollmentWizard.WindowsUserConfiguration(launcherRoot, DataRoot, Profile);

    internal ManagedLauncherPathLayout CredentialLayout => new(DataRoot, Path.Combine(DataRoot, "config"),
        Path.Combine(DataRoot, "state"), Path.Combine(DataRoot, "apps"), Path.Combine(DataRoot, "logs"),
        Path.Combine(DataRoot, "credentials"));
}

internal sealed class UninstallRegistrations(string selected, string launcherRoot, WindowsUninstallAccount? windowsAccount = null)
{
    private static StringComparer Paths => SafePath.FileSystemComparer;
    private readonly HashSet<string> candidates = new(Paths);
    private readonly HashSet<string> unknown = new(Paths);
    private readonly Dictionary<string, LauncherConfig> other = new(Paths);
    private readonly List<Shortcut> shortcuts = [];
    internal sealed record Shortcut(string Path, string Configuration, string Executable, bool ProductLink);
    internal IReadOnlyList<Shortcut> Shortcuts => shortcuts;
    internal IReadOnlyCollection<string> Unknown => unknown;
    internal int OtherCount => other.Count;

    internal void Discover()
    {
        foreach (var root in new[] { Path.GetDirectoryName(selected)!, launcherRoot }.Distinct(Paths))
            Scan(root, () =>
            {
                foreach (var path in Directory.EnumerateFiles(root, "*.json")) ReadNeighbor(path);
            });
        if (OperatingSystem.IsWindows())
        {
            var account = windowsAccount ?? WindowsUninstallAccount.Current();
            var profiles = Path.Combine(account.DataRoot, "profiles");
            Scan(profiles, () =>
            {
                foreach (var directory in Directory.EnumerateDirectories(profiles))
                {
                    var path = Path.Combine(directory, "launcher.config.json");
                    ReadKnown(path, optional: true);
                }
            });
            if (account.Desktop.Length > 0) ReadShortcuts(account.Desktop, recursive: false);
            if (account.Programs.Length > 0) ReadShortcuts(account.Programs, recursive: true);
            if (account.Startup.Length > 0) ReadShortcuts(account.Startup, recursive: false);
            var owner = RuntimeIdentities.Current().Owner;
            foreach (var process in Process.GetProcessesByName("UeDtLauncher")
                .Concat(Process.GetProcessesByName("UeDtLauncher.Developer")))
            {
                using (process)
                {
                    if (process.Id == Environment.ProcessId) continue;
                    string? image = null;
                    try
                    {
                        image = RuntimeIdentities.ReadWindowsImage(process.Id);
                        if (RuntimeIdentities.Read(process.Id).Owner != owner) continue;
                        if (WindowsLauncherCommandLine.Read(process) is { } args)
                            ReadProcessConfig(args, Path.GetDirectoryName(image)!);
                    }
                    catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is NotSupportedException)
                    {
                        if (!process.HasExited && (image is null ||
                            SafePath.IsInside(launcherRoot, image, SafePath.FileSystemComparison) ||
                            SafePath.IsInside(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), image, SafePath.FileSystemComparison)))
                            unknown.Add(launcherRoot);
                    }
                }
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            var home = LinuxFileAccess.AccountHome();
            foreach (var root in new[] { home, Path.Combine(home, ".config", "uedt-launcher"), Path.Combine(home, "uedt-launcher") })
                ReadKnown(Path.Combine(root, "launcher.config.json"), optional: true);
            foreach (var root in new[] { launcherRoot, Path.Combine(home, "uedt-launcher") }.Distinct(Paths))
            {
                var receipt = Path.Combine(root, ".linux-enrollment.json");
                Scan(receipt, () =>
                {
                    using var input = Open(receipt);
                    using var document = JsonDocument.Parse(input);
                    if (document.RootElement.TryGetProperty("config", out var value) && value.GetString() is { } path &&
                        Path.IsPathFullyQualified(path))
                        ReadKnown(Path.GetFullPath(path), optional: false);
                    else unknown.Add(receipt);
                });
            }
            DiscoverLinuxProcesses();
        }
    }

    internal bool Shares(string path, bool includeLogs = false, bool projectRemoval = false)
    {
        var identity = LogDirectoryIdentity.Read(path);
        return other.Any(pair => PathsFor(pair.Key, pair.Value, includeLogs, projectRemoval).Any(otherPath =>
            Overlap(path, otherPath) || identity.Overlaps(LogDirectoryIdentity.Read(otherPath))));
    }

    internal bool SharesCredential(string name) => other.Values.Any(config =>
        Paths.Equals(name, config.Security.CredentialName));

    internal bool MentionsOtherRegistration(string text) => other.Any(pair =>
        HasCompleteValue(text, pair.Key, @"A-Za-z0-9._/\\:-", SafePath.FileSystemComparison) ||
        pair.Value.Security.CredentialName is { Length: > 0 } name &&
        HasCompleteValue(text, name, "A-Za-z0-9._-", StringComparison.OrdinalIgnoreCase));

    private static bool HasCompleteValue(string text, string value, string continuations, StringComparison comparison) =>
        Regex.IsMatch(text, $"(?<![{continuations}]){Regex.Escape(value)}(?![{continuations}])",
            comparison == StringComparison.OrdinalIgnoreCase ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant : RegexOptions.CultureInvariant);

    internal bool ReferencesExecutable(string executable) =>
        shortcuts.Any(link => !Paths.Equals(link.Configuration, selected) && Paths.Equals(link.Executable, executable));

    internal bool SharesWindowsLauncherStorage(string executable, WindowsUninstallAccount account)
    {
        var slots = Path.Combine(launcherRoot, PortableLauncherUpdate.VersionsDirectory);
        if (shortcuts.Any(link => !Paths.Equals(link.Configuration, selected) &&
            (Paths.Equals(link.Executable, executable) || SafePath.IsInside(slots, link.Executable, SafePath.FileSystemComparison))))
            return true;
        if (unknown.Any(path => Overlap(launcherRoot, path))) return true;
        return new[] { "general", "developer" }.Any(profile =>
        {
            var path = EnrollmentWizard.WindowsUserConfiguration(launcherRoot, account.DataRoot, profile);
            return other.ContainsKey(path) || unknown.Contains(path);
        });
    }

    private static IEnumerable<string> PathsFor(string configPath, LauncherConfig config, bool includeLogs, bool projectRemoval) =>
        new[] { config.InstallDir, config.StateRootDir, config.PortableShortInstallRoot, config.RuntimeData?.RootDirectory,
                includeLogs || projectRemoval ? config.LogDir : null, projectRemoval ? configPath : null }
            .Concat(config.PortableInstallLocations?.Values.Select(location => location.InstallDirectory) ?? [])
            .Concat(projectRemoval ? VersionedRegistrationTracks(config) : [])
            .Concat(config.Projects.Select(project => project.InstallPath))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => LauncherPaths.ResolveConfigRelative(configPath, path!));

    private static IEnumerable<string> VersionedRegistrationTracks(LauncherConfig config)
    {
        foreach (var key in config.PortableInstallLayouts?.Keys.AsEnumerable() ?? [])
        {
            var root = PortableInstallLocations.VersionedTrackRoot(config, key)!;
            if (key.Split('/') is ["short", "track", var project, var environment, var channel, var platform] &&
                Paths.Equals(platform, config.TargetPlatform))
            {
                try
                {
                    ReleaseSidecar.Segment(project);
                    KnownValues.ValidateReleaseTuple(platform, environment, channel);
                    root = SafePath.ResolveInside(root, $"{project}/{environment}/{channel}");
                }
                catch (Exception error) when (error is InvalidDataException or ArgumentException)
                { /* Keep the whole configured root if its track cannot be resolved. */ }
            }
            yield return root;
        }
    }

    internal static bool Overlap(string first, string second) => Paths.Equals(first, second) ||
        SafePath.IsInside(first, second, SafePath.FileSystemComparison) ||
        SafePath.IsInside(second, first, SafePath.FileSystemComparison);

    private void ReadNeighbor(string path)
    {
        if (Paths.Equals(path, selected) || IsAuxiliary(Path.GetFileName(path))) return;
        Scan(path, () =>
        {
            using var input = Open(path);
            SkipConfigurationPreamble(input);
            using var document = JsonDocument.Parse(input);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.EnumerateObject().Any(p => ConfigurationProperties.Contains(p.Name)))
                AddConfiguration(path, document.RootElement);
            else if (Path.GetFileName(path).Contains("config", StringComparison.OrdinalIgnoreCase))
                unknown.Add(path);
        });
    }

    private static readonly HashSet<string> ConfigurationProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "deploymentMode", "installDir", "stateRootDir", "manifestUrl", "catalogUrl", "distributionServerUrl",
        "portableInstallLocations", "portableInstallLayouts", "clientProfile", "targetPlatform"
    };

    private static bool IsAuxiliary(string name) =>
        name is "company-enrollment.json" or ".linux-enrollment.json" or "launcher-base-approval.json" or
            "launcher-build.json" or "enrollment-session.json" ||
        name.EndsWith(".doctor.json", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".enroll.json", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".first-launch-pending.json", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".first-launch-complete.json", StringComparison.OrdinalIgnoreCase);

    private void ReadKnown(string path, bool optional)
    {
        if (Paths.Equals(path, selected) || !candidates.Add(path)) return;
        if (!optional && PortableUninstallFiles.Attributes(path) is null)
        {
            unknown.Add(path);
            return;
        }
        Scan(path, () =>
        {
            using var input = Open(path);
            SkipConfigurationPreamble(input);
            using var document = JsonDocument.Parse(input);
            AddConfiguration(path, document.RootElement);
        });
    }

    internal static FileStream Open(string path)
    {
        if (PortableUninstallFiles.Attributes(path) is not { } attributes ||
            (attributes & FileAttributes.Directory) != 0) throw new IOException("설정 파일을 확인하세요.");
        var stream = OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(path) : File.OpenRead(path);
        if (stream.Length is > 0 and <= 2 * 1024 * 1024) return stream;
        stream.Dispose();
        throw new IOException("설정 파일의 크기를 확인하세요.");
    }

    internal static LauncherConfig ReadConfiguration(FileStream input)
    {
        SkipConfigurationPreamble(input);
        return JsonSerializer.Deserialize<LauncherConfig>(input, JsonFiles.Options) ?? throw new InvalidDataException();
    }

    private static void SkipConfigurationPreamble(FileStream input)
    {
        if (!OperatingSystem.IsWindows() || input.Length < 3) return;
        Span<byte> prefix = stackalloc byte[3];
        input.ReadExactly(prefix);
        if (!JsonFiles.WithoutUtf8Preamble(prefix).IsEmpty) input.Position = 0;
    }

    private void AddConfiguration(string path, JsonElement document)
    {
        if (document.ValueKind != JsonValueKind.Object ||
            document.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() !=
            document.EnumerateObject().Count())
            throw new JsonException("설정 파일의 형식을 확인하세요.");
        var config = document.Deserialize<LauncherConfig>(JsonFiles.Options) ?? throw new JsonException();
        if (config.Security is null || config.Projects is null) throw new JsonException();
        other[path] = config;
    }

    private void Scan(string path, Action scan)
    {
        try
        {
            if (PortableUninstallFiles.Attributes(path).HasValue) scan();
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is COMException)
        {
            unknown.Add(path);
        }
    }

    [SupportedOSPlatform("windows")]
    internal void ReadShortcuts(string root, bool recursive) => Scan(root, () =>
    {
        foreach (var path in Directory.EnumerateFiles(root, "*.lnk"))
            Scan(path, () =>
            {
                using var link = new WindowsShellLink(path);
                if (!Paths.Equals(Path.GetFileName(link.TargetPath), "UeDtLauncher.exe") &&
                    !Paths.Equals(Path.GetFileName(link.TargetPath), "UeDtLauncher.Developer.exe")) return;
                var args = WindowsLauncherCommandLine.Split("launcher " + link.Arguments);
                var config = ConfigArgument(args, link.WorkingDirectory);
                if (config is null)
                {
                    unknown.Add(path);
                    return;
                }
                var owned = link.Description == "UE-DT Launcher per-user shortcut" &&
                    Paths.Equals(link.WorkingDirectory, Path.GetDirectoryName(config));
                shortcuts.Add(new(path, config, link.TargetPath, owned));
                ReadKnown(config, optional: false);
            });
        if (recursive)
            foreach (var child in Directory.EnumerateDirectories(root))
                ReadShortcuts(child, recursive: true);
    });

    [SupportedOSPlatform("linux")]
    private void DiscoverLinuxProcesses()
    {
        foreach (var path in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(path), out var pid) || pid == Environment.ProcessId) continue;
            try
            {
                var name = File.ReadAllText(Path.Combine(path, "comm")).TrimEnd();
                if (!name.StartsWith("UeDtLauncher", StringComparison.Ordinal)) continue;
                var executable = new FileInfo(Path.Combine(path, "exe")).LinkTarget;
                if (executable is null || Path.GetFileName(executable) is not ("UeDtLauncher" or "UeDtLauncher (deleted)")) continue;
                var args = File.ReadAllText(Path.Combine(path, "cmdline")).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                var cwd = new FileInfo(Path.Combine(path, "cwd")).LinkTarget;
                if (cwd is null) unknown.Add(launcherRoot);
                else ReadProcessConfig(args, cwd);
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
            {
                // The selected install and registrations are still checked separately.
                // A short-lived process may disappear between reading these proc entries.
                if (Directory.Exists(path) && LinuxFileAccess.InspectPathIdentity(path)?.Uid == LinuxFileAccess.EffectiveUserId)
                    unknown.Add(launcherRoot);
            }
        }
    }

    private void ReadProcessConfig(string[] args, string workingDirectory)
    {
        if (ConfigArgument(args, workingDirectory) is { } path) ReadKnown(path, optional: false);
        else ReadKnown(Path.Combine(workingDirectory, "launcher.config.json"), optional: true);
    }

    private static string? ConfigArgument(string[] args, string directory)
    {
        var index = Array.FindIndex(args, arg => arg.Equals("--config", StringComparison.OrdinalIgnoreCase));
        if (index < 0 || index + 1 >= args.Length) return null;
        var value = args[index + 1];
        return Path.IsPathFullyQualified(value) ? Path.GetFullPath(value) : Path.GetFullPath(value, directory);
    }
}

[SupportedOSPlatform("windows")]
internal static class WindowsLauncherCommandLine
{
    internal static string[]? Read(Process process)
    {
        const int commandLineInformation = 60;
        _ = NtQueryInformationProcess(process.SafeHandle, commandLineInformation, IntPtr.Zero, 0, out var size);
        if (size is < 16 or > 128 * 1024) return null;
        var data = Marshal.AllocHGlobal(size);
        try
        {
            if (NtQueryInformationProcess(process.SafeHandle, commandLineInformation, data, size, out _) != 0) return null;
            var length = (ushort)Marshal.ReadInt16(data);
            var value = Marshal.ReadIntPtr(data, IntPtr.Size);
            var offset = value.ToInt64() - data.ToInt64();
            return offset < 0 || length % 2 != 0 || offset + length > size
                ? null : Split(Marshal.PtrToStringUni(value, length / 2)!);
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    internal static string[] Split(string commandLine)
    {
        var pointer = CommandLineToArgvW(commandLine, out var count);
        if (pointer == IntPtr.Zero) throw new IOException("런처 명령 인수를 확인할 수 없습니다.");
        try
        {
            var result = new string[count];
            for (var index = 0; index < count; index++)
                result[index] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, index * IntPtr.Size))!;
            return result;
        }
        finally { _ = LocalFree(pointer); }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(Microsoft.Win32.SafeHandles.SafeProcessHandle process,
        int informationClass, IntPtr information, int length, out int needed);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
