using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UeDtLauncher;

public sealed class BackupInfo
{
    public string? PreviousVersion { get; set; }
    public string? NewVersion { get; set; }
    public string CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow.ToString("O");
    // Paths that the update introduced; rollback deletes them so the install matches the previous file set.
    public List<string> AddedPaths { get; set; } = new();
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? AdditionalBackupHashes { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? PackageAddedPaths { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? UnchangedPreexistingPaths { get; set; }
}
public sealed record BackupPruneResult(int RemovedCount,int FailedCount,int RemainingCount,IReadOnlyList<string> FailedBackupIds);
public sealed record BackupListEntry(string Id, string? PreviousVersion, string? NewVersion, string? CreatedAtUtc);
public sealed record BackupTarget(string Environment, string Channel, string Platform, string VersionPolicy, string? RequestedVersion);

public static class BackupManager
{
    public const string MetaDirName = ".uedt-meta";
    private const string InfoFileName = "backup-info.json";
    private const string ManifestFileName = "installed-manifest.json";
    private const string StateFileName = "install-state.json";
    internal const string InventoryDigestFileName = "rollback-inventory.json";
    internal const int MaxBackupMetadataBytes = 64 * 1024 * 1024;

    public static string CreateBackupRoot(string backupDir)
    {
        var prefix = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        for (var suffix = 0; suffix < 100; suffix++)
        {
            var name = suffix == 0 ? prefix : $"{prefix}-{suffix:00}";
            var root = Path.Combine(backupDir, name);
            try
            {
                if (Directory.Exists(root)) continue;
                if (OperatingSystem.IsLinux()) LinuxFileAccess.CreatePrivateDirectory(root);
                else Directory.CreateDirectory(root);
                return root;
            }
            catch (IOException) when (suffix < 99)
            {
            }
        }

        throw new IOException($"Could not allocate a unique backup directory in: {backupDir}");
    }

    public static async Task WriteBackupMetadataAsync(string backupRoot, BackupInfo info, string installedManifestPath,
        string installStatePath, CancellationToken cancellationToken = default, bool includeInventoryDigest = false)
    {
        var metaDir = Path.Combine(backupRoot, MetaDirName);
        if (OperatingSystem.IsLinux()) LinuxFileAccess.CreatePrivateDirectory(metaDir);
        else Directory.CreateDirectory(metaDir);
        var infoPath = Path.Combine(metaDir, InfoFileName);
        await JsonFiles.WritePrivateAsync(infoPath, info, cancellationToken);
        if (File.Exists(installedManifestPath)) CopyPrivateFile(installedManifestPath, Path.Combine(metaDir, ManifestFileName));
        if (File.Exists(installStatePath)) CopyPrivateFile(installStatePath, Path.Combine(metaDir, StateFileName));
        if (includeInventoryDigest) await WriteRollbackInventoryAsync(metaDir, cancellationToken);
    }

    private static void CopyPrivateFile(string source, string destination)
    {
        if (!OperatingSystem.IsLinux())
        {
            File.Copy(source, destination, overwrite: true);
            return;
        }
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            };
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(temp, options))
            {
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private sealed record RollbackInventory(
        [property: JsonRequired] string InfoSha256,
        [property: JsonRequired] string? ManifestSha256,
        [property: JsonRequired] string? StateSha256);

    internal static async Task WriteRollbackInventoryAsync(string metadata, CancellationToken token = default)
    {
        var inventory = new RollbackInventory(await Hashing.Sha256FileAsync(Path.Combine(metadata, InfoFileName), token),
            await OptionalMetadataHashAsync(Path.Combine(metadata, ManifestFileName), token),
            await OptionalMetadataHashAsync(Path.Combine(metadata, StateFileName), token));
        await JsonFiles.WritePrivateAsync(Path.Combine(metadata, InventoryDigestFileName), inventory, token);
    }

    private static async Task<string?> OptionalMetadataHashAsync(string path, CancellationToken token) =>
        File.Exists(path) ? await Hashing.Sha256FileAsync(path, token) : null;

    public static IReadOnlyList<(string BackupRoot, BackupInfo? Info)> List(string backupDir)
        => BackupDirectories(backupDir).Select(directory => (directory, ReadBackupInfo<BackupInfo>(directory))).ToArray();

    private static IEnumerable<string> BackupDirectories(string backupDir, int? maximumDirectories = null)
    {
        if (!Directory.Exists(backupDir)) return [];
        var directories = Directory.EnumerateDirectories(backupDir);
        if (maximumDirectories is { } maximum)
        {
            var bounded = directories.Take(maximum + 1).ToArray();
            if (bounded.Length > maximum) throw new InvalidDataException("Too many entries in the backup directory.");
            directories = bounded;
        }
        return directories.Where(directory =>
        {
            var name = Path.GetFileName(directory);
            return (name.Length == 14 || name.Length == 17 && name[14] == '-' && name[15..].All(char.IsAsciiDigit))
                && name[..14].All(char.IsAsciiDigit) && !InstalledAppRemovalState.RetiredBackup(directory);
        }).OrderByDescending(Path.GetFileName, StringComparer.Ordinal);
    }

    private static T? ReadBackupInfo<T>(string directory, bool bounded = false) where T : class
    {
        var path = Path.Combine(directory, MetaDirName, InfoFileName);
        if (!File.Exists(path)) return null;
        try
        {
            if (bounded && new FileInfo(path).Length > MaxBackupMetadataBytes) return null;
            return JsonFiles.ReadAsync<T>(path).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            // Preserve the legacy listing of directories with unreadable metadata.
            return null;
        }
    }

    public static void Prune(string backupDir, int keepCount, Action<string>? log = null)
        =>PruneEntries(backupDir,keepCount,log,path=>Directory.Delete(path,true));

    public static BackupPruneResult PruneWithResult(string backupDir,int keepCount,Action<string>? log=null)
        =>PruneWithResult(backupDir,keepCount,log,path=>Directory.Delete(path,true));

    internal static BackupPruneResult PruneWithResult(string backupDir,int keepCount,Action<string>? log,Action<string> delete)
    {
        var counts=PruneEntries(backupDir,keepCount,log,delete);
        return new(counts.Removed,counts.Failed.Count,List(backupDir).Count,counts.Failed);
    }
    private static (int Removed,List<string> Failed) PruneEntries(string backupDir,int keepCount,Action<string>? log,Action<string> delete)
    {
        var backups = List(backupDir);
        var removed=0;var failed=new List<string>();
        foreach (var (backupRoot, _) in backups.Skip(Math.Max(0, keepCount)))
        {
            try
            {
                delete(backupRoot);
                removed++;
                log?.Invoke($"Removed old backup: {Path.GetFileName(backupRoot)}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed.Add(Path.GetFileName(backupRoot));
                log?.Invoke($"Could not remove old backup {Path.GetFileName(backupRoot)}: {ex.Message}");
            }
        }
        return (removed,failed);
    }

    /// <summary>
    /// Restores the installation to the state captured in <paramref name="backupRoot"/>:
    /// deletes files the corresponding update added, copies backed-up files back, and restores
    /// the installed manifest and install state files.
    /// </summary>
    public static async Task RestoreAsync(string backupRoot, string installDir, string installedManifestPath, string installStatePath, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(backupRoot)) throw new DirectoryNotFoundException($"Backup directory does not exist: {backupRoot}");
        var config = new LauncherConfig { InstallDir=installDir, InstalledManifestPath=installedManifestPath, InstallStatePath=installStatePath, AppPidPath=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(installStatePath))!,"app.pid") };
        using var lease = InstallationMutationLease.Acquire(config);
        await RestoreUnderLeaseAsync(backupRoot, config, lease, log, cancellationToken);
    }

