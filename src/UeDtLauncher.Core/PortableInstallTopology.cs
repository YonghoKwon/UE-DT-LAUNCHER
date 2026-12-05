namespace UeDtLauncher;

internal enum InstallRootKind { Simple, Short, Versioned }

internal static class PortableInstallTopology
{
    private sealed record Root(InstallRootKind Kind, string? Directory, string? Base, string? Key = null,
        bool Calculated = false, bool DefaultBase = false);

    internal static void CheckBound(LauncherConfig config, SimpleInstallLayout? simple, params string[] additionalPaths)
    {
        if (config.SelectedRelease is not { } release) return;
        if (simple is null)
        {
            CheckRuntime(config, config.InstallDir, InstallRootKind.Versioned, release, release.ReleaseId, []);
            return;
        }

        var kind = simple.IsShort ? InstallRootKind.Short : InstallRootKind.Simple;
        CheckRuntime(config, simple.Root, kind, release, simple.LocationKey(release),
            [simple.Previous, simple.LockPath, .. additionalPaths]);
    }

    private static void CheckRuntime(LauncherConfig config, string directory, InstallRootKind kind,
        ReleaseSelection release, string ownKey, string[] paths)
    {
        if (Applies(config, release))
            Check(config, directory, kind, null, release, ownKey, paths,
                RuntimeRoots(config, release, [directory, .. paths]), checkBases: false);
    }

    private static bool Applies(LauncherConfig config, ReleaseSelection release) =>
        !config.IsManagedDeployment && PortableInstallLocations.SupportsPlatform(release.Platform) &&
        !string.IsNullOrWhiteSpace(config.DistributionServerUrl);

    internal static void Check(LauncherConfig config, string directory, InstallRootKind kind,
        string? basePath, ReleaseSelection release, string? ownKey, params string[] additionalPaths)
    {
        if (!Applies(config, release)) return;
        Check(config, directory, kind, basePath, release, ownKey, additionalPaths, Enumerate(config, release));
    }

    internal static void CheckDefaultVersionedChange(LauncherConfig config, string root, ReleaseSelection release)
    {
        var proposed = config.CopyForSimpleWork();
        proposed.VersionedInstallRoot = root;
        var entries = Enumerate(proposed, release).ToArray();
        var reserved = entries.Where(entry => !entry.Calculated).ToArray();
        // A global root change affects every track that uses the default. Generated
        // versioned track subtrees are disjoint; check them against all stored roots.
        foreach (var entry in entries.Where(entry => entry.Calculated && entry.Kind == InstallRootKind.Versioned))
        {
            if (entry.Key!.Split('/') is not ["short", "track", var project, var environment, var channel, _]) continue;
            Check(proposed, entry.Directory!, InstallRootKind.Versioned, root,
                release with { ProjectId = project, Environment = environment, Channel = channel },
                ownKey: null, [], reserved);
        }
    }

    private static void Check(LauncherConfig config, string directory, InstallRootKind kind, string? basePath,
        ReleaseSelection release, string? ownKey, string[] additionalPaths, IEnumerable<Root> roots, bool checkBases = true)
    {
        var trackKey = PortableInstallLocations.ShortKey(release.ProjectId, release.Environment, release.Channel, release.Platform);
        var paths = new[] { directory }.Concat(additionalPaths).ToArray();
        foreach (var other in roots)
        {
            var sameTrack = Same(other.Key, trackKey);
            if (other.Kind == kind && (Same(other.Key, ownKey) || sameTrack && kind == InstallRootKind.Versioned) ||
                other.Calculated && sameTrack) continue;
            if (other.Directory is { } owned)
            {
                var reserved = ReservedPaths(other.Kind, owned);
                foreach (var path in paths)
                    foreach (var protectedPath in reserved)
                        if (Overlaps(path, protectedPath))
                            throw Conflict(path, protectedPath, Same(path, SimpleInstallLayout.PreviousPath(directory)));
            }
            if (!checkBases) continue;
            if (kind != InstallRootKind.Versioned && other.Base is { } container)
                foreach (var path in paths)
                    if (SafePath.IsInside(path, container, SafePath.FileSystemComparison) ||
                        kind == InstallRootKind.Simple && Overlaps(path, container))
                        throw Conflict(path, container, Same(path, SimpleInstallLayout.PreviousPath(directory)));

            if (other.Kind == kind) continue;
            var left = basePath ?? directory;
            var right = other.Base ?? other.Directory;
            if (right is null || !Overlaps(left, right)) continue;
            // The original layouts can share the configured default container. Their
            // projected install directories above still have to be disjoint.
            if (kind != InstallRootKind.Simple && other.Kind != InstallRootKind.Simple &&
                Same(left, right) && (other.DefaultBase || sameTrack || Same(left, config.VersionedInstallRoot))) continue;
            throw Conflict(left, right);
        }
    }

    private static IEnumerable<Root> RuntimeRoots(LauncherConfig config, ReleaseSelection selection, string[] candidates)
    {
        foreach (var root in Enumerate(config, selection))
        {
            if (root.Directory is not { } directory) continue;
            if (root.Kind != InstallRootKind.Versioned)
            {
                if (!root.Calculated || Directory.Exists(directory) || Directory.Exists(SimpleInstallLayout.PreviousPath(directory)))
                    yield return root;
                continue;
            }
            if (root.Key?.Split('/').Length == 5)
            {
                // A saved move identifies a release folder. Its ancestors can contain
                // independent installations and are not owned by the moved release.
                yield return root;
                continue;
            }
            if (!candidates.Any(candidate => Overlaps(candidate, directory)) || !ExistingDirectory(directory)) continue;
            SafePath.EnsureNoReparsePoints(Path.GetPathRoot(directory)!, directory);
            foreach (var version in Directory.EnumerateDirectories(directory))
            {
                if (SafePath.IsReparsePoint(version))
                {
                    yield return root with { Directory = version };
                    continue;
                }
                var installed = Path.Combine(version, selection.Platform);
                if (ExistingDirectory(installed)) yield return root with { Directory = installed };
            }
        }
    }

