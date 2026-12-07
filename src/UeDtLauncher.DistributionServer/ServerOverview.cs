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
    private const int MaxAuditGenerations = 20_000;
    private const int MaxClientAuditRows = 20_000;

    private sealed record DiskView(string Root, long LogicalBytes, IReadOnlyList<StorageDirectoryUsage> Directories,
        DiskCapacity Capacity, IReadOnlyList<StorageProjectUsage> Projects, int Unreadable, int OtherMounts);
    private sealed record ProjectView(string ProjectId, int MaxReleasesPerTrack, ProjectTrack[] Tracks);
    private sealed record ProjectTrack(string Track, string? RecommendedRelease, string? RecommendedVersion,
        int Published, DateTimeOffset? LatestPublishedAtUtc);
    private sealed record SigningPublicKey(string KeyId, string Sha256);
    private sealed record KeyView(string KeyId, bool SigningFileExists, bool PublicFileExists, string? PublicKeySha256,
        bool SigningKeyVerified, SigningPublicKey[] TrustedKeys, int? ValidDeviceKeys, int? RevokedDeviceKeys, int? ExpiredDeviceKeys, int Tokens);
    private sealed record ClientKey(string? KeyId, string State, DateTimeOffset? RegisteredAtUtc, string? ExpiresAtUtc,
        bool HasUploadPermission);
    private sealed record ClientView(string ClientId, IReadOnlyList<string> Addresses, IReadOnlyList<ReleaseGrant> Grants,
        bool HasLauncherTrack, IReadOnlyList<string> UploadGrants, bool HasUploadPermission, bool Revoked,
        DateTimeOffset? LastAccessAtUtc, ClientKey[] Keys);
    private sealed record RecentJob(string JobId, string State, DateTimeOffset? UpdatedAtUtc, string? ReleaseId);
    private sealed record ReleaseView(int Published, int Failed, int Waiting, int Rejected, RecentJob[] Recent);
    private sealed record AuditView(Dictionary<string, DateTimeOffset?> LatestJob, Dictionary<string, DateTimeOffset?> LegacyPublished,
        StoredAuthorityEvent[]? ClientRows, bool Limited);
    internal sealed record SectionResult(string Verdict, string Summary, object Data);

    internal static string DiskRoot(string store)
    {
        store = Path.TrimEndingDirectorySeparator(Path.GetFullPath(store));
        return OperatingSystem.IsLinux() && store == "/dt/store" ? "/dt" : store;
    }

    internal static async Task<Dictionary<string, SectionResult>> ReadAsync(DistributionSettings settings, string? section,
        CancellationToken token = default, int auditGenerationLimit = MaxAuditGenerations, OverviewProgress? progress = null)
    {
        token.ThrowIfCancellationRequested();
        var store = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.Root));
        var sections = section is null ? Sections.Where(name => name != "disk").ToArray() : [section];
        var diskFolders = store == DiskRoot(store) ? StoreAreas : DeploymentAreas;
        progress?.Start(section == "disk" ? diskFolders.Length + 2 : sections.Length + 1, "서버 기록 조회");
        using var lease = StorageMaintenance.OpenInspection(store, out var snapshot);
        var catalog = snapshot is null ? null : new CatalogAuthority(snapshot.Store, store);
        var view = section is null or "disk" or "projects" or "releases"
            ? snapshot is null ? new PromotionSnapshot(false, [], []) : catalog!.Snapshot(snapshot)
            : null;
        var jobs = snapshot is not null && (section is null or "projects" or "releases") ? IntakeJobs.Read(snapshot).Jobs : [];
        var includeClients = section is null or "keys" or "clients";
        var audit = ReadAudit(snapshot, jobs, includeClients, section is null or "releases", section is null or "projects",
            auditGenerationLimit, token);
        var credentials = snapshot is not null && includeClients
            ? CredentialAuthority.ClientInventory(snapshot, audit.ClientRows ?? [])
            : (Keys: Array.Empty<RegisteredDeviceKey>(), Tokens: Array.Empty<CredentialMetadata>(), Revoked: new HashSet<string>(StringComparer.Ordinal));
        var now = DateTimeOffset.UtcNow;
        var report = new Dictionary<string, SectionResult>(StringComparer.Ordinal);
        progress?.Complete("서버 기록 조회");
        foreach (var name in sections)
        {
            token.ThrowIfCancellationRequested();
            report.Add(name, name switch
            {
                "disk" => ReadDisk(settings, store, view!, token, progress),
                "projects" => ReadProjects(settings, catalog, snapshot, view!, jobs, audit),
                "keys" => ReadKeys(settings, credentials.Keys, credentials.Revoked, credentials.Tokens.Length, now, audit.ClientRows is not null),
                "clients" => await ReadClientsAsync(settings, snapshot, credentials, audit.ClientRows, now),
                _ => ReadReleases(view!, jobs, audit)
            });
            if (name != "disk") progress?.Complete(name switch
            {
                "projects" => "프로젝트", "keys" => "키", "clients" => "등록 PC", _ => "접수·게시"
            });
        }
        return report;
    }

    private static AuditView ReadAudit(AuthoritySnapshot? snapshot, IReadOnlyList<StoredIntakeJob> jobs,
        bool includeClients, bool includeRecentJobs, bool includeLegacyPublication, int generationLimit, CancellationToken token)
    {
        var latest = (includeRecentJobs ? jobs : []).ToDictionary(job => job.Id, _ => (DateTimeOffset?)null, StringComparer.Ordinal);
        var published = (includeLegacyPublication ? jobs : []).Where(job => job.State == "published" && job.PublishedAt is null)
            .ToDictionary(job => job.Id, _ => (DateTimeOffset?)null, StringComparer.Ordinal);
        if (snapshot is null || (!includeClients && latest.Count == 0 && published.Count == 0)) return new(latest, published, [], false);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(generationLimit);
        var first = Math.Max(0, snapshot.Generation - generationLimit + 1);
        var limited = first != 0;
        Dictionary<(string Action, string Id), StoredAuthorityEvent>? clients = includeClients && !limited ? new() : null;
        var needJobHistory = latest.Count != 0 || published.Count != 0;
        if (clients is null && !needJobHistory) return new(latest, published, null, limited);
        for (var generation = first; ; generation++)
        {
            token.ThrowIfCancellationRequested();
            foreach (var row in snapshot.Store.ReadBatch(snapshot, generation).Events)
            {
                token.ThrowIfCancellationRequested();
                if (JobStates.Contains(row.Action) && latest.ContainsKey(row.Job)) latest[row.Job] = row.At;
                if (row.Action == "published" && published.ContainsKey(row.Job)) published[row.Job] = row.At;
                if (clients is null) continue;
                if (row.Action == "device-key-added") clients.TryAdd((row.Action, row.Job), row);
                else if (row.Action == "client-revoked") clients.TryAdd((row.Action, row.Job.Split('/', 2)[0]), row);
                if (clients.Count <= MaxClientAuditRows) continue;
                if (!needJobHistory) return new(latest, published, null, limited);
                clients = null;
            }
            if (generation == snapshot.Generation) break;
        }
        return new(latest, published, clients?.Values.ToArray(), limited);
    }

    private static SectionResult ReadDisk(DistributionSettings settings, string store, PromotionSnapshot view, CancellationToken token,
        OverviewProgress? progress)
    {
        var root = DiskRoot(store);
        var names = root == store ? StoreAreas : DeploymentAreas;
        var directories = names.ToDictionary(name => Path.Combine(root, name), _ => 0L, IntakeJobs.PathComparer);
        var releaseBytes = view.Releases.ToDictionary(release => release.Directory, _ => 0L, IntakeJobs.PathComparer);
        var remaining = names.ToHashSet(IntakeJobs.PathComparer);
        var (bytes, unreadable, otherMounts) = StorageUsageScan.ReadTree(root, store, releaseBytes, directories, token, name =>
        {
            if (remaining.Remove(name)) progress?.Complete(name);
        });
        foreach (var name in names.Where(remaining.Contains)) progress?.Complete(name);
        var areas = names.Select(name => new StorageDirectoryUsage(name, directories[Path.Combine(root, name)])).ToList();
        areas.Add(new("기타", bytes - areas.Sum(area => area.Bytes)));
        var capacity = DiskCapacity.Read(store, StorageMaintenance.LargestZip(view.Releases), settings.DiskWarning);
        var projects = StorageMaintenance.ProjectTotals(view.Releases, releaseBytes);
        progress?.Complete("기타 및 프로젝트 합계");
        var partial = unreadable > 0 || otherMounts > 0;
        return Result(new DiskView(root, bytes, areas, capacity, projects,
            unreadable, otherMounts), capacity.Status != "ok" || partial,
            partial ? "읽을 수 없거나 다른 마운트에 있는 항목이 빠졌습니다." :
            capacity.Status == "ok" ? "디스크 여유 공간이 기준을 충족합니다." : "디스크 여유 공간을 확인하세요.");
    }

    private static SectionResult ReadProjects(DistributionSettings settings, CatalogAuthority? catalog, AuthoritySnapshot? snapshot,
        PromotionSnapshot view, IReadOnlyList<StoredIntakeJob> jobs, AuditView audit)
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
                        audit.LegacyPublished.GetValueOrDefault(release.JobId)).Max());
            }).ToArray())).ToArray();
        var noRecommendation = projects.Sum(project => project.Tracks.Count(track => track.RecommendedVersion is null));
        var overLimit = projects.Where(project => project.MaxReleasesPerTrack > 0)
            .Sum(project => project.Tracks.Count(track => track.Published > project.MaxReleasesPerTrack));
        var limited = audit.Limited && audit.LegacyPublished.Any(job => job.Value is null);
        return Result(projects, noRecommendation > 0 || overLimit > 0 || limited,
            $"프로젝트 {projects.Length}개 · 권장판 없음 {noRecommendation}트랙 · 상한 초과 {overLimit}트랙" +
            (limited ? " · 오래된 게시 시각 일부 미확인" : ""));
    }

    private static SectionResult ReadKeys(DistributionSettings settings, RegisteredDeviceKey[] keys, HashSet<string> revoked,
        int tokenCount, DateTimeOffset now, bool completeClientAudit)
    {
        var signingPath = Path.GetFullPath(settings.SigningKeyPath);
        var publicPath = Path.Combine(Path.GetDirectoryName(signingPath)!, "release-public.pem");
        var signingFile = OrdinaryFileExists(signingPath);
        var publicFile = !IntakeJobs.PathComparer.Equals(signingPath, publicPath) && OrdinaryFileExists(publicPath);
        var fingerprint = publicFile ? PublicFingerprint(publicPath) : null;
        var verified = fingerprint is not null && signingFile && fingerprint == PublicFingerprint(signingPath, signer: true);
        var retired = keys.Count(key => key.Revoked || revoked.Contains(key.ClientId));
        var expired = keys.Count(key => !key.Revoked && !revoked.Contains(key.ClientId) &&
            CredentialLifecycle.IsExpired(key.ExpiresAtUtc, key.Expired, now));
        var issues = new List<string>();
        if (!signingFile) issues.Add("서명 파일 없음");
        if (fingerprint is null) issues.Add("공개키 지문 확인 불가");
        if (!verified && fingerprint is not null && signingFile) issues.Add("서명 키와 공개키 대응 확인 안 됨");
        if (!completeClientAudit) issues.Add("감사 기록 한도를 넘어 PC 키 상태 미확인");
        else if (expired > 0) issues.Add($"만료된 PC 키 {expired}개");
        return Result(new KeyView(settings.SigningKeyId, signingFile, publicFile, fingerprint,
            verified, verified ? [new(settings.SigningKeyId, fingerprint!)] : [], completeClientAudit ? keys.Length - retired - expired : null,
            completeClientAudit ? retired : null, completeClientAudit ? expired : null, tokenCount),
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

    internal static string? PublicFingerprint(string path, bool signer = false)
    {
        byte[]? bytes = null;
        char[]? pem = null;
        try
        {
            using var directory = EnrollmentDirectory.Open(Path.GetDirectoryName(path)!);
            using var stream = directory.OpenFile(Path.GetFileName(path));
            if (OperatingSystem.IsWindows()) _ = MaintenanceStorage.RegularFileIdentity(stream);
            var length = stream.Length;
            if (length is <= 0 or > 4096) return null;
            bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            pem = System.Text.Encoding.UTF8.GetChars(bytes);
            if (!signer && (!PemEncoding.TryFind(pem, out var fields) || !pem.AsSpan()[fields.Label].SequenceEqual("PUBLIC KEY")))
                return null;
            using var key = ECDsa.Create();
            // Use the same entire-file parse and signing operation as the publisher.
            key.ImportFromPem(pem);
            if (signer) _ = key.SignData(ReadOnlySpan<byte>.Empty, HashAlgorithmName.SHA256);
            return Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        { return null; }
        finally
        {
            if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
            if (pem is not null) Array.Clear(pem);
        }
    }

    private static async Task<SectionResult> ReadClientsAsync(DistributionSettings settings, AuthoritySnapshot? snapshot,
        (RegisteredDeviceKey[] Keys, CredentialMetadata[] Tokens, HashSet<string> Revoked) inventory,
        IReadOnlyList<StoredAuthorityEvent>? audit, DateTimeOffset now)
    {
        if (audit is null)
            return Result(Array.Empty<ClientView>(), true, "감사 기록 한도를 넘어 등록 PC 이력을 확인하지 못했습니다. client list로 확인하세요.");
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
                first.UploadGrants, group.Any(row => row.HasUploadPermission), first.ClientRevoked, first.LastAccessAtUtc,
                group.Select(row => new ClientKey(row.KeyId, row.ClientRevoked || row.KeyRevoked ? "revoked" :
                    row.Expired ? "expired" : row.KeyId is null ? "missing" : "valid", row.RegisteredAtUtc, row.ExpiresAtUtc,
                    row.HasUploadPermission)).ToArray());
        }).ToArray();
        var inactive = clients.Count(client => !client.Revoked && settings.AuthenticationMode == "request-signature-v1" &&
            !client.Keys.Any(key => key.State == "valid"));
        return Result(clients, inactive > 0, $"등록 PC {clients.Length}대 · 사용할 키 없음 {inactive}대");
    }

    private static SectionResult ReadReleases(PromotionSnapshot view, IReadOnlyList<StoredIntakeJob> jobs,
        AuditView audit)
    {
        var releases = view.Releases.ToDictionary(release => release.JobId, StringComparer.Ordinal);
        var recent = jobs.Select(job => new RecentJob(job.Id, job.State,
            audit.LatestJob.GetValueOrDefault(job.Id) ?? job.PublishedAt, releases.GetValueOrDefault(job.Id)?.ReleaseId))
            .OrderByDescending(job => job.UpdatedAtUtc).ThenBy(job => job.JobId, StringComparer.Ordinal).Take(10).ToArray();
        var published = jobs.Count(job => job.State == "published");
        var failed = jobs.Count(job => job.State == "failed");
        var rejected = jobs.Count(job => job.State == "rejected");
        var waiting = jobs.Count - published - failed - rejected;
        var limited = audit.Limited && recent.Any(job => job.UpdatedAtUtc is null);
        return Result(new ReleaseView(published, failed, waiting, rejected, recent), failed > 0 || waiting > 0 || limited,
            $"게시 {published} · 실패 {failed} · 대기/진행 {waiting} · 거절 {rejected}" +
            (limited ? " · 오래된 작업 시각 일부 미확인" : ""));
    }

    private static SectionResult Result<T>(T data, bool warn, string summary) where T : notnull =>
        new(warn ? "주의" : "정상", summary, data);
}
