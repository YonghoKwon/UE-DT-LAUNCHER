namespace UeDtLauncher;

internal sealed class LauncherSlotWriteException() : IOException("런처 자체 업데이트 슬롯 안에는 저장할 수 없습니다.");

internal static class LauncherSlotPaths
{
    internal sealed record Location(string Bootstrap, string Directory);
    private static int _launcherEntryCount;
    private static readonly string[] EnvironmentDirectories =
    [
        "UE_DT_UI_PREFERENCES_DIR", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME", "XDG_STATE_HOME",
        "XDG_RUNTIME_DIR", "HOME", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "TEMP", "TMP", "TMPDIR",
        "DOTNET_BUNDLE_EXTRACT_BASE_DIR"
    ];

    internal static IDisposable ProtectLauncherWrites()
    {
        Interlocked.Increment(ref _launcherEntryCount);
        return new Entry();
    }

    private sealed class Entry : IDisposable
    {
        public void Dispose() => Interlocked.Decrement(ref _launcherEntryCount);
    }

    internal static IDisposable ProtectEnvironmentDirectories()
    {
        var scope = new EnvironmentScope();
        try
        {
            foreach (var name in EnvironmentDirectories)
            {
                var value = Environment.GetEnvironmentVariable(name);
                if (string.IsNullOrWhiteSpace(value)) continue;
                Location? slot;
                try { slot = Find(value); }
                catch (Exception error) when (error is ArgumentException or NotSupportedException) { continue; }
                if (slot is null) continue;

                // Linux named pipes use the process temp directory and have a short socket path limit.
                var safe = OperatingSystem.IsLinux() && name is ("TEMP" or "TMP" or "TMPDIR")
                    ? Writable("/tmp") : Writable(Path.Combine(slot.Bootstrap, "launcher-environment", name));
                if (!Directory.Exists(safe))
                {
                    if (OperatingSystem.IsLinux())
                        Directory.CreateDirectory(safe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                    else Directory.CreateDirectory(safe);
                }
                scope.Set(name, value, safe);
            }
            return scope;
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    private sealed class EnvironmentScope : IDisposable
    {
        private readonly Dictionary<string, string> _original = new(StringComparer.Ordinal);

        internal void Set(string name, string original, string value)
        {
            _original.Add(name, original);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose()
        {
            foreach (var (name, value) in _original) Environment.SetEnvironmentVariable(name, value);
        }
    }

    internal static void SnapshotChildEnvironment(System.Diagnostics.ProcessStartInfo start)
    {
        // On Unix, a ProcessStartInfo without an environment dictionary can inherit the native startup environment.
        // Materialize the managed values so the child receives the redirects made at our entry point.
        if (Volatile.Read(ref _launcherEntryCount) != 0) _ = start.Environment;
    }

    internal static void CheckWrite(string path)
    {
        if (Volatile.Read(ref _launcherEntryCount) != 0) Writable(path);
    }

    internal static void CheckWriteTree(string path)
    {
        if (Volatile.Read(ref _launcherEntryCount) != 0) WritableTree(path);
    }

    // Finding a reserved namespace protects writes. It does not authenticate an executable.
    internal static Location? Find(string path)
    {
        var full = Path.GetFullPath(path);
        return FindInPath(full) ?? FindInPath(PhysicalPath(full));
    }

    internal static bool MatchesRecordedExecutable(Location location, string executable, bool allowTrial, LauncherConfig? config = null)
    {
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var profile = Path.GetFileName(executable) is "UeDtLauncher.Developer.exe" or "UeDtLauncher.Developer"
            ? "developer" : "general";
        try
        {
            var update = new PortableLauncherUpdate(location.Bootstrap, platform, profile);
            var state = update.ReadState();
            var slots = update.ConfirmedSlots(state);
            if (allowTrial && state.Trial is { } trial) slots = slots.Append(trial);
            var slot = slots.FirstOrDefault(item => SafePath.FileSystemComparer.Equals(executable, update.Executable(item)));
            if (slot is null) return false;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            // Always run async verification on a worker thread so callers with a SynchronizationContext (e.g. Avalonia UI thread) never deadlock.
            Task.Run(() => config is null
                ? update.VerifyRecordedInventoryAsync(slot, timeout.Token)
                : update.VerifySlotAsync(config, slot, timeout.Token), timeout.Token).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or
            ArgumentException or InvalidOperationException or OperationCanceledException or System.Security.Cryptography.CryptographicException or
            System.Text.Json.JsonException or System.ComponentModel.Win32Exception) { return false; }
    }

    internal static string BootstrapExecutable(string executable) =>
        Find(Path.GetDirectoryName(executable)!) is { } location && MatchesRecordedExecutable(location, executable, allowTrial: false)
            ? Path.Combine(location.Bootstrap, Path.GetFileName(executable)) : executable;

    private static Location? FindInPath(string path)
    {
        for (var current = new DirectoryInfo(path); current?.Parent is { Parent: { } bootstrap } store; current = current.Parent)
        {
            if (!SafePath.FileSystemComparer.Equals(store.Name, PortableLauncherUpdate.VersionsDirectory)) continue;
            // Do not reserve every portable folder named launcher-versions. Update metadata
            // makes a candidate ambiguous even when the state record is damaged or absent.
            if (LooksLikeSlot(current.Name) && (File.Exists(Path.Combine(current.FullName, "launcher-build.json")) ||
                (File.Exists(Path.Combine(current.FullName, "manifest.json")) &&
                 File.Exists(Path.Combine(current.FullName, "manifest.sig"))) ||
                Directory.Exists(Path.Combine(bootstrap.FullName, "launcher-update-state"))))
                return new(bootstrap.FullName, current.FullName);
        }
        return null;
    }

    private static bool LooksLikeSlot(string name)
    {
        var separator = name.LastIndexOf('-');
        return separator > 0 && Version.TryParse(name.AsSpan(0, separator), out _) &&
            name.Length - separator == 65 && name[(separator + 1)..].All(Uri.IsHexDigit);
    }

    internal static string Default(string path)
    {
        var full = Path.GetFullPath(path);
        if (FindInPath(full) is { } slot)
            return Writable(Path.Combine(slot.Bootstrap, Path.GetRelativePath(slot.Directory, full)));
        var physical = PhysicalPath(full);
        return FindInPath(physical) is { } alias
            ? Writable(Path.Combine(alias.Bootstrap, Path.GetRelativePath(alias.Directory, physical))) : path;
    }

    internal static string Writable(string path)
    {
        if (Find(path) is not null)
            throw new LauncherSlotWriteException();
        return path;
    }

    internal static string WritableTree(string path)
    {
        Writable(path);
        var full = PhysicalPath(Path.GetFullPath(path));
        var store = SafePath.FileSystemComparer.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(full)),
            PortableLauncherUpdate.VersionsDirectory) ? full : Path.Combine(full, PortableLauncherUpdate.VersionsDirectory);
        if (Directory.Exists(store) && Directory.EnumerateDirectories(store).Any(slot => FindInPath(slot) is not null))
            throw new LauncherSlotWriteException();
        return path;
    }

    internal static string CreateTemporaryDirectory(string prefix)
    {
        var system = Path.GetTempPath();
        if (Find(system) is not { } slot) return Directory.CreateTempSubdirectory(prefix).FullName;
        var work = Writable(Path.Combine(slot.Bootstrap, prefix + Guid.NewGuid().ToString("N")));
        return (OperatingSystem.IsLinux()
            ? Directory.CreateDirectory(work, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)
            : Directory.CreateDirectory(work)).FullName;
    }

    private static string PhysicalPath(string path)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return path;
        var parent = path;
        var missing = new Stack<string>();
        while (!File.Exists(parent) && !Directory.Exists(parent) && Path.GetDirectoryName(parent) is { } ancestor)
        {
            missing.Push(Path.GetFileName(parent));
            parent = ancestor;
        }
        try
        {
            var physical = OperatingSystem.IsWindows() ? WindowsPathLease.ResolveExistingPath(parent) : LinuxFileAccess.ResolveRealPath(parent);
            foreach (var name in missing) physical = Path.Combine(physical, name);
            return physical;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return path; // The destination's existing access and no-link checks still apply.
        }
    }
}
