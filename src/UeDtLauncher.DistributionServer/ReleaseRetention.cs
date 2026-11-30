using System.Text.Json;
using System.Text.Json.Serialization;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

public sealed record ReleaseRetentionOverride(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxReleasesPerTrack = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ArchiveDays = null);

public sealed record ReleaseRetentionSettings(int MaxReleasesPerTrack = 10, int ArchiveDays = 7,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, ReleaseRetentionOverride>? Projects = null)
{
    internal ReleaseRetentionSettings Effective(string projectId)
    {
        var project = Projects?.GetValueOrDefault(projectId);
        return new(project?.MaxReleasesPerTrack ?? MaxReleasesPerTrack, project?.ArchiveDays ?? ArchiveDays);
    }

    internal static void Validate(ReleaseRetentionSettings? settings)
    {
        if (settings is null || settings.MaxReleasesPerTrack < 0 || settings.ArchiveDays is < 0 or > 365000)
            throw new InvalidDataException("버전 보관 기본값은 0 이상의 개수와 0~365000일이어야 합니다.");
        if (settings.Projects is null) return;
        foreach (var (id, project) in settings.Projects)
        {
            try { ReleaseSidecar.Segment(id); }
            catch (InvalidDataException error) { throw new InvalidDataException("프로젝트 ID 형식이 올바르지 않습니다.", error); }
            if (project is null || project.MaxReleasesPerTrack < 0 || project.ArchiveDays is < 0 or > 365000)
                throw new InvalidDataException("프로젝트별 보관값은 0 이상의 개수와 0~365000일이어야 합니다.");
        }
    }
}

internal sealed record ReleaseRetentionProtection(string ReleaseId, IReadOnlyList<string> Reasons);
internal sealed record ReleaseRetentionTrack(string Track, int Published, int Protected, int Planned, int RemainingOverLimit);
internal sealed record ReleaseRetentionCandidate(string ReleaseId, IReadOnlyList<BackupFile> Files, IReadOnlyList<RetentionDirectory> Directories);
internal sealed record ReleaseRetentionPlan(int SchemaVersion, Guid PlanId, string Root, string Action, ReleaseSelection? Selection,
    string Head, int CatalogSchema, ReleaseRetentionSettings Policy, DateTimeOffset CreatedAt,
    IReadOnlyList<ReleaseRetentionTrack> Tracks, IReadOnlyList<ReleaseRetentionProtection> Protected,
    IReadOnlyList<ReleaseRetentionCandidate> Candidates, string Fingerprint);

internal sealed class ReleaseMaintenanceException(string code, string message, Exception? inner = null)
    : InvalidOperationException(message, inner)
{
    internal string Code { get; } = code;
}

internal static partial class ReleaseRetention
{
    internal const string ArchiveArea = "archive/release-retention";
    private const string QuarantineArea = "archive/release-retention-quarantine";
    private const string JournalName = ".release-retention.json";
    private const string CursorName = ".release-retention-cursor.json";
    private const int MaxPlanBytes = 64 * 1024 * 1024;
    internal const string FirstArchiveWarning = "First archive permanently upgrades the store format. Earlier server versions cannot be rolled back. Create and verify an offline backup immediately before confirming.";
    internal const string StopService = "Stop serve/watch and workers before applying. For dt-setup systemd use systemctl --user stop ue-dt-distribution.service and start it after maintenance.";
    internal static readonly AsyncLocal<Action<string>?> Boundary = new();
    internal static readonly AsyncLocal<TimeProvider?> Clock = new();
    private static DateTimeOffset Now => (Clock.Value ?? TimeProvider.System).GetUtcNow();

    internal static bool Pending(string root) => Path.Exists(SafePath.ResolveInsideChecked(root, JournalName));

    internal static void RejectPending(string root)
    {
        if (Pending(root)) throw new ReleaseMaintenanceException("release-maintenance-pending",
            "Release maintenance is interrupted. Resume the confirmed plan before other operations.");
    }

    internal static async Task<ReleaseRetentionPlan> PlanAsync(DistributionSettings settings, string action, ReleaseSelection? selection)
    {
        var root = Root(settings);
        RejectPending(root);
        var snapshot = AuthorityStore.InspectExisting(root, validateHistory: false);
        using var lease = DistributionMaintenanceLease.Acquire(root, exclusive: false, create: false);
        var plan = await BuildAsync(settings, snapshot, action, selection, Now, Guid.NewGuid());
        if (snapshot.Store.ReadSnapshot().Head.HeadSha256 != plan.Head)
            throw new InvalidOperationException("Authority HEAD changed while planning. Preview again.");
        _ = EncodePlan(plan);
        return plan;
    }

    internal static ReleaseRetentionPlan ReadPlan(string path) => ReadBounded<ReleaseRetentionPlan>(path, MaxPlanBytes);