    public static async Task RestoreAsync(string backupRoot, LauncherConfig config, Action<string>? log = null, CancellationToken cancellationToken = default)
    {
        using var lease = InstallationMutationLease.Acquire(config);
        await RestoreUnderLeaseAsync(backupRoot, config, lease, log, cancellationToken);
    }

    internal static IReadOnlyList<BackupListEntry> ListForRollback(LauncherConfig config) =>
        config.SimpleLayout is { } simple ? SimpleFolderRollback.List(config, simple) : RollbackDirectories(config).Select(directory =>
        {
            var info = ReadBackupInfo<BackupListEntry>(directory, bounded: true);
            return new BackupListEntry(Path.GetFileName(directory), BoundedDisplay(info?.PreviousVersion),
                BoundedDisplay(info?.NewVersion), BoundedDisplay(info?.CreatedAtUtc));
        }).ToArray();

    private static string? BoundedDisplay(string? value) => value is { Length: <= 128 } && !value.Any(char.IsControl) ? value : null;

    private static IEnumerable<string> RollbackDirectories(LauncherConfig config)
    {
        if (File.Exists(UpdateTransactionManager.JournalPath(config)))
            throw new InvalidOperationException("Backup is changing; check again after the installation operation.");
        return BackupDirectories(config.BackupDir, 4096);
    }

