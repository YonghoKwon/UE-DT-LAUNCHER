namespace UeDtLauncher;

internal sealed class LauncherLogPaths
{
    private readonly string[] _protected;
    private readonly string _home = GetFolder(Environment.SpecialFolder.UserProfile);
    private readonly string _local = GetFolder(Environment.SpecialFolder.LocalApplicationData);

    internal LauncherLogPaths(LauncherConfig? config = null, string? configPath = null)
    {
        var configured = config is null ? [] : new[]
        {
            config.InstallDir, config.ConfiguredInstallRoot, config.VersionedInstallRoot, config.StateRootDir,
            config.StagingDir, config.BackupDir, config.PortableShortInstallRoot, config.SelfUpdate?.InstallDir,
            config.ProjectAssetsDir, config.RuntimeData?.RootDirectory, config.InstalledManifestPath,
            config.InstallStatePath, config.AppPidPath
        }.Concat(config.Projects?.Select(project => project?.InstallPath) ?? [])
            .Concat(config.PortableInstallLocations?.Values.Select(location => location?.InstallDirectory) ?? []);
        _protected = configured.Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => configPath is null ? Path.GetFullPath(path!) : LauncherPaths.ResolveConfigRelative(configPath, path!))
            .Append(RuntimeDataPolicy.DefaultRoot())
            .Concat(new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyVideos }
                .Select(GetFolder))
            .Concat(Path.IsPathFullyQualified(_home) ? new[] { "Desktop", "Documents", "Downloads", "Music", "Pictures", "Videos" }
                .Select(name => Path.Combine(_home, name)) : [])
            .Where(Path.IsPathFullyQualified).SelectMany(WithPhysicalPath).Distinct(SafePath.FileSystemComparer).ToArray();
    }

    internal bool AllowsDirectory(string path, bool dedicated = false) =>
        WithPhysicalPath(path).All(directory => !IsTopLevel(directory) && (dedicated || !HasComponent(directory, "RuntimeAttempts")) &&
            AllowsLexicalFile(directory) && !_protected.Any(root => LogFileCleanup.IsWithin(root, directory)));

    internal bool AllowsFile(string path) =>
        WithPhysicalPath(Path.GetDirectoryName(path)!).All(directory => AllowsLexicalFile(Path.Combine(directory, Path.GetFileName(path))));

    private bool AllowsLexicalFile(string path) =>
        !HasComponent(path, "Saved") && !HasComponent(path, "RuntimeData") && !HasComponent(path, "UserDir") &&
        !_protected.Any(root => LogFileCleanup.IsWithin(path, root));

    private bool IsTopLevel(string path) =>
        new[] { _home, _local, Path.GetPathRoot(path), AppContext.BaseDirectory }.Any(root =>
            !string.IsNullOrEmpty(root) && SafePath.FileSystemComparer.Equals(Path.TrimEndingDirectorySeparator(root),
                Path.TrimEndingDirectorySeparator(path)));

    private static bool HasComponent(string path, string component) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Contains(component, StringComparer.OrdinalIgnoreCase);

    private static string GetFolder(Environment.SpecialFolder folder) =>
        Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);

    private static IEnumerable<string> WithPhysicalPath(string path)
    {
        yield return path;
        if (!Directory.Exists(path) && !File.Exists(path)) yield break;
        if (OperatingSystem.IsWindows()) yield return WindowsPathLease.ResolveExistingPath(path);
        if (OperatingSystem.IsLinux()) yield return LinuxFileAccess.ResolveRealPath(path);
    }
}