    private static async Task<ReleaseRetentionPlan> BuildAsync(DistributionSettings settings, AuthoritySnapshot snapshot, string action,
        ReleaseSelection? selection, DateTimeOffset createdAt, Guid id)
    {
        var root = Root(settings);
        if (action is not ("prune" or "delete" or "purge") || (action == "delete") != (selection is not null))
            throw new InvalidDataException("Invalid release maintenance selection.");
        selection?.Validate();
        var catalog = new CatalogAuthority(snapshot.Store, root);
        var view = catalog.Snapshot(snapshot);
        var selected = await SelectAsync(root, snapshot, view, catalog, settings.ReleaseRetention, action, selection, createdAt);
        var approved = new List<ReleaseRetentionCandidate>();
        foreach (var release in selected.Candidates)
            approved.Add(await InventoryAsync(release.ReleaseId, release.Directory));
        var plan = new ReleaseRetentionPlan(1, id, root, action, selection, snapshot.Head.HeadSha256,
            snapshot.Get(AuthorityArea.Catalog).GetProperty("schemaVersion").GetInt32(),
            settings.ReleaseRetention, createdAt, selected.Tracks, selected.Protected, approved, "");
        return plan with { Fingerprint = Hash(plan) };
    }

    internal sealed record SelectionSummary(IReadOnlyList<ReleaseRetentionTrack> Tracks,
        IReadOnlyList<ReleaseRetentionProtection> Protected, IReadOnlyList<PublishedRelease> Candidates);

    internal static async Task<SelectionSummary> SelectAsync(string root, AuthoritySnapshot snapshot, PromotionSnapshot view,
        CatalogAuthority catalog, ReleaseRetentionSettings policy, string action, ReleaseSelection? selection, DateTimeOffset createdAt)
    {
        ReleaseRetentionSettings.Validate(policy);
        var tracks = new List<ReleaseRetentionTrack>();
        var candidates = new List<PublishedRelease>();
        var protectedReleases = new List<ReleaseRetentionProtection>();
        var intake = IntakeJobs.Read(snapshot);
        var protection = await ProtectionAsync(root, view, intake);
        if (action == "purge")
        {
            foreach (var row in catalog.Retired(snapshot).Where(row => row.PurgedAt is null)
                .OrderBy(row => row.Release.ReleaseId, StringComparer.Ordinal))
            {
                if (protection.TryGetValue(row.Release.ReleaseId, out var reasons))
                    protectedReleases.Add(new(row.Release.ReleaseId, reasons));
                else if (createdAt - row.ArchivedAt >= TimeSpan.FromDays(policy.Effective(row.Release.Metadata.ProjectId).ArchiveDays))
                    candidates.Add(row.Release);
            }
        }
        else
        {
            var jobs = intake.Jobs.ToDictionary(job => job.Id, StringComparer.Ordinal);
            var publicationHistory = new Lazy<ILookup<string, DateTimeOffset>>(() => snapshot.Store.ReadAudit(snapshot)
                .Where(entry => entry.Action == "published").ToLookup(entry => entry.Job, entry => entry.At));
            DateTimeOffset PublishedAt(PublishedRelease release) => jobs.GetValueOrDefault(release.JobId)?.PublishedAt ??
                publicationHistory.Value[release.JobId].Select(time => (DateTimeOffset?)time).LastOrDefault() ??
                throw new InvalidDataException("Publication time is unavailable for " + release.ReleaseId);

            if (selection is not null && !view.Releases.Any(release => release.ReleaseId == selection.ReleaseId))
                throw new InvalidOperationException("Select an exact published release.");
            foreach (var group in view.Releases.GroupBy(row => Track(row.Metadata)).OrderBy(row => row.Key, StringComparer.Ordinal))
            {
                var protectedCount = 0;
                var available = new List<PublishedRelease>();
                foreach (var release in group.OrderBy(row => row.ReleaseId, StringComparer.Ordinal))
                {
                    if (protection.TryGetValue(release.ReleaseId, out var reasons))
                    {
                        protectedReleases.Add(new(release.ReleaseId, reasons));
                        protectedCount++;
                    }
                    else available.Add(release);
                }
                var limit = policy.Effective(group.First().Metadata.ProjectId).MaxReleasesPerTrack;
                var excess = limit == 0 ? 0 : Math.Max(0, group.Count() - limit);
                var selected = action == "delete"
                    ? available.Where(row => row.ReleaseId == selection!.ReleaseId).ToArray()
                    : excess == 0 ? [] : available.OrderBy(PublishedAt)
                        .ThenBy(row => row.Metadata.Version, SemVerComparer.Instance)
                        .ThenBy(row => row.ReleaseId, StringComparer.Ordinal).Take(excess).ToArray();
                candidates.AddRange(selected);
                tracks.Add(new(group.Key, group.Count(), protectedCount, selected.Length, Math.Max(0, excess - selected.Length)));
            }
        }

        return new(tracks, protectedReleases, candidates);
    }