    internal static async Task<RollbackPreview?> ReadSelectionPreviewAsync(LauncherConfig config, CancellationToken token = default)
    {
        if (config.SimpleLayout is { } simple) return SimpleFolderRollback.Preview(config, simple);
        var preview = await RollbackPreviewService.ReadAsync(config, token);
        if (preview is not { CanRestore: false } || config.SelectedRelease is not { } release) return preview;
        var backup = SafePath.ResolveInsideChecked(config.BackupDir, preview.BackupId);
        var metadata = Path.Combine(backup, MetaDirName);
        if (!File.Exists(SafePath.ResolveInsideChecked(backup, $"{MetaDirName}/{InventoryDigestFileName}")) ||
            File.Exists(Path.Combine(metadata, ManifestFileName)) || File.Exists(Path.Combine(metadata, StateFileName)))
            return preview;

        var info = await ReadReleaseBackupInfoAsync(backup, token);
        return info.PreviousVersion is null && info.NewVersion == release.Version && info.AdditionalBackupHashes is { Count: > 0 }
            ? preview with { RestoresUninstalledState = true, CanRestore = true }
            : preview;
    }

    internal static async Task<bool> RestoreSelectionAsync(LauncherConfig config, string? backupId,
        Action<string>? log = null, CancellationToken cancellationToken = default, string? expectedFingerprint = null)
    {
        if (config.SimpleLayout is { } simple)
            return await SimpleFolderRollback.RestoreAsync(config, simple, backupId, expectedFingerprint, log, cancellationToken);
        if (expectedFingerprint is null && !Directory.Exists(config.BackupDir)) return false;
        using var lease = InstallationMutationLease.AcquireMaintenance(config);
        InstalledAppRemovalState.RequireFinished(config);
        if (expectedFingerprint is not null)
        {
            var preview = await ReadSelectionPreviewAsync(config, cancellationToken);
            if (preview is null || !preview.CanRestore || preview.BackupId != backupId ||
                preview.MetadataFingerprint != expectedFingerprint)
                throw new RollbackPreviewChangedException();
        }

        var selected = RollbackDirectories(config).FirstOrDefault(directory =>
            backupId is null || string.Equals(Path.GetFileName(directory), backupId, StringComparison.Ordinal));
        if (selected is null)
        {
            if (expectedFingerprint is not null) throw new RollbackPreviewChangedException();
            return false;
        }
        var root = SafePath.ResolveInsideChecked(config.BackupDir, Path.GetFileName(selected));
        if (config.SelectedRelease is { } release)
        {
            var plan = await BuildReleaseRestorePlanAsync(root, config, release, cancellationToken);
            lease.Validate(config);
            ApplyReleaseRestore(plan, config, cancellationToken);
            log?.Invoke($"Restored backup {Path.GetFileName(root)}.");
        }
        else await RestoreUnderLeaseAsync(root, config, lease, log, cancellationToken);
        return true;
    }

    private sealed record ReleaseRestorePlan(IReadOnlyList<string> Deletes, IReadOnlyDictionary<string, string> Copies,
        string Manifest, string State);

