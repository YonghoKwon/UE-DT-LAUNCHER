using System.Security.AccessControl;
using System.Text.Json;
using System.Text.Json.Nodes;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal sealed record RetentionPolicyChange(string? ProjectId, int? Limit, int? Days, bool Unset = false);
internal sealed record RetentionPolicyProject(string ProjectId, bool Known, ReleaseRetentionOverride? Override,
    ReleaseRetentionSettings Effective, IReadOnlyList<StorageReleaseTrackCount> Tracks);
internal sealed record RetentionPolicyView(ReleaseRetentionSettings Defaults, IReadOnlyList<RetentionPolicyProject> Projects);
internal sealed record RetentionPolicyPreview(RetentionPolicyView Current, RetentionPolicyView Proposed,
    int CurrentArchiveCandidates, int ArchiveCandidates, int CurrentPurgeCandidates, int PurgeCandidates, string Confirmation);

internal static class RetentionPolicy
{
    private const int MaxConfigBytes = 1024 * 1024;
    internal static readonly AsyncLocal<Action?> BeforeReplace = new();

    internal static RetentionPolicyView Show(string path, string? expectedRoot = null)
    {
        var config = Read(path);
        if (expectedRoot is not null) RequireRoot(expectedRoot, config.Settings.Root);
        using var lease = Inspect(config.Settings.Root, out var snapshot);
        var catalog = new CatalogAuthority(snapshot.Store, Path.TrimEndingDirectorySeparator(Path.GetFullPath(config.Settings.Root)));
        var releases = catalog.Snapshot(snapshot).Releases;
        return View(config.Settings.ReleaseRetention, releases, catalog, snapshot);
    }

    internal static async Task<RetentionPolicyPreview> PreviewAsync(string path, RetentionPolicyChange change, string? expectedRoot = null)
    {
        var config = Read(path);
        if (expectedRoot is not null) RequireRoot(expectedRoot, config.Settings.Root);
        using var lease = Inspect(config.Settings.Root, out var snapshot);
        return (await PrepareAsync(config, snapshot, change)).Preview;
    }

    internal static async Task<RetentionPolicyView> SaveAsync(string path, RetentionPolicyChange change, string confirmation, string? expectedRoot = null)
    {
        var initial = Read(path);
        if (expectedRoot is not null) RequireRoot(expectedRoot, initial.Settings.Root);
        using (var read = Inspect(initial.Settings.Root, out var baseline))
            RequireConfirmation(confirmation, (await PrepareAsync(initial, baseline, change)).Preview);
        var config = Read(path, captureAccess: true);
        RequireRoot(initial.Settings.Root, config.Settings.Root);
        using var lease = Inspect(config.Settings.Root, out var snapshot);
        var prepared = await PrepareAsync(config, snapshot, change);
        RequireConfirmation(confirmation, prepared.Preview);
        using var authorityWriter = snapshot.Store.Lock();
        if (snapshot.Store.ReadSnapshot().Head.HeadSha256 != snapshot.Head.HeadSha256 || !Read(path).Bytes.AsSpan().SequenceEqual(config.Bytes))
            throw new InvalidOperationException("설정 또는 서버 목록이 변경됐습니다. 다시 미리보세요.");
        if (JsonSerializer.Serialize(config.Settings.ReleaseRetention, JsonFiles.Options) ==
            JsonSerializer.Serialize(prepared.Policy, JsonFiles.Options)) return prepared.Preview.Proposed;

        if (config.PolicyKey != "releaseRetention") config.Document.Remove(config.PolicyKey);
        config.Document["releaseRetention"] = JsonSerializer.SerializeToNode(prepared.Policy, JsonFiles.Options);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(config.Document, JsonFiles.Options);
        if (bytes.Length > MaxConfigBytes) throw new InvalidDataException("서버 설정이 크기 한도를 초과합니다.");
        Write(config, bytes);
        if (!Read(path).Bytes.AsSpan().SequenceEqual(bytes))
            throw new IOException("저장한 버전 보관 설정을 다시 확인할 수 없습니다.");
        return prepared.Preview.Proposed;
    }

    internal static DistributionSettings ReadSettings(string path, string? expectedRoot = null)
    {
        var settings = Read(path).Settings;
        if (expectedRoot is not null) RequireRoot(expectedRoot, settings.Root);
        return settings;
    }