    private static async Task<Dictionary<string, List<string>>> ProtectionAsync(string root, PromotionSnapshot view, IntakeJobs intake)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Protect(string id, string reason)
        {
            if (!result.TryGetValue(id, out var reasons)) result[id] = reasons = [];
            if (!reasons.Contains(reason)) reasons.Add(reason);
        }
        foreach (var history in view.Events.GroupBy(entry => entry.Track))
        {
            var current = history.Last();
            Protect(current.ReleaseId, "current recommendation");
            if (current.PreviousRelease is { } previous) Protect(previous, "previous recommendation");
        }
        var active = intake.ActiveWork.ToLookup(work => work.Job, StringComparer.Ordinal);
        foreach (var job in intake.Jobs.OrderBy(row => row.Id, StringComparer.Ordinal))
        {
            if (job.State is not ("pending" or "publishing" or "validating") && !active.Contains(job.Id)) continue;
            var path = job.Snapshot ?? active[job.Id].Select(work => work.Snapshot).OfType<string>().SingleOrDefault();
            if (path is null) throw new InvalidDataException("An active intake job has no verified release identity. Preview again once intake settles.");
            var sidecar = SafePath.ResolveInsideChecked(root, path + "/release.json");
            if (!File.Exists(sidecar))
                throw new InvalidDataException("An active intake job has no complete snapshot. Preview again once intake settles.");
            var metadata = SidecarPackageValidator.Parse(await SidecarPackageValidator.ReadDocumentAsync(sidecar, CancellationToken.None));
            Protect(metadata.ReleaseId, "pending or processing intake");
        }
        return result;
    }

    internal static string Track(ReleaseSidecar metadata) =>
        string.Join('/', metadata.ProjectId, metadata.Environment, metadata.Channel, metadata.Platform);

    internal static object Preview(ReleaseRetentionPlan plan) => new
    {
        Plan = plan,
        Warning = plan.CatalogSchema == AuthorityDocuments.Schema && plan.Candidates.Count != 0 ? FirstArchiveWarning : null,
        Maintenance = StopService
    };

    private static string Root(DistributionSettings settings) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.Root));
    private static string Hash<T>(T value) => AuthorityDocuments.Hash(JsonSerializer.SerializeToUtf8Bytes(value, JsonFiles.Options));

    private static byte[] EncodePlan(ReleaseRetentionPlan plan)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(plan, JsonFiles.Options);
        if (bytes.Length > MaxPlanBytes) throw new InvalidDataException("Release maintenance plan exceeds its size limit.");
        return bytes;
    }

    private static T ReadBounded<T>(string path, int limit)
    {
        using var input = AuthorityDisk.OpenReader(path);
        if (input.Length > limit) throw new InvalidDataException("Release maintenance document exceeds its size limit.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Release maintenance document changed while reading.");
        return JsonSerializer.Deserialize<T>(bytes, JsonFiles.Options) ??
            throw new InvalidDataException("Release maintenance document is missing.");
    }

    private sealed class SemVerComparer : IComparer<string>
    {
        internal static readonly SemVerComparer Instance = new();
        private static readonly System.Text.RegularExpressions.Regex Pattern = new(
            @"\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z");

        public int Compare(string? x, string? y)
        {
            var left = Pattern.Match(x ?? "");
            var right = Pattern.Match(y ?? "");
            var leftValid = IsValid(left);
            var rightValid = IsValid(right);
            if (leftValid != rightValid) return leftValid ? -1 : 1;
            if (!leftValid) return StringComparer.Ordinal.Compare(x, y);
            for (var index = 1; index <= 3; index++)
            {
                var comparison = Number(left.Groups[index].Value, right.Groups[index].Value);
                if (comparison != 0) return comparison;
            }
            var a = left.Groups[4];
            var b = right.Groups[4];
            if (a.Success != b.Success) return a.Success ? -1 : 1;
            if (!a.Success) return 0;
            var partsA = a.Value.Split('.');
            var partsB = b.Value.Split('.');
            for (var index = 0; index < Math.Min(partsA.Length, partsB.Length); index++)
            {
                var partA = partsA[index];
                var partB = partsB[index];
                var numericA = partA.All(char.IsAsciiDigit);
                var numericB = partB.All(char.IsAsciiDigit);
                var comparison = numericA && numericB ? Number(partA, partB)
                    : numericA != numericB ? numericA ? -1 : 1 : string.CompareOrdinal(partA, partB);
                if (comparison != 0) return comparison;
            }
            return partsA.Length.CompareTo(partsB.Length);
        }

        private static int Number(string left, string right) => left.Length != right.Length
            ? left.Length.CompareTo(right.Length) : string.CompareOrdinal(left, right);

        private static bool IsValid(System.Text.RegularExpressions.Match match) => match.Success &&
            !match.Groups[4].Value.Split('.').Any(part => part.Length > 1 && part[0] == '0' && part.All(char.IsAsciiDigit));
    }
}
