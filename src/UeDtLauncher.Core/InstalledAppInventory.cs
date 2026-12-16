using System.Text.Json;
using System.Text.Json.Serialization;

namespace UeDtLauncher;

[JsonConverter(typeof(JsonStringEnumConverter<InstalledAppStatus>))]
public enum InstalledAppStatus { Confirmed, FolderMissing, PartiallyRead, RecordUnverified }

public sealed record InstalledAppFolder(string Project, string? Environment, string? Channel, string? Version,
    string Path, bool Previous, InstalledAppStatus Status, long? Bytes, IReadOnlyList<string> BlockedPaths,
    bool RecordConfirmed)
{
    [JsonIgnore] internal string AllowedRoot { get; init; } = Path;
    [JsonIgnore] internal string? Metadata { get; init; }
    [JsonIgnore] internal string? SwapJournal { get; init; }
    [JsonIgnore] internal bool Simple { get; init; }
    [JsonIgnore] internal bool RemovalPending { get; init; }
    [JsonIgnore] internal bool RemovalComplete { get; init; }
}

public sealed record InstalledAppInventory(IReadOnlyList<InstalledAppFolder> Folders, IReadOnlyList<string> BlockedPaths,
    bool Supported, bool SharedFolders = false)
{
    internal sealed record ResumeLocation(string AppPath, string StateDirectory, string Project,
        string? Environment, string? Channel, bool Simple, ReleaseSelection? Release = null);

    public const string ManagedMessage = "관리형 설치는 이 화면과 명령에서 조회할 수 없습니다. 관리자에게 문의하세요.";
    public long ConfirmedBytes => Folders.Where(folder => folder.RecordConfirmed).Sum(folder => folder.Bytes ?? 0);
    public bool HasConfirmedBytes => Folders.Any(folder => folder.RecordConfirmed && folder.Bytes.HasValue);
    public long UnverifiedBytes => Folders.Where(folder => !folder.RecordConfirmed).Sum(folder => folder.Bytes ?? 0);
    public bool IncludesPrevious => Folders.Any(folder => folder.Previous && folder.RecordConfirmed && folder.Bytes.HasValue);
    public bool IsIncomplete => BlockedPaths.Count != 0 || Folders.Any(folder => folder.Status != InstalledAppStatus.Confirmed);

    public static InstalledAppInventory Read(string configurationPath, CancellationToken token = default) =>
        Read(configurationPath, token, resumeLocations: null);

    internal static InstalledAppInventory Read(string configurationPath, CancellationToken token,
        List<ResumeLocation>? resumeLocations)
    {
        var path = Path.GetFullPath(configurationPath);
        var config = InventoryReader.ReadFile<LauncherConfig>(path, 1024 * 1024, Path.GetDirectoryName(path)!)
            ?? throw new InvalidDataException("런처 설정을 읽을 수 없습니다.");
        if (config.IsManagedDeployment) return new([], [], false);
        if (!PortableInstallLocations.SupportsPlatform(config.TargetPlatform))
            throw new InvalidDataException("현재 PC의 플랫폼과 같은 런처 설정을 사용하세요.");
        return new InventoryReader(config, path, token, resumeLocations).Read();
    }

    private sealed class InventoryReader(LauncherConfig config, string configPath, CancellationToken token,
        List<ResumeLocation>? resumeLocations)
    {
        private sealed record Candidate(string Path, string AllowedRoot, string Project, string? Environment, string? Channel,
            string? Version, string? Metadata, bool Previous, bool Saved, bool Simple, string? Generation = null,
            string? SwapJournal = null);

        private readonly Dictionary<string, Candidate> candidates = new(SafePath.FileSystemComparer);
        private readonly Dictionary<string, string> physicalRoots = new(SafePath.FileSystemComparer);
        private readonly HashSet<string> physicalFolders = new(SafePath.FileSystemComparer);
        private readonly HashSet<string> blocked = new(SafePath.FileSystemComparer);

        private string Platform => config.TargetPlatform;
        private string StateRoot => Resolve(config.StateRootDir);
        private string Resolve(string path) => Path.TrimEndingDirectorySeparator(LauncherPaths.ResolveConfigRelative(configPath, path));

        internal InstalledAppInventory Read()
        {
            if (string.IsNullOrWhiteSpace(config.DistributionServerUrl))
                DiscoverLegacy();
            else
                DiscoverDistribution();

            var folders = candidates.Values.OrderBy(candidate => candidate.Project, StringComparer.Ordinal)
                .ThenBy(candidate => candidate.Previous).ThenBy(candidate => candidate.Path, SafePath.FileSystemComparer)
                .Select(Inspect).OfType<InstalledAppFolder>().ToArray();
            return new(folders, blocked.Order(SafePath.FileSystemComparer).ToArray(), true, HasMatchingNeighbor());
        }

        private bool HasMatchingNeighbor()
        {
            try
            {
                var neighbors = Directory.EnumerateFiles(Path.GetDirectoryName(configPath)!, "*.json")
                    .Where(path => !SafePath.FileSystemComparer.Equals(path, configPath)).Take(17).ToArray();
                if (neighbors.Length > 16) return false;
                foreach (var path in neighbors)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (ReadFile<LauncherConfig>(path, 128 * 1024, Path.GetDirectoryName(configPath)!) is not { IsManagedDeployment: false } other ||
                            !other.HasExplicitClientProfile || other.TargetPlatform != Platform) continue;
                        if (SafePath.FileSystemComparer.Equals(Resolve(other.InstallDir), Resolve(config.InstallDir)) &&
                            SafePath.FileSystemComparer.Equals(Resolve(other.StateRootDir), StateRoot))
                            return true;
                    }
                    catch (Exception error) when (IsRecordError(error)) { }
                }
            }
            catch (Exception error) when (IsFileError(error)) { }
            return false;
        }

        private void DiscoverDistribution()
        {
            var versionedRoot = Resolve(config.InstallDir);
            var shortRoot = string.IsNullOrWhiteSpace(config.PortableShortInstallRoot) ? null : Resolve(config.PortableShortInstallRoot);
            foreach (var key in config.PortableInstallLocations?.Keys.AsEnumerable() ?? [])
            {
                token.ThrowIfCancellationRequested();
                if (!key.EndsWith("/" + Platform, SafePath.FileSystemComparison)) continue;
                var parts = key.Split('/');
                var location = PortableInstallLocations.Find(config, key, Platform);
                if (location is null) continue;
                switch (parts)
                {
                    case ["short" or "simple", "track", var project, var environment, var channel, _]
                        when IsTrack(project, environment, channel):
                        AddSimple(location.InstallDirectory, location.InstallDirectory, project, environment, channel, key,
                            location.Generation, saved: true);
                        break;
                    case ["simple", var project, _] when IsSegment(project):
                        AddSimple(location.InstallDirectory, location.InstallDirectory, project, null, null, key,
                            location.Generation, saved: true);
                        break;
                    case [var project, var environment, var channel, var version, _]
                        when IsTrack(project, environment, channel) && IsSegment(version):
                        AddVersioned(location.InstallDirectory, location.InstallDirectory, project, environment, channel, version,
                            Path.Combine(ReleasePath(StateRoot, project, environment, channel, version), "loc", location.Generation),
                            saved: true);
                        break;
                }
            }

            foreach (var key in config.PortableInstallLayouts?.Keys.AsEnumerable() ?? [])
            {
                token.ThrowIfCancellationRequested();
                if (key.Split('/') is not ["short", "track", var project, var environment, var channel, var platform] ||
                    !SafePath.FileSystemComparer.Equals(platform, Platform) || !IsTrack(project, environment, channel) ||
                    PortableInstallLocations.VersionedTrackRoot(config, key) is not { } root) continue;
                DiscoverVersionedProject(root, project, displaced: !SafePath.FileSystemComparer.Equals(root, versionedRoot),
                    environment, channel);
            }

            var roots = new[] { versionedRoot, StateRoot, shortRoot }.OfType<string>().Distinct(SafePath.FileSystemComparer);
            var projects = roots.SelectMany(root => Directories(root, root)).Concat(Directories(Path.Combine(StateRoot, "short", "track"), StateRoot))
                .Select(Path.GetFileName).OfType<string>()
                .Where(IsSegment).Distinct(SafePath.FileSystemComparer).ToArray();
            foreach (var project in projects)
            {
                DiscoverVersionedProject(versionedRoot, project, displaced: false);
                if (shortRoot is null) continue;
                foreach (var environment in KnownValues.Environments)
                foreach (var channel in KnownValues.Channels)
                {
                    token.ThrowIfCancellationRequested();
                    var folder = PortableInstallLocations.ShortPath(shortRoot, project, environment, channel, Platform);
                    var generation = PortableInstallLocations.PathIdentity($"{folder}\n{StateRoot}\n{config.DistributionServerUrl}");
                    var key = PortableInstallLocations.ShortKey(project, environment, channel, Platform);
                    var stateFolder = Path.Combine(StateRoot, key, "loc", generation);
                    AddSimple(folder, shortRoot, project, environment, channel, key, generation,
                        saved: HasRuntimeRecord(folder, stateFolder));
                }
            }
        }

        private void DiscoverVersionedProject(string root, string project, bool displaced,
            string? environmentFilter = null, string? channelFilter = null)
        {
            var tracks = TracksAt(root).Concat(TracksAt(StateRoot)).Distinct(SafePath.FileSystemComparer);
            foreach (var track in tracks)
                DiscoverVersionedTrack(root, project, Path.GetDirectoryName(track)!, Path.GetFileName(track), displaced);

            IEnumerable<string> TracksAt(string basePath)
            {
                foreach (var environmentPath in Directories(Path.Combine(basePath, project), basePath,
                    name => Matches(environmentFilter, name) && KnownValues.Environments.Contains(name, StringComparer.OrdinalIgnoreCase)))
                {
                    var environment = Path.GetFileName(environmentPath);
                    foreach (var channelPath in Directories(environmentPath, basePath,
                        name => Matches(channelFilter, name) && KnownValues.Channels.Contains(name, StringComparer.OrdinalIgnoreCase)))
                        yield return Path.Combine(environment, Path.GetFileName(channelPath));
                }
            }
        }

        private bool HasRuntimeRecord(string folder, string metadata)
        {
            var path = Path.Combine(metadata, "runtime-state.json");
            try
            {
                return Attributes(path, StateRoot).HasValue && RuntimeStore.ReadRecord(path) is { } record &&
                    record.InstallationId == RuntimeStore.InstallationId(new LauncherConfig { InstallDir = folder });
            }
            catch (Exception error) when (IsRecordError(error))
            {
                blocked.Add(path);
                return false;
            }
        }

        private void DiscoverVersionedTrack(string root, string project, string environment, string channel, bool displaced)
        {
            var appTrack = Path.Combine(root, project, environment, channel);
            var stateTrack = Path.Combine(StateRoot, project, environment, channel);
            var versions = Directories(appTrack, root).Concat(Directories(stateTrack, StateRoot)).Select(Path.GetFileName)
                .OfType<string>().Where(IsSegment).Distinct(SafePath.FileSystemComparer);
            foreach (var version in versions)
            {
                var path = ReleasePath(root, project, environment, channel, version);
                var state = ReleasePath(StateRoot, project, environment, channel, version);
                if (displaced) state = Path.Combine(state, "loc", PortableInstallLocations.PathIdentity(root));
                AddVersioned(path, root, project, environment, channel, version, state, saved: false);
            }
        }

        private string ReleasePath(string root, string project, string environment, string channel, string version) =>
            Path.Combine(root, project, environment, channel, version, Platform);

        private void DiscoverLegacy()
        {
            var projects = config.Projects.Select(project => (project.ProjectId, project.InstallPath)).ToList();
            if (projects.Count == 0) projects.Add((config.ProjectId ?? "default", null));
            foreach (var (project, configured) in projects)
            {
                if (!IsSegment(project)) continue;
                var location = PortableInstallLocations.Find(config, PortableInstallLocations.LegacyKey(project, Platform), Platform);
                var path = location?.InstallDirectory ?? Resolve(configured ?? config.InstallDir);
                var state = LauncherPaths.For(config, configPath, project, Platform);
                AddVersioned(path, path, project, null, null, null, state.RootDir, saved: location is not null);
            }
        }

        private void AddVersioned(string path, string root, string project, string? environment, string? channel, string? version,
            string metadata, bool saved)
        {
            if (environment is not null && channel is not null && version is not null)
                resumeLocations?.Add(new(path, metadata, project, environment, channel, Simple: false,
                    new(project, environment, channel, Platform, version)));
            var statePath = Path.Combine(metadata, "install-state.json");
            var hasRecord = Exists(statePath, StateRoot) || Exists(Path.Combine(metadata, "installed-manifest.json"), StateRoot);
            if (hasRecord || saved || Exists(path, root))
                Add(new(path, root, project, environment, channel, version, metadata, false, saved, false));

            foreach (var backup in Directories(Path.Combine(metadata, "backups"), StateRoot).Where(IsBackupDirectory))
            {
                var backupMetadata = Path.Combine(backup, BackupManager.MetaDirName);
                Add(new(backup, StateRoot, project, environment, channel, null, backupMetadata, true, false, false));
            }
        }

        private static bool IsBackupDirectory(string path)
        {
            var name = Path.GetFileName(path);
            return (name.Length == 14 || name.Length == 17 && name[14] == '-' && name[15..].All(char.IsAsciiDigit)) &&
                name[..14].All(char.IsAsciiDigit);
        }

        private void AddSimple(string path, string root, string project, string? environment, string? channel, string key,
            string generation, bool saved)
        {
            var previous = SimpleInstallLayout.PreviousPath(path);
            var parent = Path.GetDirectoryName(path)!;
            var previousRoot = SafePath.FileSystemComparer.Equals(root, path) ? parent : root;
            var journal = Path.GetFullPath(Path.Combine(StateRoot, key, "loc", generation, "swap.json"));
            resumeLocations?.Add(new(path, Path.GetDirectoryName(journal)!, project, environment, channel, Simple: true));
            if (saved || Exists(path, root) || Exists(journal, StateRoot))
                Add(new(path, root, project, environment, channel, null, null, false, saved, true, generation, journal));
            if (Exists(previous, previousRoot))
                Add(new(previous, previousRoot, project, environment, channel, null, null, true, false, true, generation, journal));

            var name = Path.GetFileName(path);
            foreach (var sibling in Directories(parent, previousRoot).Where(sibling =>
                IsPreserved(Path.GetFileName(sibling), name + ".preserved-") || IsPreserved(Path.GetFileName(sibling), name + ".previous-")))
                Add(new(sibling, previousRoot, project, environment, channel, null, null, true, false, true, generation, journal));
        }

        private static bool IsPreserved(string name, string prefix) =>
            name.StartsWith(prefix, SafePath.FileSystemComparison) && Guid.TryParseExact(name[prefix.Length..], "N", out _);

        private void Add(Candidate candidate)
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate.Path));
            if (physicalFolders.Add(PhysicalPath(path, candidate.AllowedRoot)))
                candidates.TryAdd(path, candidate with { Path = path });
        }

        private string PhysicalPath(string path, string allowedRoot)
        {
            if (!physicalRoots.TryGetValue(allowedRoot, out var physicalRoot))
            {
                physicalRoot = allowedRoot;
                try
                {
                    var components = new Stack<string>();
                    for (var current = new DirectoryInfo(allowedRoot); current.Parent is not null; current = current.Parent)
                        components.Push(current.Name);
                    physicalRoot = Path.GetPathRoot(allowedRoot)!;
                    foreach (var component in components)
                    {
                        var child = new DirectoryInfo(Path.Combine(physicalRoot, component));
                        physicalRoot = child.LinkTarget is not null
                            ? child.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? child.FullName : child.FullName;
                    }
                }
                catch (Exception error) when (IsFileError(error)) { physicalRoot = allowedRoot; }
                physicalRoots.Add(allowedRoot, physicalRoot);
            }
            return SafePath.FileSystemComparer.Equals(physicalRoot, allowedRoot) ? path
                : Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(physicalRoot, Path.GetRelativePath(allowedRoot, path))));
        }

        private InstalledAppFolder? Inspect(Candidate candidate)
        {
            token.ThrowIfCancellationRequested();
            var errors = new HashSet<string>(SafePath.FileSystemComparer);
            ReleaseSelection? release = null;
            var metadata = candidate.Simple ? Path.Combine(candidate.Path, SimpleInstallLayout.Metadata) : candidate.Metadata!;
            var metadataRoot = candidate.Simple ? candidate.AllowedRoot : StateRoot;
            var statePath = Path.Combine(metadata, "install-state.json");
            var recordPath = statePath;
            var recordUnreadable = false;
            InstalledAppRemovalState.Record? removal = null;
            try
            {
                recordPath = InstalledAppRemovalState.Marker(candidate.Path, metadata, candidate.SwapJournal, candidate.Previous);
                removal = InstalledAppRemovalState.Read(recordPath, candidate.Path);
                if (candidate.Previous && removal is not null && Directory.Exists(candidate.Path) &&
                    PortableUninstallFiles.DirectoryIdentity(candidate.Path,
                        appDataRoot: OperatingSystem.IsWindows() ? candidate.Path : null) != removal.DirectoryIdentity) removal = null;
                if (candidate.Simple && candidate.Previous && removal is null &&
                    Path.GetFileName(candidate.Path).Contains(".preserved-", StringComparison.OrdinalIgnoreCase) &&
                    !Exists(metadata, metadataRoot)) return null;
                if (removal is { Complete: false }) release = removal.Release;
                if (candidate.SwapJournal is { } swap)
                {
                    recordPath = swap;
                    if (ReadFile<SimpleFolderSwap.Journal>(swap, 8192, StateRoot) is { } journal)
                    {
                        SimpleFolderSwap.Validate(journal);
                        if (!journal.Committed) throw new InvalidDataException();
                    }
                }
                recordPath = statePath;
                var state = removal is { Records: not null, Complete: false } ? null :
                    ReadFile<InstallState>(statePath, 64 * 1024, metadataRoot);
                if (candidate.Previous && state is null && removal is not { Complete: false })
                {
                    recordPath = candidate.Path;
                    if (candidate.Simple)
                    {
                        if (Attributes(candidate.Path, candidate.AllowedRoot) is { } kind &&
                            (kind & FileAttributes.Directory) != 0 && !Directory.EnumerateFileSystemEntries(candidate.Path).Any())
                            return null;
                    }
                    else
                    {
                        recordPath = Path.Combine(metadata, "backup-info.json");
                        if (ReadFile<BackupInfo>(recordPath, BackupManager.MaxBackupMetadataBytes, metadataRoot) is { PreviousVersion: null } info &&
                            !string.IsNullOrWhiteSpace(info.NewVersion) &&
                            Attributes(Path.Combine(metadata, "installed-manifest.json"), metadataRoot) is null &&
                            Directory.EnumerateFileSystemEntries(candidate.Path).All(path =>
                                SafePath.FileSystemComparer.Equals(Path.GetFileName(path), BackupManager.MetaDirName)))
                            return null;
                    }
                    recordPath = statePath;
                }
                if (state is not null)
                {
                    if (state.ManifestSha256 is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit) ||
                        state.Environment is not { } stateEnvironment || state.Channel is not { } stateChannel ||
                        state.Platform is not { } statePlatform)
                        throw new InvalidDataException();
                    release = new(candidate.Project, stateEnvironment, stateChannel, statePlatform, state.Version);
                    release.Validate();
                }
                if (candidate.Simple)
                {
                    recordPath = Path.Combine(metadata, "identity.json");
                    if (ReadFile<SimpleInstallLayout.Installation>(recordPath, 8192, metadataRoot) is { } marker)
                    {
                        if (!Guid.TryParseExact(marker.Stamp, "N", out _) || marker.Generation != candidate.Generation ||
                            marker.Release is null || !DateTimeOffset.TryParse(marker.CreatedAtUtc, out _) ||
                            release is not null && marker.Release != release)
                            throw new InvalidDataException();
                        release = marker.Release;
                        release.Validate();
                    }
                }
                else if (!candidate.Previous)
                {
                    recordPath = Path.Combine(metadata, "transaction.json");
                    if (ReadFile<UpdateTransactionJournal>(recordPath, BackupManager.MaxBackupMetadataBytes, metadataRoot) is { } journal)
                    {
                        if (journal.Status == UpdateTransactionStatus.RolledBack && release is null) return null;
                        if (journal.Status is not (UpdateTransactionStatus.Committed or UpdateTransactionStatus.RolledBack))
                            throw new InvalidDataException();
                    }
                }
                if (release is not null && (!SafePath.FileSystemComparer.Equals(release.ProjectId, candidate.Project) ||
                    release.Platform != Platform || !Matches(candidate.Environment, release.Environment) ||
                    !Matches(candidate.Channel, release.Channel) || !Matches(candidate.Version, release.Version)))
                {
                    recordPath = statePath;
                    throw new InvalidDataException();
                }
            }
            catch (Exception error) when (IsRecordError(error))
            {
                release = null;
                recordUnreadable = IsFileError(error);
                errors.Add(recordPath);
            }

            long? bytes = null;
            var missing = false;
            var measureErrors = new HashSet<string>(SafePath.FileSystemComparer);
            try
            {
                if (Attributes(candidate.Path, candidate.AllowedRoot) is not { } attributes)
                    missing = true;
                else if ((attributes & FileAttributes.Directory) == 0)
                    measureErrors.Add(candidate.Path);
                else
                    bytes = Measure(candidate.Path, candidate.AllowedRoot, measureErrors);
            }
            catch (Exception error) when (IsFileError(error)) { measureErrors.Add(candidate.Path); }

            if (missing && release is null && errors.Count == 0 &&
                (candidate.Simple && candidates.ContainsKey(SimpleInstallLayout.PreviousPath(candidate.Path)) ||
                 !candidate.Saved && !Exists(Path.Combine(metadata, "installed-manifest.json"), metadataRoot)))
                return null;
            if (bytes == 0 && measureErrors.Count != 0) bytes = null;
            errors.UnionWith(measureErrors);
            var status = missing ? InstalledAppStatus.FolderMissing
                : recordUnreadable || measureErrors.Count != 0 ? InstalledAppStatus.PartiallyRead
                : release is null ? InstalledAppStatus.RecordUnverified : InstalledAppStatus.Confirmed;
            var environment = candidate.Simple ? release?.Environment ?? candidate.Environment : candidate.Environment ?? release?.Environment;
            var channel = candidate.Simple ? release?.Channel ?? candidate.Channel : candidate.Channel ?? release?.Channel;
            return new(candidate.Project, environment, channel,
                release?.Version ?? (missing && candidate.Saved ? candidate.Version : null), candidate.Path, candidate.Previous, status, bytes,
                errors.Order(SafePath.FileSystemComparer).ToArray(), release is not null)
            {
                AllowedRoot = candidate.AllowedRoot,
                Metadata = metadata,
                SwapJournal = candidate.SwapJournal,
                Simple = candidate.Simple,
                RemovalPending = removal is { Complete: false },
                RemovalComplete = removal is { Complete: true } && release is null
            };
        }

        private long Measure(string root, string allowedRoot, HashSet<string> errors)
        {
            long bytes = 0;
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out var directory))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (Attributes(directory, allowedRoot) is not { } kind || (kind & FileAttributes.Directory) == 0)
                        throw new IOException();
                    foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if (physicalFolders.Contains(PhysicalPath(entry.FullName, allowedRoot))) continue;
                        try
                        {
                            var attributes = entry.Attributes;
                            if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                            if ((attributes & FileAttributes.Directory) != 0)
                                pending.Push(entry.FullName);
                            else if (entry is FileInfo file)
                                bytes = checked(bytes + file.Length);
                        }
                        catch (Exception error) when (IsFileError(error)) { errors.Add(entry.FullName); }
                    }
                }
                catch (Exception error) when (IsFileError(error)) { errors.Add(directory); }
            }
            return bytes;
        }

        private IReadOnlyList<string> Directories(string path, string allowedRoot, Func<string, bool>? include = null)
        {
            token.ThrowIfCancellationRequested();
            var directories = new List<string>();
            try
            {
                if (Attributes(path, allowedRoot) is { } attributes && (attributes & FileAttributes.Directory) != 0)
                    foreach (var entry in new DirectoryInfo(path).EnumerateDirectories())
                    {
                        token.ThrowIfCancellationRequested();
                        if (include is not null && !include(entry.Name)) continue;
                        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        {
                            blocked.Add(entry.FullName);
                            continue;
                        }
                        directories.Add(entry.FullName);
                    }
            }
            catch (Exception error) when (IsFileError(error)) { blocked.Add(path); }
            return directories;
        }

        private bool Exists(string path, string allowedRoot)
        {
            token.ThrowIfCancellationRequested();
            try { return Attributes(path, allowedRoot).HasValue; }
            catch (Exception error) when (IsFileError(error)) { blocked.Add(path); return false; }
        }

        internal static T? ReadFile<T>(string path, int limit, string allowedRoot) where T : class
        {
            if (Attributes(path, allowedRoot) is not { } kind) return null;
            if ((kind & FileAttributes.Directory) != 0) throw new InvalidDataException();
            using var stream = OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(path)
                : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            if (length <= 0 || length > limit) throw new InvalidDataException();
            var bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new InvalidDataException();
            return JsonSerializer.Deserialize<T>(OperatingSystem.IsWindows() && typeof(T) == typeof(LauncherConfig)
                ? JsonFiles.WithoutUtf8Preamble(bytes) : bytes, JsonFiles.Options) ?? throw new InvalidDataException();
        }

        internal static FileAttributes? Attributes(string path, string allowedRoot)
        {
            var parents = new Stack<string>();
            for (var current = path; !SafePath.FileSystemComparer.Equals(current, allowedRoot);
                current = Path.GetDirectoryName(current) ?? throw new IOException())
                parents.Push(current);
            parents.Push(allowedRoot);
            FileAttributes attributes = default;
            try
            {
                while (parents.TryPop(out var current))
                {
                    attributes = File.GetAttributes(current);
                    if ((attributes & FileAttributes.ReparsePoint) != 0 &&
                        !SafePath.FileSystemComparer.Equals(current, allowedRoot))
                        throw new IOException();
                    if (parents.Count != 0 && (attributes & FileAttributes.Directory) == 0) throw new IOException();
                }
                return attributes;
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        private static bool Matches(string? expected, string actual) => expected is null ||
            expected.Equals(actual, StringComparison.OrdinalIgnoreCase);

        private static bool IsTrack(string project, string environment, string channel) =>
            IsSegment(project) && KnownValues.Environments.Contains(environment, StringComparer.OrdinalIgnoreCase) &&
            KnownValues.Channels.Contains(channel, StringComparer.OrdinalIgnoreCase);

        private static bool IsSegment(string value)
        {
            try { ReleaseSidecar.Segment(value); return true; }
            catch (ArgumentException) { return false; }
            catch (InvalidDataException) { return false; }
        }

        private static bool IsFileError(Exception error) =>
            error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;

        private static bool IsRecordError(Exception error) => IsFileError(error) ||
            error is JsonException or InvalidDataException or ArgumentException or InvalidOperationException;
    }

    internal static bool CanOpenFolder(InstalledAppFolder folder) =>
        InventoryReader.Attributes(folder.Path, folder.AllowedRoot) is { } attributes && (attributes & FileAttributes.Directory) != 0;
}