    private static bool ExistingDirectory(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.Directory) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static IEnumerable<ProtectedInstallPath> SavedPathsForDirectMove(LauncherConfig config)
    {
        foreach (var (key, location) in SavedLocations(config, config.TargetPlatform))
        {
            var kind = key.StartsWith("simple/", SafePath.FileSystemComparison) ||
                       key.StartsWith("short/track/", SafePath.FileSystemComparison)
                ? InstallRootKind.Simple : InstallRootKind.Versioned;
            foreach (var path in ReservedPaths(kind, location.InstallDirectory))
                yield return new("다른 프로젝트에 저장된 설치 위치", path);
        }
    }

    private static string[] ReservedPaths(InstallRootKind kind, string directory) => kind == InstallRootKind.Versioned
        ? [directory] : [directory, SimpleInstallLayout.PreviousPath(directory), SingleInstanceLock.LockPathFor(directory)];

    private static IEnumerable<(string Key, PortableInstallLocationOverride Location)> SavedLocations(LauncherConfig config, string platform)
    {
        foreach (var key in config.PortableInstallLocations?.Keys.AsEnumerable() ?? [])
            if (key.EndsWith("/" + platform, SafePath.FileSystemComparison) &&
                PortableInstallLocations.Find(config, key, platform) is { } location)
                yield return (key, location);
    }

    private static IEnumerable<Root> Enumerate(LauncherConfig config, ReleaseSelection selection)
    {
        var versionedBase = config.VersionedInstallRoot;
        var shortBase = config.PortableShortInstallRoot;
        if (versionedBase is not null) yield return new(InstallRootKind.Versioned, null, versionedBase, DefaultBase: true);
        if (shortBase is not null) yield return new(InstallRootKind.Short, null, shortBase, DefaultBase: true);

        var projects = new HashSet<string>(SafePath.FileSystemComparer) { selection.ProjectId };
        if (config.ProjectId is { } configuredProject) projects.Add(configuredProject);
        foreach (var project in config.Projects) projects.Add(project.ProjectId);
        foreach (var project in config.AuthenticatedCatalog?.Projects ?? []) projects.Add(project.ProjectId);
        foreach (var (key, location) in SavedLocations(config, selection.Platform))
        {
            var parts = key.Split('/');
            if (parts is ["short", "track", var project, var environment, var channel, _])
            {
                projects.Add(project);
                yield return new(InstallRootKind.Short, location.InstallDirectory,
                    PortableInstallLocations.ShortRoot(location.InstallDirectory, environment, channel), key);
            }
            else if (parts is [var releaseProject, _, _, _, _])
            {
                projects.Add(releaseProject);
                yield return new(InstallRootKind.Versioned, location.InstallDirectory, null, key);
            }
            else
            {
                if (parts is ["simple", "track", var scopedProject, _, _, _]) projects.Add(scopedProject);
                else if (parts is [_, var legacyProject, _]) projects.Add(legacyProject);
                yield return new(InstallRootKind.Simple, location.InstallDirectory, null, key);
            }
        }

        foreach (var (key, _) in config.PortableInstallLayouts ?? [])
        {
            if (key.Split('/') is not ["short", "track", var project, var environment, var channel, var platform] ||
                !Same(platform, selection.Platform) || PortableInstallLocations.VersionedTrackRoot(config, key) is not { } root)
                continue;
            projects.Add(project);
            yield return new(InstallRootKind.Versioned, VersionedTrack(root, project, environment, channel), root, key);
        }

        foreach (var project in projects)
        foreach (var environment in KnownValues.Environments)
        foreach (var channel in KnownValues.Channels)
        {
            var key = PortableInstallLocations.ShortKey(project, environment, channel, selection.Platform);
            if (PortableInstallLocations.VersionedTrackRoot(config, key) is not null ||
                PortableInstallLocations.Find(config, key, selection.Platform) is not null ||
                PortableInstallLocations.Find(config, PortableInstallLocations.TrackSimpleKey(project, environment, channel, selection.Platform),
                    selection.Platform) is not null) continue;
            if (shortBase is not null)
                yield return new(InstallRootKind.Short,
                    PortableInstallLocations.ShortPath(shortBase, project, environment, channel, selection.Platform),
                    shortBase, key, Calculated: true);
            else if (versionedBase is not null &&
                PortableInstallLocations.Find(config, PortableInstallLocations.SimpleKey(project, selection.Platform), selection.Platform) is null)
                yield return new(InstallRootKind.Versioned, VersionedTrack(versionedBase, project, environment, channel),
                    versionedBase, key, Calculated: true);
        }
    }

    private static string VersionedTrack(string root, string project, string environment, string channel) =>
        SafePath.ResolveInside(root, $"{project}/{environment}/{channel}");

    private static bool Same(string? left, string? right) => SafePath.FileSystemComparer.Equals(left, right);
    private static bool Overlaps(string left, string right) => SafePath.IsInside(left, right, SafePath.FileSystemComparison) ||
        SafePath.IsInside(right, left, SafePath.FileSystemComparison);

    private static InstallPathConflictException Conflict(string directory, string other, bool previous = false) =>
        new("다른 트랙의 설치 위치", directory, other, previous);
}
