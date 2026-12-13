using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher;

internal sealed partial class PortableUninstall
{
    private sealed record ResumeTrack(string Project, string Environment, string Channel, string Platform);

    private void ReadAppResumeCaches(InstalledAppInventory inventory,
        List<InstalledAppInventory.ResumeLocation> locations, CancellationToken token)
    {
        var stateRoot = Resolve(config.StateRootDir);
        var sharedState = registrations.Unknown.Count != 0 || registrations.Shares(stateRoot) ||
            registrations.Shares(Resolve(config.InstallDir));
        var owner = RuntimeIdentities.Current().Owner;
        var knownStates = locations.Select(location => location.StateDirectory).ToHashSet(Paths);
        var inspectedGenerations = new HashSet<string>(Paths);
        var installed = inventory.Folders.Where(app => !app.Previous && app.RecordConfirmed)
            .ToDictionary(app => app.Path, Paths);
        foreach (var group in locations.GroupBy(location => location.StateDirectory, Paths))
        {
            token.ThrowIfCancellationRequested();
            var state = group.Key;
            if (!SafePath.IsInside(stateRoot, state, SafePath.FileSystemComparison)) continue;
            var cache = Path.Combine(state, "resume-cache");
            var generations = Path.GetDirectoryName(state)!;
            if (Paths.Equals(Path.GetFileName(generations), "loc"))
                ReadUnboundGenerations(generations);

            if (!TryReadResumeDirectory(cache)) continue;
            var candidates = group.Distinct().ToArray();
            var location = candidates[0];
            if (sharedState || candidates.Length != 1 || registrations.Shares(location.AppPath) ||
                registrations.Shares(cache) || OverlapsRuntimeData(cache))
            {
                Keep(cache, Unverified, needsLauncherFileReview: true);
                continue;
            }

            installed.TryGetValue(location.AppPath, out var app);
            var environment = location.Environment ?? app?.Environment ?? config.Environment;
            var channel = location.Channel ?? app?.Channel ?? config.Channel;
            var track = new ResumeTrack(location.Project, environment, channel, config.TargetPlatform);
            var found = ReadResumePartitions(cache, track, owner, token);
            if (found)
                lockPaths.Add(location.Simple ? SingleInstanceLock.LockPathFor(location.AppPath) : Path.Combine(state, "update.lock"));
        }

        // A layout change can drop the entire location key. Walk only the two
        // generated track namespaces, and only far enough to report cache paths.
        foreach (var layout in new[] { "simple", "short" })
        {
            token.ThrowIfCancellationRequested();
            Enumerate(Path.Combine(stateRoot, layout, "track"), 0, project =>
            {
                token.ThrowIfCancellationRequested();
                try { ReleaseSidecar.Segment(Path.GetFileName(project)); }
                catch (InvalidDataException) { return; }
                foreach (var environment in KnownValues.Environments)
                foreach (var channel in KnownValues.Channels)
                {
                    token.ThrowIfCancellationRequested();
                    var generations = Path.Combine(project, environment, channel, config.TargetPlatform, "loc");
                    try
                    {
                        if (PortableUninstallFiles.Attributes(generations) is not { } type ||
                            (type & FileAttributes.Directory) == 0) continue;
                        LogFileCleanup.CheckUninstallMount(stateRoot, generations, directory: true);
                    }
                    catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { continue; }
                    ReadUnboundGenerations(generations);
                }
            });
        }

        void ReadUnboundGenerations(string generations)
        {
            if (!inspectedGenerations.Add(generations)) return;
            Enumerate(generations, 0, generation =>
            {
                token.ThrowIfCancellationRequested();
                if (!knownStates.Contains(generation) && Guid.TryParseExact(Path.GetFileName(generation), "N", out _))
                    _ = TryReadResumeDirectory(Path.Combine(generation, "resume-cache"), preserve: true);
            }, launcherFiles: true);
        }
    }

    private bool TryReadResumeDirectory(string path, bool preserve = false)
    {
        try
        {
            if (PortableUninstallFiles.Attributes(path) is not { } type) return false;
            if (!preserve && (type & FileAttributes.Directory) != 0) return true;
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
        Keep(path, Unverified, needsLauncherFileReview: true);
        return false;
    }

    private bool ReadResumePartitions(string cache, ResumeTrack track, string owner, CancellationToken token)
    {
        var found = false;
        var portableCache = Path.Combine(cache, "v3");
        if (!TryReadResumeDirectory(portableCache)) return false;
        Enumerate(portableCache, 0, partition =>
        {
            token.ThrowIfCancellationRequested();
            var partitionName = Path.GetFileName(partition);
            if (!IsSha256(partitionName))
            {
                Keep(partition, Unverified, needsLauncherFileReview: true);
                return;
            }
            if (!TryReadResumeDirectory(partition)) return;

            Enumerate(partition, 0, path =>
            {
                token.ThrowIfCancellationRequested();
                var digest = Path.GetFileName(path);
                var recordPath = Path.Combine(path, "resume.json");
                try
                {
                    LogFileCleanup.CheckUninstallMount(MountRootFor(recordPath), recordPath);
                    if (!IsSha256(digest) ||
                        ReadResumeRecord(recordPath, partitionName, digest, track, owner) is not { } recordDigest)
                    {
                        Keep(path, Unverified, needsLauncherFileReview: true);
                        return;
                    }
                    FileEntry(recordPath, "3D 앱 다운로드의 전용 이어받기 기록", order: 10, digest: recordDigest, cleanupRoot: cache);
                    if (!entries.TryGetValue(recordPath, out var recordEntry) || recordEntry.File is null) return;
                    found = true;

                    Enumerate(path, 0, file =>
                    {
                        token.ThrowIfCancellationRequested();
                        var name = Path.GetFileName(file);
                        var dot = name.IndexOf('.');
                        if (dot == 64 && IsSha256(name[..dot]) && name[dot..] is ".partial" or ".verified" or ".verified.new")
                            FileEntry(file, "3D 앱 다운로드의 전용 이어받기 파일", cleanupRoot: cache);
                        else if (!Paths.Equals(file, recordPath)) Keep(file, Unverified, needsLauncherFileReview: true);
                    }, launcherFiles: true);
                }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
                { Keep(path, Unverified, needsLauncherFileReview: true); }
            }, launcherFiles: true);
        }, launcherFiles: true);
        return found;
    }

    private static string? ReadResumeRecord(string path, string partition, string manifest, ResumeTrack track, string owner)
    {
        using var input = UninstallRegistrations.Open(path);
        var length = input.Length;
        if (length is <= 0 or > 64 * 1024) return null;
        var bytes = new byte[(int)length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) return null;
        if (JsonSerializer.Deserialize<ResumeRecord>(bytes, JsonFiles.Options) is not
            { SchemaVersion: 3, Session: "", ReleaseId: { } id } record || record.Owner != owner ||
            record.ManifestSha256 != manifest || ResumeCache.Digest(owner + "\0" + id) != partition ||
            id.Split('/') is not [var project, var environment, var channel, var version, var platform])
            return null;

        var release = new ReleaseSelection(project, environment, channel, platform, version);
        release.Validate();
        if (!Paths.Equals(project, track.Project) ||
            !environment.Equals(track.Environment, StringComparison.OrdinalIgnoreCase) ||
            !channel.Equals(track.Channel, StringComparison.OrdinalIgnoreCase) || platform != track.Platform)
            return null;
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
}
