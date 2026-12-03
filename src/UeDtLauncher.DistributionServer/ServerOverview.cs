using System.Security.Cryptography;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static partial class ServerOverview
{
    internal static readonly string[] Sections = ["disk", "projects", "keys", "clients", "releases"];
    private static readonly string[] DeploymentAreas = ["store", "ue-dt-updates", "publish", "incoming", "keys", "config", "tools"];
    private static readonly string[] StoreAreas = ["incoming", "processing", "archive", "releases", "staging"];
    private static readonly HashSet<string> JobStates = new(
        ["waiting", "validating", "pending", "publishing", "published", "failed", "rejected"], StringComparer.Ordinal);

    private sealed record DiskView(string Root, long LogicalBytes, IReadOnlyList<StorageDirectoryUsage> Directories,
        DiskCapacity Capacity, IReadOnlyList<StorageProjectUsage> Projects, int Unreadable, int OtherMounts);
    private sealed record ProjectView(string ProjectId, int MaxReleasesPerTrack, ProjectTrack[] Tracks);
    private sealed record ProjectTrack(string Track, string? RecommendedRelease, string? RecommendedVersion,
        int Published, DateTimeOffset? LatestPublishedAtUtc);
    private sealed record SigningPublicKey(string KeyId, string Sha256);
    private sealed record KeyView(string KeyId, bool SigningFileExists, bool PublicFileExists, string? PublicKeySha256,
        SigningPublicKey[] TrustedKeys, int ValidDeviceKeys, int RevokedDeviceKeys, int ExpiredDeviceKeys, int Tokens);
    private sealed record ClientKey(string? KeyId, string State, DateTimeOffset? RegisteredAtUtc, string? ExpiresAtUtc,
        bool HasUploadPermission);
    private sealed record ClientView(string ClientId, IReadOnlyList<string> Addresses, IReadOnlyList<ReleaseGrant> Grants,
        bool HasLauncherTrack, IReadOnlyList<string> UploadGrants, bool HasUploadPermission, bool Revoked,
        DateTimeOffset? LastAccessAtUtc, ClientKey[] Keys);
    private sealed record RecentJob(string JobId, string State, DateTimeOffset? UpdatedAtUtc, string? ReleaseId);
    private sealed record ReleaseView(int Published, int Failed, int Waiting, int Rejected, RecentJob[] Recent);
    internal sealed record SectionResult(string Verdict, string Summary, object Data);

    internal static string DiskRoot(string store)
    {
        store = Path.TrimEndingDirectorySeparator(Path.GetFullPath(store));
        return OperatingSystem.IsLinux() && store == "/dt/store" ? "/dt" : store;
    }

    internal static async Task<Dictionary<string, SectionResult>> ReadAsync(DistributionSettings settings, string? section,
        CancellationToken token = default)
    {
        var store = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.Root));
        using var lease = StorageMaintenance.OpenInspection(store, out var snapshot);
        var catalog = snapshot is null ? null : new CatalogAuthority(snapshot.Store, store);
        var view = section is null or "disk" or "projects" or "releases"
            ? snapshot is null ? new PromotionSnapshot(false, [], []) : catalog!.Snapshot(snapshot)
            : null;
        var audit = snapshot is not null && section != "disk" ? snapshot.Store.ReadAudit(snapshot).ToArray() : [];
        var jobs = snapshot is not null && (section is null or "projects" or "releases") ? IntakeJobs.Read(snapshot).Jobs : [];
        var credentials = snapshot is not null && (section is null or "keys" or "clients")
            ? CredentialAuthority.ClientInventory(snapshot, audit)
            : (Keys: Array.Empty<RegisteredDeviceKey>(), Tokens: Array.Empty<CredentialMetadata>(), Revoked: new HashSet<string>(StringComparer.Ordinal));
        var publishedTimes = audit.Where(row => row.Action == "published").ToLookup(row => row.Job, row => row.At, StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        var clients = section is null or "clients" ? await ReadClientsAsync(settings, snapshot, credentials, audit, now) : null;
        var report = new Dictionary<string, SectionResult>(StringComparer.Ordinal);
        foreach (var name in Sections)
        {
            token.ThrowIfCancellationRequested();
            if (section is not null && section != name) continue;
            report.Add(name, name switch
            {
                "disk" => ReadDisk(settings, store, view!, token),
                "projects" => ReadProjects(settings, catalog, snapshot, view!, jobs, publishedTimes),
                "keys" => ReadKeys(settings, credentials.Keys, credentials.Revoked, credentials.Tokens.Length, now),
                "clients" => clients!,
                _ => ReadReleases(view!, jobs, audit)
            });
        }
        return report;
    }

    private static SectionResult ReadDisk(DistributionSettings settings, string store, PromotionSnapshot view, CancellationToken token)
    {
        var root = DiskRoot(store);
        var names = root == store ? StoreAreas : DeploymentAreas;
        var directories = names.ToDictionary(name => Path.Combine(root, name), _ => 0L, IntakeJobs.PathComparer);
        var releaseBytes = view.Releases.ToDictionary(release => release.Directory, _ => 0L, IntakeJobs.PathComparer);
        var (bytes, unreadable, otherMounts) = StorageUsageScan.ReadTree(root, releaseBytes, directories, token);
        var areas = names.Select(name => new StorageDirectoryUsage(name, directories[Path.Combine(root, name)])).ToList();
        areas.Add(new("기타", bytes - areas.Sum(area => area.Bytes)));
        var capacity = DiskCapacity.Read(store, StorageMaintenance.LargestZip(view.Releases), settings.DiskWarning);
        var partial = unreadable > 0 || otherMounts > 0;
        return Result(new DiskView(root, bytes, areas, capacity, StorageMaintenance.ProjectTotals(view.Releases, releaseBytes),
            unreadable, otherMounts), capacity.Status != "ok" || partial,
            partial ? "읽을 수 없거나 다른 마운트에 있는 항목이 빠졌습니다." :
            capacity.Status == "ok" ? "디스크 여유 공간이 기준을 충족합니다." : "디스크 여유 공간을 확인하세요.");
    }

    private static SectionResult ReadProjects(DistributionSettings settings, CatalogAuthority? catalog, AuthoritySnapshot? snapshot,
        PromotionSnapshot view, IReadOnlyList<StoredIntakeJob> jobs, ILookup<string, DateTimeOffset> publishedTimes)
    {
        ReleaseRetentionSettings.Validate(settings.ReleaseRetention);
        var policy = RetentionPolicy.View(settings.ReleaseRetention, view.Releases, catalog, snapshot);
        var releases = view.Releases.ToLookup(release => ReleaseRetention.Track(release.Metadata), StringComparer.Ordinal);
        var revisions = view.Events.ToLookup(entry => entry.Track, StringComparer.Ordinal);
        var jobById = jobs.ToDictionary(job => job.Id, StringComparer.Ordinal);
        var projects = policy.Projects.Select(project => new ProjectView(project.ProjectId, project.Effective.MaxReleasesPerTrack,
            project.Tracks.Select(track =>
            {
                var recommended = ReleasePromotions.Inspect(view with { Events = revisions[track.Track].ToArray() }, track.Track).RecommendedRelease;
                var active = releases[track.Track];
                return new ProjectTrack(track.Track, recommended, active.FirstOrDefault(release => release.ReleaseId == recommended)?.Metadata.Version,
                    track.Published, active.Select(release => jobById.GetValueOrDefault(release.JobId)?.PublishedAt ??
                        publishedTimes[release.JobId].Select(value => (DateTimeOffset?)value).LastOrDefault()).Max());
            }).ToArray())).ToArray();
        var noRecommendation = projects.Sum(project => project.Tracks.Count(track => track.RecommendedVersion is null));
        var overLimit = projects.Where(project => project.MaxReleasesPerTrack > 0)
            .Sum(project => project.Tracks.Count(track => track.Published > project.MaxReleasesPerTrack));
        return Result(projects, noRecommendation > 0 || overLimit > 0,
            $"프로젝트 {projects.Length}개 · 권장판 없음 {noRecommendation}트랙 · 상한 초과 {overLimit}트랙");
    }

    private static SectionResult ReadKeys(DistributionSettings settings, RegisteredDeviceKey[] keys, HashSet<string> revoked,
        int tokenCount, DateTimeOffset now)
    {
        var signingPath = Path.GetFullPath(settings.SigningKeyPath);
        var publicPath = Path.Combine(Path.GetDirectoryName(signingPath)!, "release-public.pem");
        var signingFile = OrdinaryFileExists(signingPath);
        var publicFile = !IntakeJobs.PathComparer.Equals(signingPath, publicPath) && OrdinaryFileExists(publicPath);
        var fingerprint = publicFile ? PublicFingerprint(publicPath) : null;
        var retired = keys.Count(key => key.Revoked || revoked.Contains(key.ClientId));
        var expired = keys.Count(key => !key.Revoked && !revoked.Contains(key.ClientId) &&
            CredentialLifecycle.IsExpired(key.ExpiresAtUtc, key.Expired, now));
        var issues = new List<string>();
        if (!signingFile) issues.Add("서명 파일 없음");
        if (fingerprint is null) issues.Add("공개키 지문 확인 불가");
        if (expired > 0) issues.Add($"만료된 PC 키 {expired}개");
        return Result(new KeyView(settings.SigningKeyId, signingFile, publicFile, fingerprint,
            fingerprint is null ? [] : [new(settings.SigningKeyId, fingerprint)], keys.Length - retired - expired, retired, expired, tokenCount),
            issues.Count > 0, issues.Count > 0 ? string.Join(" · ", issues) : "서명 파일과 공개키를 확인했습니다.");
    }

    private static bool OrdinaryFileExists(string path)
    {
        try
        {
            SafePath.EnsureNoReparsePoints(Path.GetPathRoot(path)!, path);
            return File.Exists(path);
        }
        catch (InvalidOperationException) { return false; }
    }

    private static string? PublicFingerprint(string path)
    {
        try
        {
            using var stream = OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(path) : AuthorityDisk.OpenReader(path);
            _ = MaintenanceStorage.RegularFileIdentity(stream);
            var length = stream.Length;
            if (length is <= 0 or > 4096) return null;
            var bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            var pem = System.Text.Encoding.UTF8.GetString(bytes);
            if (!PemEncoding.TryFind(pem, out var fields) || pem[fields.Label] != "PUBLIC KEY") return null;
            using var key = ECDsa.Create();
            key.ImportFromPem(pem.AsSpan()[fields.Location]);
            return Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        { return null; }
    }

    private static async Task<SectionResult> ReadClientsAsync(DistributionSettings settings, AuthoritySnapshot? snapshot,
        (RegisteredDeviceKey[] Keys, CredentialMetadata[] Tokens, HashSet<string> Revoked) inventory,
        IReadOnlyList<StoredAuthorityEvent> audit, DateTimeOffset now)
    {
        ClientEnrollment.ClientRow[] rows;
        try
        {
            ClientEnrollment.RequireNoClientPolicyChange(settings.Root);
            rows = await ClientEnrollment.ListClientsAsync(settings, inventory, audit, now);
            ClientEnrollment.RequireNoClientPolicyChange(settings.Root);
            if (snapshot is not null && snapshot.Store.ReadSnapshot().Head.HeadSha256 != snapshot.Head.HeadSha256)
                return Result(Array.Empty<ClientView>(), true, "조회 중 저장소 상태가 바뀌었습니다. 등록 PC를 다시 조회하세요.");
        }
        catch (ClientPolicyPendingException)
        {
            return Result(Array.Empty<ClientView>(), true, "등록 PC 정책 변경 중입니다. 완료 후 다시 조회하세요.");
        }
        var clients = rows.GroupBy(row => row.ClientId, StringComparer.Ordinal).Select(group =>
        {
            var first = group.First();
            return new ClientView(group.Key, first.Addresses, first.Grants,
                first.Grants.Any(grant => ClientEnrollment.ClientGrantTrack(grant) == EnrollmentInputs.LauncherTrack),
                first.UploadGrants, group.Any(row => row.HasUploadPermission), first.ClientRevoked, null,
                group.Select(row => new ClientKey(row.KeyId, row.ClientRevoked || row.KeyRevoked ? "revoked" :
                    row.Expired ? "expired" : row.KeyId is null ? "missing" : "valid", row.RegisteredAtUtc, row.ExpiresAtUtc,
                    row.HasUploadPermission)).ToArray());
        }).ToArray();
        var inactive = clients.Count(client => !client.Revoked && settings.AuthenticationMode == "request-signature-v1" &&
            !client.Keys.Any(key => key.State == "valid"));
        return Result(clients, inactive > 0, $"등록 PC {clients.Length}대 · 사용할 키 없음 {inactive}대");
    }

    private static SectionResult ReadReleases(PromotionSnapshot view, IReadOnlyList<StoredIntakeJob> jobs,
        IReadOnlyList<StoredAuthorityEvent> audit)
    {
        var lastEvents = audit.Where(row => JobStates.Contains(row.Action)).ToLookup(row => row.Job, StringComparer.Ordinal);
        var releases = view.Releases.ToDictionary(release => release.JobId, StringComparer.Ordinal);
        var recent = jobs.Select(job => new RecentJob(job.Id, job.State,
            lastEvents[job.Id].LastOrDefault()?.At ?? job.PublishedAt, releases.GetValueOrDefault(job.Id)?.ReleaseId))
            .OrderByDescending(job => job.UpdatedAtUtc).ThenBy(job => job.JobId, StringComparer.Ordinal).Take(10).ToArray();
        var published = jobs.Count(job => job.State == "published");
        var failed = jobs.Count(job => job.State == "failed");
        var rejected = jobs.Count(job => job.State == "rejected");
        var waiting = jobs.Count - published - failed - rejected;
        return Result(new ReleaseView(published, failed, waiting, rejected, recent), failed > 0 || waiting > 0,
            $"게시 {published} · 실패 {failed} · 대기/진행 {waiting} · 거절 {rejected}");
    }

    private static SectionResult Result<T>(T data, bool warn, string summary) where T : notnull =>
        new(warn ? "주의" : "정상", summary, data);
}
