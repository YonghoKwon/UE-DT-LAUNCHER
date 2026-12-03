using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

public sealed record StorageDirectoryUsage(string Name, long Bytes);
public sealed record StorageTrackUsage(string Track, long Bytes, int ReleaseCount);
public sealed record StorageReleaseTrackCount(string Track, int Published);
public sealed record StorageProjectUsage(string ProjectId, long Bytes, int ReleaseCount, IReadOnlyList<StorageTrackUsage> Tracks);
public sealed record StorageUsage(int Jobs, IReadOnlyList<StorageDirectoryUsage> Directories, IReadOnlyList<StorageReleaseTrackCount> ReleaseTracks, DiskCapacity Capacity,
    IReadOnlyList<StorageProjectUsage> Projects, long LargestReleaseBytes);

public static class StorageMaintenance
{
    private static readonly string[] Areas = ["incoming", "processing", "archive", "releases", "staging"];

    public static StorageUsage Usage(IntakeStore store) => Usage(store.Settings);

    public static StorageUsage Usage(DistributionSettings settings) => Inspect<StorageUsage>(settings, snapshot =>
    {
        var releases = Releases(settings.Root, snapshot);
        var capacity = DiskCapacity.Read(settings.Root, LargestZip(releases), settings.DiskWarning);
        var releaseBytes = releases.ToDictionary(release => release.Directory, _ => 0L, IntakeJobs.PathComparer);
        var directories = DirectoryTotals(settings.Root, releaseBytes);
        var projects = ProjectTotals(releases, releaseBytes);
        var counts = projects.SelectMany(project => project.Tracks).OrderBy(track => track.Track, StringComparer.Ordinal)
            .Select(track => new StorageReleaseTrackCount(track.Track, track.ReleaseCount)).ToArray();
        return new(snapshot is null ? 0 : IntakeJobs.Read(snapshot).Jobs.Count, directories, counts, capacity, projects, releaseBytes.Values.DefaultIfEmpty().Max());
    });

    internal static StorageProjectUsage[] ProjectTotals(IReadOnlyList<PublishedRelease> releases, IReadOnlyDictionary<string, long> releaseBytes) =>
        releases.GroupBy(release => release.Metadata.ProjectId, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => new StorageProjectUsage(group.Key, group.Sum(release => releaseBytes[release.Directory]), group.Count(),
                group.GroupBy(Track, StringComparer.Ordinal).OrderBy(track => track.Key, StringComparer.Ordinal)
                    .Select(track => new StorageTrackUsage(track.Key, track.Sum(release => releaseBytes[release.Directory]), track.Count())).ToArray()))
            .ToArray();

    internal static StorageDirectoryUsage[] DirectoryTotals(string root, Dictionary<string, long>? releaseBytes = null)
        => StorageUsageScan.Read(root, Areas, releaseBytes);

    internal static IReadOnlyList<PublishedRelease> Releases(string root, AuthoritySnapshot? snapshot)
        => snapshot is null ? [] : new CatalogAuthority(snapshot.Store, Path.GetFullPath(root)).Snapshot(snapshot).Releases;

    internal static long LargestZip(IReadOnlyList<PublishedRelease> releases)
        => releases.Select(release => release.Metadata.PackageSize).DefaultIfEmpty().Max();

    internal static DiskCapacity Capacity(DistributionSettings settings) => Inspect(settings, snapshot =>
        DiskCapacity.Read(settings.Root, LargestZip(Releases(settings.Root, snapshot)), settings.DiskWarning));

    internal static T Inspect<T>(DistributionSettings settings, Func<AuthoritySnapshot?, T> action)
    {
        using var lease = OpenInspection(settings.Root, out var snapshot);
        return action(snapshot);
    }

    internal static DistributionMaintenanceLease? OpenInspection(string root, out AuthoritySnapshot? snapshot)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (!Directory.Exists(root)) throw new AuthorityRootException(AuthorityRootKind.MissingRoot, "The server root is unavailable.");
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) throw new IOException("Storage usage refuses a linked root.");
        snapshot = null;
        if (!Directory.EnumerateFileSystemEntries(root).Any()) return null;
        var lease = DistributionMaintenanceLease.Acquire(root, false, create: false, openExistingLock: true);
        try { snapshot = AuthorityStore.InspectExisting(root, validateHistory: false); return lease; }
        catch { lease.Dispose(); throw; }
    }

    private static string Track(PublishedRelease release) => ReleaseRetention.Track(release.Metadata);

    public static object Cleanup(IntakeStore store, bool apply)
    {
        List<string> candidates = [];
        using (var writer = store.LockWriter())
        {
            if (apply) store.Authority.CommitUnderHeldLock(writer, Plan);
            else Plan(store.Authority.ReadSnapshot());

            CommitPlan Plan(AuthoritySnapshot snapshot)
            {
                var jobs = IntakeJobs.Read(snapshot);
                var referenced = jobs.Jobs.Select(job => job.Snapshot).OfType<string>()
                    .Select(path => IntakeJobs.Resolve(store.Root, path)).ToHashSet(IntakeJobs.PathComparer);
                var stale = new HashSet<string>(StringComparer.Ordinal);
                foreach (var work in jobs.ActiveWork)
                {
                    try
                    {
                        using var ownerLock = store.LockJob(work.Job);
                        stale.Add(work.Job);
                    }
                    catch (IOException)
                    {
                        // LockJob attempts once. The writer must never wait for a live job owner.
                        if (work.Scratch is not null) referenced.Add(IntakeJobs.Resolve(store.Root, work.Scratch));
                        if (work.Snapshot is not null) referenced.Add(IntakeJobs.Resolve(store.Root, work.Snapshot));
                    }
                }
                candidates = Directory.EnumerateDirectories(Path.Combine(store.Root, "processing"))
                    .Where(path => !referenced.Contains(path)).ToList();
                return apply && jobs.ActiveWork.RemoveAll(work => stale.Contains(work.Job)) > 0
                    ? jobs.Plan() : CommitPlan.Audit();
            }
        }
        // Includes failed scratch extraction and publication build directories, never active releases or retained ZIPs.
        // New workers register unique scratch paths before creating them. Deletion needs no global writer lock.
        if (apply)
            foreach (var path in candidates)
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Cleanup refuses linked directories.");
                _ = DistributionBackup.Files(path); // Reject nested links, not just the top-level candidate.
                Directory.Delete(path, true);
            }
        return new { Applied = apply, Directories = candidates };
    }
}