    private static void RequireRoot(string expected, string actual)
    {
        if (!IntakeJobs.PathComparer.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(expected)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(actual))))
            throw new ReleaseMaintenanceException("retention-policy-root-changed", "배포 저장소 경로가 변경됐습니다. 새 설정을 확인한 뒤 명령을 다시 실행하세요.");
    }

    private static DistributionMaintenanceLease Inspect(string root, out AuthoritySnapshot snapshot)
    {
        var lease = DistributionMaintenanceLease.Acquire(root, exclusive: false, create: false, openExistingLock: true);
        try { snapshot = AuthorityStore.InspectExisting(root, validateHistory: false); return lease; }
        catch { lease.Dispose(); throw; }
    }

    private static async Task<(RetentionPolicyPreview Preview, ReleaseRetentionSettings Policy)> PrepareAsync(
        Configuration config, AuthoritySnapshot snapshot, RetentionPolicyChange change)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(config.Settings.Root));
        var catalog = new CatalogAuthority(snapshot.Store, root);
        var view = catalog.Snapshot(snapshot);
        var known = Known(catalog, snapshot, view.Releases);
        var before = config.Settings.ReleaseRetention;
        var after = Change(before, change, known);
        var now = DateTimeOffset.UtcNow;
        async Task<string[]> Candidates(ReleaseRetentionSettings policy, string action)
        {
            var selection = await ReleaseRetention.SelectAsync(root, snapshot, view, catalog, policy, action, null, now);
            return selection.Candidates.Select(release => release.ReleaseId).ToArray();
        }
        var oldArchive = await Candidates(before, "prune");
        var newArchive = await Candidates(after, "prune");
        var oldPurge = await Candidates(before, "purge");
        var newPurge = await Candidates(after, "purge");
        var token = AuthorityDocuments.Hash(JsonSerializer.SerializeToUtf8Bytes(new
        {
            config = AuthorityDocuments.Hash(config.Bytes), snapshot.Head.HeadSha256, change, oldArchive, newArchive, oldPurge, newPurge
        }));
        return (new(View(before, view.Releases, known), View(after, view.Releases, known),
            oldArchive.Length, newArchive.Length, oldPurge.Length, newPurge.Length, token), after);
    }

    private static HashSet<string> Known(CatalogAuthority catalog, AuthoritySnapshot snapshot, IReadOnlyList<PublishedRelease> releases)
        => releases.Select(release => release.Metadata.ProjectId).Concat(catalog.Retired(snapshot)
            .Select(row => row.Release.Metadata.ProjectId)).ToHashSet(StringComparer.Ordinal);

    internal static RetentionPolicyView View(ReleaseRetentionSettings policy, IReadOnlyList<PublishedRelease> releases,
        CatalogAuthority? catalog, AuthoritySnapshot? snapshot) =>
        View(policy, releases, catalog is null || snapshot is null ? new(StringComparer.Ordinal) : Known(catalog, snapshot, releases));

    private static RetentionPolicyView View(ReleaseRetentionSettings policy, IReadOnlyList<PublishedRelease> releases, HashSet<string> known)
    {
        var tracks = releases.ToLookup(row => row.Metadata.ProjectId, StringComparer.Ordinal);
        var ids = known.Union(policy.Projects?.Keys ?? [], StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return new(new(policy.MaxReleasesPerTrack, policy.ArchiveDays), ids.Select(id => new RetentionPolicyProject(
            id, known.Contains(id), policy.Projects?.GetValueOrDefault(id), policy.Effective(id),
            tracks[id].GroupBy(row => ReleaseRetention.Track(row.Metadata), StringComparer.Ordinal).OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => new StorageReleaseTrackCount(group.Key, group.Count())).ToArray())).ToArray());
    }

    internal static ReleaseRetentionSettings Change(ReleaseRetentionSettings policy, RetentionPolicyChange change, HashSet<string> known)
    {
        ReleaseRetentionSettings result;
        if (change.ProjectId is null)
        {
            if (change.Unset || (change.Limit is null && change.Days is null)) throw new ArgumentException("변경할 기본값을 입력하세요.");
            result = policy with { MaxReleasesPerTrack = change.Limit ?? policy.MaxReleasesPerTrack, ArchiveDays = change.Days ?? policy.ArchiveDays };
        }
        else
        {
            var overrides = new Dictionary<string, ReleaseRetentionOverride>(policy.Projects ?? new Dictionary<string, ReleaseRetentionOverride>(), StringComparer.Ordinal);
            if (change.Unset)
            {
                if (!overrides.Remove(change.ProjectId)) throw new ArgumentException("해제할 프로젝트별 설정이 없습니다.");
            }
            else
            {
                if (!known.Contains(change.ProjectId)) throw new ArgumentException("등록된 프로젝트를 확인할 수 없습니다. 표시된 프로젝트 ID를 사용하세요.");
                if (change.Limit is null && change.Days is null) throw new ArgumentException("변경할 프로젝트별 값을 입력하세요.");
                var old = overrides.GetValueOrDefault(change.ProjectId);
                overrides[change.ProjectId] = new(change.Limit ?? old?.MaxReleasesPerTrack, change.Days ?? old?.ArchiveDays);
            }
            result = policy with { Projects = overrides.Count == 0 ? null : overrides };
        }
        ReleaseRetentionSettings.Validate(result);
        return result;
    }

    private static void RequireConfirmation(string value, RetentionPolicyPreview preview)
    {
        if (!string.Equals(value, preview.Confirmation, StringComparison.Ordinal))
            throw new InvalidOperationException("확인 값이 다르거나 설정·서버 목록이 변경됐습니다. 다시 미리보세요.");
    }

    private sealed record Configuration(string Path, byte[] Bytes, JsonObject Document, string PolicyKey,
        DistributionSettings Settings, LinuxFileAccess.Metadata? LinuxAccess);

    private static string CheckedPath(string path)
    {
        var full = Path.GetFullPath(path);
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(full)!, full);
        try
        {
            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("링크 경로의 서버 설정은 사용할 수 없습니다.");
        }
        catch (FileNotFoundException) { }
        return full;
    }

    private static Configuration Read(string path, bool captureAccess = false)
    {
        var full = CheckedPath(path);
        try
        {
            using var stream = OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(full) : AuthorityDisk.OpenReader(full);
            if (stream.Length is <= 0 or > MaxConfigBytes) throw new InvalidDataException("서버 설정 크기가 올바르지 않습니다.");
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new IOException("읽는 중 서버 설정이 변경됐습니다.");
            ReadOnlySpan<byte> json = bytes.AsSpan();
            if (json.StartsWith(new byte[] { 0xef, 0xbb, 0xbf })) json = json[3..];
            var doc = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("서버 설정은 JSON 객체여야 합니다.");
            var policyKeys = doc.Select(property => property.Key).Where(key => key.Equals("releaseRetention", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (policyKeys.Length > 1) throw new InvalidDataException("서버 설정에 버전 보관 설정이 중복됩니다.");
            if (policyKeys.Length == 1) ValidateDocument(doc[policyKeys[0]], allowProjects: true);
            var settings = doc.Deserialize<DistributionSettings>(JsonFiles.Options) ?? throw new InvalidDataException("서버 설정을 읽을 수 없습니다.");
            ReleaseRetentionSettings.Validate(settings.ReleaseRetention);
            var access = OperatingSystem.IsLinux() && captureAccess ? LinuxFileAccess.ReadMetadata(stream.SafeFileHandle) : null;
            return new(full, bytes, doc, policyKeys.FirstOrDefault() ?? "releaseRetention", settings, access);
        }
        catch (JsonException error) { throw new InvalidDataException("서버 설정 JSON 또는 버전 보관 숫자 형식이 올바르지 않습니다.", error); }
    }

    private static void ValidateDocument(JsonNode? node, bool allowProjects)
    {
        if (node is not JsonObject values) throw new InvalidDataException("버전 보관 설정은 JSON 객체여야 합니다.");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (field, value) in values)
        {
            if (!names.Add(field)) throw new InvalidDataException("버전 보관 설정에 중복 필드가 있습니다.");
            if (field.Equals("projects", StringComparison.OrdinalIgnoreCase) && allowProjects && value is JsonObject projects)
            {
                foreach (var project in projects) ValidateDocument(project.Value, allowProjects: false);
            }
            else if ((!field.Equals("maxReleasesPerTrack", StringComparison.OrdinalIgnoreCase) &&
                      !field.Equals("archiveDays", StringComparison.OrdinalIgnoreCase)) || value is not JsonValue number || !number.TryGetValue<int>(out _))
                throw new InvalidDataException("버전 보관 설정의 필드 또는 정수 값이 올바르지 않습니다.");
        }
    }

    private static void Write(Configuration config, byte[] bytes)
    {
        var path = config.Path;
        var directory = Path.GetDirectoryName(path)!;
        var backup = CheckedPath(path + ".bak");
        var temp = AuthorityDisk.Temporary(path);
        var backupTemp = AuthorityDisk.Temporary(backup);
        var ownsTemp = false;
        var ownsBackupTemp = false;
        try
        {
            Stage(temp, bytes, config, ref ownsTemp);
            Stage(backupTemp, config.Bytes, config, ref ownsBackupTemp);
            EnsureCurrent();
            AuthorityDisk.Rename(backupTemp, backup, replace: true);
            AuthorityDisk.FlushDirectory(directory);
            BeforeReplace.Value?.Invoke();
            EnsureCurrent();
            AuthorityDisk.Rename(temp, path, replace: true);
            AuthorityDisk.FlushDirectory(directory);
        }
        finally
        {
            if (ownsTemp) AuthorityDisk.TryDelete(temp);
            if (ownsBackupTemp) AuthorityDisk.TryDelete(backupTemp);
        }

        void EnsureCurrent()
        {
            var current = Read(path, captureAccess: true);
            if (!current.Bytes.AsSpan().SequenceEqual(config.Bytes) ||
                OperatingSystem.IsLinux() && !current.LinuxAccess!.HasSameAccess(config.LinuxAccess!))
                throw new IOException("저장 직전 서버 설정이나 접근 권한이 변경됐습니다. 다시 미리보세요.");
        }
    }

    private static void Stage(string path, byte[] bytes, Configuration config, ref bool owned)
    {
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var empty = new FileStream(path, options)) owned = true;
        if (OperatingSystem.IsWindows()) new FileInfo(path).SetAccessControl(new FileInfo(config.Path).GetAccessControl(AccessControlSections.Access));
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        if (OperatingSystem.IsLinux()) LinuxFileAccess.PreserveAccess(stream.SafeFileHandle, config.LinuxAccess!);
        stream.Flush(true);
    }

    internal static int Number(string value, string field)
        => int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number : throw new ArgumentException(field + "에는 0 이상의 정수를 입력하세요.");

    internal static async Task<int> RunAsync(string path, IReadOnlyList<string> arguments, TextWriter output, TextWriter error)
    {
        try
        {
            var action = arguments.FirstOrDefault();
            if (action == "show" && arguments.Count == 1)
            {
                output.WriteLine(JsonSerializer.Serialize(Show(path), JsonFiles.Options));
                return 0;
            }
            if (action is not ("set" or "unset")) throw new ArgumentException("retention-policy show, set 또는 unset을 사용하세요.");
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var index = 1; index < arguments.Count; index += 2)
            {
                var flag = arguments[index];
                if (index + 1 >= arguments.Count || flag is not ("--project" or "--max-releases-per-track" or "--archive-days" or "--confirm") ||
                    arguments[index + 1].StartsWith("--", StringComparison.Ordinal) || !options.TryAdd(flag, arguments[index + 1]))
                    throw new ArgumentException("버전 보관 명령의 옵션과 값에 중복이나 누락이 있습니다.");
            }
            var project = options.GetValueOrDefault("--project");
            var limit = options.GetValueOrDefault("--max-releases-per-track");
            var days = options.GetValueOrDefault("--archive-days");
            if (action == "unset" && (project is null || limit is not null || days is not null))
                throw new ArgumentException("unset에는 해제할 --project만 지정하세요.");
            var change = new RetentionPolicyChange(project, limit is null ? null : Number(limit, "트랙 상한"),
                days is null ? null : Number(days, "보관 기간"), action == "unset");
            if (options.TryGetValue("--confirm", out var confirmation))
                output.WriteLine(JsonSerializer.Serialize(await SaveAsync(path, change, confirmation), JsonFiles.Options));
            else output.WriteLine(JsonSerializer.Serialize(await PreviewAsync(path, change), JsonFiles.Options));
            return 0;
        }
        catch (Exception problem) when (problem is ArgumentException or InvalidDataException or InvalidOperationException)
        {
            error.WriteLine("버전 보관 정책: " + problem.Message);
            return 1;
        }
    }
}