    internal static async Task<BackupInfo> ReadReleaseBackupInfoAsync(string root, CancellationToken token)
    {
        var path = SafePath.ResolveInsideChecked(root, $"{MetaDirName}/{InfoFileName}");
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > MaxBackupMetadataBytes)
            throw new InvalidDataException("Backup metadata is missing or too large.");
        var encoded = await File.ReadAllBytesAsync(path, token);
        var digestPath = SafePath.ResolveInsideChecked(root, $"{MetaDirName}/{InventoryDigestFileName}");
        var digestFile = new FileInfo(digestPath);
        if (digestFile.Exists)
        {
            if (digestFile.Length > 1024) throw new InvalidDataException("Backup inventory digest is too large.");
            var inventory = await JsonFiles.ReadAsync<RollbackInventory>(digestPath, token);
            var manifest = SafePath.ResolveInsideChecked(root, $"{MetaDirName}/{ManifestFileName}");
            var state = SafePath.ResolveInsideChecked(root, $"{MetaDirName}/{StateFileName}");
            if (!string.Equals(inventory.InfoSha256, Convert.ToHexString(SHA256.HashData(encoded)), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(inventory.ManifestSha256, await OptionalMetadataHashAsync(manifest, token), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(inventory.StateSha256, await OptionalMetadataHashAsync(state, token), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Backup inventory digest differs from its saved metadata.");
        }

        var payload = encoded.AsMemory();
        if (payload.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) payload = payload[3..];
        using var document = JsonDocument.Parse(payload);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Backup metadata must be an object.");
        var entries = document.RootElement.EnumerateObject().Where(property =>
            property.Name.Equals(nameof(BackupInfo.AddedPaths), StringComparison.OrdinalIgnoreCase)).ToArray();
        if (entries.Length != 1 || entries[0].Value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Backup metadata must contain its complete deletion list.");
        var info = document.RootElement.Deserialize<BackupInfo>(JsonFiles.Options)
            ?? throw new InvalidDataException("Backup metadata is missing.");
        if (!digestFile.Exists && (info.AdditionalBackupHashes is not null || info.PackageAddedPaths is not null ||
            info.UnchangedPreexistingPaths is not null))
            throw new InvalidDataException("Backup payload inventory is missing its digest.");
        return info;
    }

    private static async Task<ReleaseRestorePlan> BuildReleaseRestorePlanAsync(string root,
        LauncherConfig config, ReleaseSelection release, CancellationToken token)
    {
        var info = await ReadReleaseBackupInfoAsync(root, token);
        if (info.NewVersion != release.Version)
            throw new InvalidDataException("Backup metadata is missing, invalid, or belongs to another release.");

        var manifestPath = SafePath.ResolveInsideChecked(root, $"{MetaDirName}/{ManifestFileName}");
        var statePath = SafePath.ResolveInsideChecked(root, $"{MetaDirName}/{StateFileName}");
        if (File.Exists(statePath))
        {
            var state = await JsonFiles.ReadAsync<InstallState>(statePath, token);
            if (state.Version != release.Version || (state.Channel is not null && state.Channel != release.Channel) ||
                (state.Environment is not null && state.Environment != release.Environment) ||
                (state.Platform is not null && state.Platform != release.Platform))
                throw new InvalidDataException("Backup installation state belongs to another release.");
        }
        if (info.PackageAddedPaths is null && File.Exists(config.InstallStatePath))
        {
            var liveState = await JsonFiles.ReadAsync<InstallState>(config.InstallStatePath, token);
            if (liveState.AppliedPackageHashes.Count > 0 || (info.PreviousVersion is not null && !File.Exists(statePath)))
                throw new InvalidDataException("Legacy backup has no verifiable package inventory or saved installation state.");
        }

        LauncherManifest? previous = null;
        if (File.Exists(manifestPath))
        {
            if (info.PreviousVersion != release.Version)
                throw new InvalidDataException("Backup version differs from its release.");
            previous = await ReadReleaseManifestAsync(manifestPath, release, token);
        }
        else if (info.PreviousVersion is not null || File.Exists(statePath) ||
            (info.AddedPaths.Count == 0 && info.AdditionalBackupHashes is not { Count: > 0 }))
            throw new InvalidDataException("Backup manifest is missing.");

        var before = (previous?.Files ?? []).ToDictionary(file => RestorePath(config.InstallDir, file.Path),
            SafePath.FileSystemComparer);
        var additionalBackups = (info.AdditionalBackupHashes ?? []).ToDictionary(
            entry => RestorePath(config.InstallDir, entry.Key), entry => entry.Value, SafePath.FileSystemComparer);
        var packageAdded = (info.PackageAddedPaths ?? []).Select(path => RestorePath(config.InstallDir, path))
            .ToHashSet(SafePath.FileSystemComparer);

        var deletes = new HashSet<string>(SafePath.FileSystemComparer);
        foreach (var relative in info.AddedPaths)
        {
            var path = RestorePath(config.InstallDir, relative);
            if (!deletes.Add(path) || Directory.Exists(path))
                throw new InvalidDataException("Backup contains an unexpected deletion.");
        }

        var copies = ReadBackupCopies(root, config.InstallDir, token);
        var unchanged = (info.UnchangedPreexistingPaths ?? []).Select(path => RestorePath(config.InstallDir, path))
            .ToHashSet(SafePath.FileSystemComparer);
        if (File.Exists(config.InstalledManifestPath))
        {
            var current = await ReadReleaseManifestAsync(config.InstalledManifestPath, release, token);
            foreach (var file in current.Files)
            {
                var path = RestorePath(config.InstallDir, file.Path);
                if (before.ContainsKey(path) || copies.ContainsKey(path)) continue;
                if (unchanged.Remove(path))
                {
                    var actual = new FileInfo(path);
                    if (!actual.Exists || actual.Length != file.Size || !await Hashing.Sha256MatchesAsync(path, file.Sha256, token))
                        throw new InvalidDataException("Unchanged preexisting file no longer matches its recorded manifest.");
                }
                else packageAdded.Add(path);
            }
        }
        if (unchanged.Count != 0 || !deletes.SetEquals(packageAdded))
            throw new InvalidDataException("Backup deletion list is incomplete or contains unexpected paths.");
        foreach (var (target, source) in copies)
        {
            if (before.ContainsKey(target)) continue;
            if (!additionalBackups.TryGetValue(target, out var hash) || !await Hashing.Sha256MatchesAsync(source, hash, token))
                throw new InvalidDataException("Backup contains unexpected or damaged payload data.");
        }
        if (additionalBackups.Keys.Any(path => !copies.ContainsKey(path)))
            throw new InvalidDataException("Backup payload inventory is incomplete.");
        foreach (var (target, file) in before)
        {
            if (!copies.TryGetValue(target, out var source))
            {
                if (deletes.Contains(target))
                    throw new InvalidDataException("Backup would delete a required installation file.");
                source = target;
            }
            var details = new FileInfo(source);
            if (!details.Exists || details.Length != file.Size || !await Hashing.Sha256MatchesAsync(source, file.Sha256, token))
                throw new InvalidDataException("Backup payload does not match the previous installation manifest.");
        }
        return new(deletes.ToArray(), copies, manifestPath, statePath);
    }

    private static async Task<LauncherManifest> ReadReleaseManifestAsync(string path, ReleaseSelection release, CancellationToken token)
    {
        var manifest = await JsonFiles.ReadAsync<LauncherManifest>(path, token);
        LauncherEngine.ValidateManifest(manifest);
        if (manifest.Version != release.Version || manifest.AppId != release.ProjectId ||
            manifest.Channel != release.Channel || manifest.Platform != release.Platform)
            throw new InvalidDataException("Backup manifest belongs to another release.");
        return manifest;
    }

    private static string RestorePath(string root, string relative)
    {
        var path = SafePath.ResolveInsideChecked(root, ReleaseSidecar.Relative(relative));
        var top = Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar)[0];
        if (top == "." || SafePath.FileSystemComparer.Equals(top, MetaDirName))
            throw new InvalidDataException("Backup payload path is reserved.");
        return path;
    }

    private static Dictionary<string, string> ReadBackupCopies(string root, string installDir, CancellationToken token)
    {
        var copies = new Dictionary<string, string>(SafePath.FileSystemComparer);
        var pending = new Stack<string>();
        pending.Push(root);
        var entries = 0;
        while (pending.TryPop(out var folder))
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(folder))
            {
                token.ThrowIfCancellationRequested();
                if (++entries > 500000 || (File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Backup exceeds its inventory limit or contains a linked entry.");
                var relative = Path.GetRelativePath(root, entry);
                if (SafePath.FileSystemComparer.Equals(relative, MetaDirName)) continue;
                var target = RestorePath(installDir, relative);
                if (Directory.Exists(entry))
                {
                    if (File.Exists(target)) throw new InvalidDataException("Backup directory conflicts with an installed file.");
                    pending.Push(entry);
                }
                else if (Directory.Exists(target) || !copies.TryAdd(target, entry))
                    throw new InvalidDataException("Duplicate or conflicting backup destination.");
            }
        }
        return copies;
    }

    private static void ApplyReleaseRestore(ReleaseRestorePlan plan, LauncherConfig config, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var executables = ReadManifestExecutables(plan.Manifest);
        foreach (var path in plan.Deletes)
        {
            File.Delete(path);
        }
        foreach (var (target, source) in plan.Copies)
        {
            var relative = Path.GetRelativePath(config.InstallDir, target).Replace('\\', '/');
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
            RestoreLinuxFileMode(source, target, executables.Contains(relative), config.IsManagedDeployment);
        }
        RestoreMetaFile(plan.Manifest, config.InstalledManifestPath);
        RestoreMetaFile(plan.State, config.InstallStatePath);
    }

    private static HashSet<string> ReadManifestExecutables(string manifestPath)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(manifestPath)) return set;
        try
        {
            using var stream = File.OpenRead(manifestPath);
            var manifest = JsonSerializer.Deserialize<LauncherManifest>(stream, JsonFiles.Options);
            if (manifest is null) return set;
            if (!string.IsNullOrWhiteSpace(manifest.EntryPoint))
                set.Add(manifest.EntryPoint.Replace('\\', '/'));
            if (manifest.Files is not null)
                foreach (var file in manifest.Files)
                    if (file is not null && file.Executable && !string.IsNullOrWhiteSpace(file.Path))
                        set.Add(file.Path.Replace('\\', '/'));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return set;
    }

    private static void RestoreLinuxFileMode(string backupSource, string restoredTarget, bool manifestExecutable, bool managed)
    {
        if (!OperatingSystem.IsLinux()) return;
        var sourceExecutable = (File.GetUnixFileMode(backupSource) & UnixFileMode.UserExecute) != 0;
        if (manifestExecutable || sourceExecutable)
        {
            File.SetUnixFileMode(restoredTarget,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        else if (!managed)
        {
            File.SetUnixFileMode(restoredTarget, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    internal static async Task RestoreUnderLeaseAsync(string backupRoot, LauncherConfig config, InstallationMutationLease lease,
        Action<string>? log = null, CancellationToken cancellationToken = default, IReadOnlyList<string>? firstInstallRemovals = null)
    {
        lease.Validate(config);
        var installDir=config.InstallDir; var installedManifestPath=config.InstalledManifestPath; var installStatePath=config.InstallStatePath;
        if (!Directory.Exists(backupRoot)) throw new DirectoryNotFoundException($"Backup directory does not exist: {backupRoot}");

        var metaDir = Path.Combine(backupRoot, MetaDirName);
        var infoPath = Path.Combine(metaDir, InfoFileName);
        BackupInfo? info = null;
        if (File.Exists(infoPath)) info = await JsonFiles.ReadAsync<BackupInfo>(infoPath, cancellationToken);

        foreach (var addedPath in firstInstallRemovals ?? info?.AddedPaths ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            var installedPath = firstInstallRemovals is null ? SafePath.ResolveInside(installDir, addedPath)
                : SafePath.ResolveInsideChecked(installDir, addedPath);
            if (File.Exists(installedPath))
            {
                File.Delete(installedPath);
                log?.Invoke($"Removed file added by update: {addedPath}");
            }
        }

        var executables = ReadManifestExecutables(Path.Combine(metaDir, ManifestFileName));
        var backupFiles = firstInstallRemovals is null
            ? Directory.EnumerateFiles(backupRoot, "*", SearchOption.AllDirectories) : [];
        foreach (var backupFile in backupFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(backupRoot, backupFile);
            if (relative.StartsWith(MetaDirName + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            var target = SafePath.ResolveInside(installDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(backupFile, target, overwrite: true);
            RestoreLinuxFileMode(backupFile, target, executables.Contains(relative.Replace('\\', '/')), config.IsManagedDeployment);
        }

        RestoreMetaFile(Path.Combine(metaDir, ManifestFileName), installedManifestPath);
        RestoreMetaFile(Path.Combine(metaDir, StateFileName), installStatePath);
        log?.Invoke($"Restored backup {Path.GetFileName(backupRoot)} (previous version: {info?.PreviousVersion ?? "unknown"}).");
    }

    private static void RestoreMetaFile(string backupCopy, string livePath)
    {
        if (File.Exists(backupCopy))
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(livePath));
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            File.Copy(backupCopy, livePath, overwrite: true);
        }
        else if (File.Exists(livePath))
        {
            // The pre-update state had no manifest/state file (fresh install); drop the current one
            // so the next run performs a full repair scan instead of trusting stale metadata.
            File.Delete(livePath);
        }
    }
}
