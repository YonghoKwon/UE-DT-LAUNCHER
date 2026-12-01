using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal sealed record FtpSubmission(string UploadId, string JobId, string State, bool OriginalRemoved, string? PreservedAt);
internal sealed record FtpCleanupFailure(string UploadId, string JobId, IReadOnlyList<string> Locations);
internal sealed class IntakeOperationException(string message, FtpCleanupFailure? cleanup = null) : InvalidOperationException(message)
{
    internal FtpCleanupFailure? Cleanup { get; } = cleanup;
}
internal sealed class FtpSelectionException(string message) : InvalidOperationException(message);

internal static class FtpIntake
{
    internal const string Inbox = "ftp-inbox";
    private const string WorkArea = ".ftp-intake";
    private sealed record Transfer(string Id, string SourceName, string PackageFile, string ZipHash,
        string MetadataHash, string DirectoryIdentity, string ZipIdentity, string MetadataIdentity, long ZipBytes, string Phase);
    internal sealed record RetryEvidence(string Id, string SourceName, string PackageFile, string ZipHash,
        string MetadataHash, string DirectoryIdentity, string ZipIdentity, string MetadataIdentity, long ZipBytes);
    internal static readonly AsyncLocal<Action<string, IntakeJob>?> Boundary = new();

    internal static void RequireNoPending(string root)
    {
        var work = SafePath.ResolveInsideChecked(root, WorkArea);
        if (Directory.Exists(work) && Directory.EnumerateFiles(work, "*.json").Any())
            throw new InvalidOperationException("Resolve interrupted FTP intake before offline backup or restore.");
        var inbox = SafePath.ResolveInsideChecked(root, Inbox);
        if (Directory.Exists(inbox) && Directory.EnumerateFileSystemEntries(inbox).Any())
            throw new InvalidOperationException("Submit or secure FTP originals before offline backup or restore.");
    }

    internal static async Task<FtpSubmission> SubmitAsync(IntakeStore store, string directory, CancellationToken token,
        Action<string>? reserved = null)
    {
        using var maintenance = DistributionMaintenanceLease.Acquire(store.Root, false, create: false);
        var source = SourcePath(store, directory);
        MaintenanceStorage.PrivateDirectory(SafePath.ResolveInsideChecked(store.Root, WorkArea));
        var id = FolderId(Path.GetFileName(source));
        using (Lock(store.Root, id))
        {
            var target = Incoming(store.Root, id);
            if (File.Exists(Journal(store.Root, id)) || FindExact(store, target) is not null || Path.Exists(target))
                throw new IntakeOperationException($"이 FTP 폴더 이름은 이미 사용되었습니다. 기존 접수는 FTP 업로드 ID {id}로 확인하고 새 반입에는 다른 폴더 이름을 사용하세요.");
            var record = await PrepareAsync(store, source, id, token);
            Write(store.Root, record);
            reserved?.Invoke(Incoming(store.Root, id));
            Move(store.Root, record);
        }
        return await CompleteAsync(store, id, token);
    }

    internal static async Task<FtpSubmission> SubmitOrResumeAsync(IntakeStore store, string directory,
        Action<string> selected, CancellationToken token)
    {
        using var maintenance = DistributionMaintenanceLease.Acquire(store.Root, false, create: false);
        var source = SourcePath(store, directory);
        var name = Path.GetFileName(source);
        var id = FolderId(name);
        var target = Incoming(store.Root, id);
        MaintenanceStorage.PrivateDirectory(SafePath.ResolveInsideChecked(store.Root, WorkArea));
        using (Lock(store.Root, id))
        {
            var journal = Journal(store.Root, id);
            var job = FindExact(store, target);
            if (File.Exists(journal))
            {
                var record = ReadTransfer(store.Root, id);
                if (!IntakeJobs.PathComparer.Equals(record.SourceName, name) ||
                    Path.Exists(source) && (record.Phase != "prepared" || Path.Exists(target)))
                    throw new FtpSelectionException("이미 사용된 FTP 폴더 이름입니다.");
                selected(id);
                if (record.Phase == "prepared") await ResumeMoveAsync(store.Root, record, token);
            }
            else if (job is not null)
            {
                if (Path.Exists(source))
                    throw new FtpSelectionException("이미 사용된 FTP 폴더 이름입니다.");
                if (!HasFtpEvidence(store, id, job))
                    throw new FtpSelectionException("이 폴더에 연결된 FTP 작업을 확인할 수 없습니다.");
                selected(id);
            }
            else
            {
                if (Path.Exists(target))
                    throw new FtpSelectionException("FTP 접수 경로에 작업 기록이 없는 파일이 있습니다.");
                var record = await PrepareAsync(store, source, id, token);
                Write(store.Root, record);
                selected(id);
                Move(store.Root, record);
            }
        }
        return await CompleteAsync(store, id, token, resume: true);
    }

    internal static async Task<FtpSubmission> ResumeAsync(IntakeStore store, string id, CancellationToken token)
    {
        if (!Guid.TryParseExact(id, "N", out var parsed) || parsed.ToString("N") != id)
            throw new FtpSelectionException("FTP 업로드 ID 형식이 올바르지 않습니다.");
        using var maintenance = DistributionMaintenanceLease.Acquire(store.Root, false, create: false);
        var target = Incoming(store.Root, id);
        if (File.Exists(Journal(store.Root, id)))
        {
            using var lease = Lock(store.Root, id);
            if (File.Exists(Journal(store.Root, id)))
            {
                var record = ReadTransfer(store.Root, id);
                if (record.Phase == "prepared") await ResumeMoveAsync(store.Root, record, token);
            }
        }
        else if (FindExact(store, target) is not { } job || !HasFtpEvidence(store, id, job))
            throw new FtpSelectionException("이 업로드 ID의 FTP 접수를 찾을 수 없습니다.");
        return await CompleteAsync(store, id, token, resume: true);
    }

    private static string SourcePath(IntakeStore store, string directory)
    {
        var inbox = SafePath.ResolveInsideChecked(store.Root, Inbox);
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!IntakeJobs.PathComparer.Equals(Path.GetDirectoryName(source), inbox))
            throw new IntakeOperationException("Select a completed folder immediately under the store's ftp-inbox.");
        var name = Path.GetFileName(source);
        ReleaseSidecar.Segment(name);
        return SafePath.ResolveInsideChecked(inbox, name);
    }

    private static string FolderId(string name)
    {
        // Both FTP entry points reserve the same inbox name, including after original cleanup and restore.
        var canonical = OperatingSystem.IsWindows() ? name.ToUpperInvariant() : name;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("ftp-accept:" + canonical));
        return Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant();
    }

    private static async Task<Transfer> PrepareAsync(IntakeStore store, string source, string id, CancellationToken token)
    {
        if (!Directory.Exists(source)) throw new IntakeOperationException("FTP folder is missing.");
        var actor = RuntimeIdentities.Current();
        var owner = RuntimeIdentities.DirectoryOwner(source);
        if (owner != actor.Owner && (!actor.Administrator || owner != RuntimeIdentities.DirectoryOwner(store.Root)))
            throw new IntakeOperationException("FTP folder must belong to the store operator.");
        var income = SafePath.ResolveInsideChecked(store.Root, "incoming");
        if (AuthorityDisk.DirectoryMountId(source) != AuthorityDisk.DirectoryMountId(income))
            throw new IntakeOperationException("FTP inbox and incoming must be on the same filesystem.");

        var sidecarPath = SafePath.ResolveInsideChecked(source, "release.json");
        byte[] sidecar;
        string metadataIdentity;
        await using (var input = OpenRegular(sidecarPath))
        {
            metadataIdentity = MaintenanceStorage.RegularFileIdentity(input);
            sidecar = await EnrollmentInputs.ReadBoundedAsync(input, UploadProtocol.MaxSidecarBytes);
        }
        var release = SidecarPackageValidator.Parse(sidecar);
        if (ReleaseSidecar.Relative(release.PackageFile) != release.PackageFile)
            throw new InvalidDataException("Invalid FTP package filename.");
        var package = SafePath.ResolveInsideChecked(source, release.PackageFile);
        string zipIdentity;
        await using (var input = OpenRegular(package))
        {
            if (input.Length != release.PackageSize) throw new InvalidDataException("FTP ZIP length differs from release.json.");
            zipIdentity = MaintenanceStorage.RegularFileIdentity(input);
        }
        var record = new Transfer(id, Path.GetFileName(source), release.PackageFile, release.PackageSha256.ToLowerInvariant(),
            Convert.ToHexString(SHA256.HashData(sidecar)).ToLowerInvariant(), MaintenanceStorage.DirectoryIdentity(source),
            zipIdentity, metadataIdentity, release.PackageSize, "prepared");

        // Only move a completed pair. Intake will verify its own private copy again.
        await VerifyAsync(source, record, partial: false, token);
        return record;
    }

    private static IntakeJob? FindExact(IntakeStore store, string target)
    {
        var jobs = store.FindBySources([target]);
        if (jobs.Count > 1) throw new InvalidDataException("FTP source is recorded by multiple jobs.");
        return jobs.SingleOrDefault();
    }

    private static bool HasFtpEvidence(IntakeStore store, string id, IntakeJob job)
    {
        var jobs = IntakeJobs.Read(store.Authority.ReadSnapshot());
        var path = IntakeJobs.Relative(store.Root, job.Source);
        return File.Exists(Journal(store.Root, id)) ||
            jobs.Jobs.Any(row => row.Id == job.Id && row.FtpRetry?.Id == id) ||
            jobs.MaintenanceDeletions.Any(row => row.Id == "ftp-" + id && row.Job == job.Id && row.Path == path);
    }

    private static async Task<FtpSubmission> CompleteAsync(IntakeStore store, string id, CancellationToken token, bool resume = false)
    {
        var target = Incoming(store.Root, id);
        var job = resume ? FindExact(store, target) : store.Find(IntakeStore.JobId(target));
        var jobId = job?.Id ?? IntakeStore.JobId(target);
        if ((job is null || job.State is "waiting" or "validating") && Directory.Exists(target))
        {
            if (jobId != IntakeStore.JobId(target))
                throw new IntakeOperationException("Interrupted FTP intake belongs to a different store location.");
            try { job = await store.IngestAsync(target, token); }
            catch (IOException) when (Directory.Exists(target)) { job = store.Find(jobId); }
        }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (job is null || job.State is "waiting" or "validating" || !resume && job.State == "publishing")
        {
            if (!Directory.Exists(target) && job is null)
                throw new IntakeOperationException("FTP intake has no recorded job or incoming folder.");
            if (timer.Elapsed > TimeSpan.FromMinutes(30)) throw new IntakeOperationException("FTP intake is waiting; check job " + jobId);
            await Task.Delay(TimeSpan.FromSeconds(1), token);
            job = store.Find(jobId);
        }
        Boundary.Value?.Invoke("intake-completed", job);
        for (var attempt = 0; ; attempt++)
        {
            try { await ReconcileAsync(store, id, token); break; }
            catch (IOException) when (attempt < 4 && File.Exists(Journal(store.Root, id)))
            { await Task.Delay(TimeSpan.FromMilliseconds(250), token); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                var locations = new[] { target, Path.Combine(store.Root, WorkArea, id + ".delete"),
                    Path.Combine(store.Root, WorkArea, id + ".metadata.deleting"),
                    Path.Combine(store.Root, WorkArea, id + ".zip.deleting") };
                var existing = locations.Where(Path.Exists).ToArray();
                throw new IntakeOperationException($"FTP job {jobId}: inspect {string.Join(", ", existing.Length > 0 ? existing : locations)} before retrying.",
                    new(id, jobId, existing.Length > 0 ? existing : locations));
            }
        }
        return new(id, jobId, job.State, !Directory.Exists(target), Directory.Exists(target) ? target : null);
    }

    internal static void RejectIfCleanupStarted(string root, IntakeJob job)
    {
        var name = Path.GetFileName(job.Source);
        if (!name.StartsWith("ftp-", StringComparison.Ordinal) || !Guid.TryParseExact(name[4..], "N", out _)) return;
        var journal = Journal(root, name[4..]);
        if (File.Exists(journal) && ReadJournal(journal).Phase is "delete-intent" or "custody")
            throw new IntakeOperationException("Resume the FTP original cleanup before rejecting this job.");
    }

    internal static async Task RecoverAsync(IntakeStore store, Action<Exception> logFailure, CancellationToken token)
    {
        var work = SafePath.ResolveInsideChecked(store.Root, WorkArea);
        if (!Directory.Exists(work)) return;
        foreach (var path in Directory.EnumerateFiles(work, "*.json"))
        {
            try
            {
                var id = Path.GetFileNameWithoutExtension(path);
                if (Guid.TryParseExact(id, "N", out var guid) && id == guid.ToString("N"))
                    await ReconcileAsync(store, id, token);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            { logFailure(error); }
        }
    }

    private static async Task ReconcileAsync(IntakeStore store, string id, CancellationToken token)
    {
        using var maintenance = DistributionMaintenanceLease.Acquire(store.Root, false, create: false);
        var journal = Journal(store.Root, id);
        var target = Incoming(store.Root, id);
        if (!File.Exists(journal))
        {
            if (FindExact(store, target) is not { State: "pending" or "published" } retryJob ||
                ReadRetryEvidence(store, retryJob.Id) is null) return;
            MaintenanceStorage.PrivateDirectory(SafePath.ResolveInsideChecked(store.Root, WorkArea));
        }
        using var lease = Lock(store.Root, id);
        var record = File.Exists(journal) ? ReadTransfer(store.Root, id) : null;
        if (record?.Phase == "prepared") record = Move(store.Root, record);
        var job = FindExact(store, target);
        if (job is null || job.State is "waiting" or "validating" or "publishing") return;
        var jobId = job.Id;
        using var jobLease = store.LockJob(jobId);
        job = store.Get(jobId);
        if (!IntakeJobs.PathComparer.Equals(job.Source, target))
            throw new InvalidDataException("FTP intake job refers to another source.");
        if (job.State is "failed" or "rejected")
        {
            if (record is null) return;
            if (record.Phase is "delete-intent" or "custody") throw new InvalidDataException("FTP cleanup state changed after deletion intent.");
            SaveRetryEvidence(store, job, record);
            RemoveJournal(journal);
            return;
        }
        if (job.State is not ("pending" or "published") || job.Snapshot is null)
            return;
        if (record is null)
        {
            var retry = ReadRetryEvidence(store, jobId);
            if (retry is null) return;
            if (retry.Id != id) throw new InvalidDataException("FTP retry evidence refers to another upload.");
            record = new(retry.Id, retry.SourceName, retry.PackageFile, retry.ZipHash, retry.MetadataHash,
                retry.DirectoryIdentity, retry.ZipIdentity, retry.MetadataIdentity, retry.ZipBytes, "moved");
        }
        await VerifyDurableSnapshotAsync(job.Snapshot, record, token);
        var quarantine = Quarantine(store.Root, id);
        if (record.Phase == "moved")
        {
            await VerifyAsync(target, record, partial: false, token);
            if (Path.Exists(quarantine)) throw new InvalidDataException("FTP quarantine destination is occupied.");
            if (AuthorityDisk.DirectoryMountId(target) != AuthorityDisk.DirectoryMountId(Path.GetDirectoryName(quarantine)!))
                throw new InvalidDataException("FTP quarantine must be on the same mount.");
            record = record with { Phase = "delete-intent" };
            Write(store.Root, record);
            Boundary.Value?.Invoke("delete-intent", job);
        }
        if (record.Phase == "delete-intent")
        {
            if (Path.Exists(target))
            {
                if (Path.Exists(quarantine)) throw new InvalidDataException("FTP source reappeared during cleanup.");
                await VerifyAsync(target, record, partial: false, token);
                AuthorityDisk.Rename(target, quarantine, directory: true);
                AuthorityDisk.FlushDirectory(Path.GetDirectoryName(target)!);
                AuthorityDisk.FlushDirectory(Path.GetDirectoryName(quarantine)!);
                Boundary.Value?.Invoke("quarantined", job);
            }
            await VerifyAsync(quarantine, record, partial: true, token);
            await DetachOriginalAsync(store.Root, quarantine, id, record.PackageFile, record.ZipIdentity, record.ZipHash, token);
            await DetachOriginalAsync(store.Root, quarantine, id, "release.json", record.MetadataIdentity, record.MetadataHash, token);
            if (Directory.EnumerateFileSystemEntries(quarantine).Any())
                throw new InvalidDataException("Unexpected FTP quarantine contents.");
            record = record with { Phase = "custody" };
            Write(store.Root, record);
            Boundary.Value?.Invoke("custody", job);
        }
        if (Path.Exists(target)) throw new InvalidDataException("FTP source reappeared during cleanup.");
        if (Directory.Exists(quarantine) && (MaintenanceStorage.DirectoryIdentity(quarantine) != record.DirectoryIdentity ||
            Directory.EnumerateFileSystemEntries(quarantine).Any()))
            throw new InvalidDataException("Unexpected FTP quarantine contents.");
        await DeleteDetachedAsync(store.Root, id, record.PackageFile, record.ZipIdentity, record.ZipHash, token);
        await DeleteDetachedAsync(store.Root, id, "release.json", record.MetadataIdentity, record.MetadataHash, token);
        if (Directory.Exists(quarantine))
        {
            Directory.Delete(quarantine, recursive: false);
            AuthorityDisk.FlushDirectory(Path.GetDirectoryName(quarantine)!);
        }

        store.Authority.Commit(snapshot =>
        {
            var jobs = IntakeJobs.Read(snapshot);
            var jobIndex = jobs.Jobs.FindIndex(row => row.Id == jobId);
            if (jobIndex < 0) throw new InvalidDataException("FTP cleanup job disappeared.");
            var key = "ftp-" + id;
            var relative = IntakeJobs.Relative(store.Root, target);
            var existing = jobs.MaintenanceDeletions.SingleOrDefault(entry => entry.Id == key);
            if (existing is not null)
            {
                if (existing.Path != relative || existing.Job != jobId || existing.TreeHash != record.ZipHash)
                    throw new InvalidDataException("FTP deletion ledger conflicts with the confirmed source.");
                return CommitPlan.Audit();
            }
            var now = DateTimeOffset.UtcNow;
            jobs.MaintenanceDeletions.Add(new(key, relative, jobId, record.ZipHash, now));
            jobs.Jobs[jobIndex] = jobs.Jobs[jobIndex] with { FtpRetry = null };
            return jobs.Plan(new AuthorityEvent(now, "ftp-source-deleted", jobId));
        });
        RemoveJournal(journal);
    }

    private static RetryEvidence? ReadRetryEvidence(IntakeStore store, string jobId) =>
        IntakeJobs.Read(store.Authority.ReadSnapshot()).Jobs.Single(row => row.Id == jobId).FtpRetry;

    private static void SaveRetryEvidence(IntakeStore store, IntakeJob job, Transfer record)
    {
        var retry = new RetryEvidence(record.Id, record.SourceName, record.PackageFile, record.ZipHash,
            record.MetadataHash, record.DirectoryIdentity, record.ZipIdentity, record.MetadataIdentity, record.ZipBytes);
        store.Authority.Commit(snapshot =>
        {
            var jobs = IntakeJobs.Read(snapshot);
            var index = jobs.Jobs.FindIndex(row => row.Id == job.Id);
            if (index < 0) throw new InvalidDataException("FTP retry job disappeared.");
            if (jobs.Jobs[index].FtpRetry == retry) return CommitPlan.Audit();
            if (jobs.Jobs[index].FtpRetry is not null) throw new InvalidDataException("FTP retry evidence changed.");
            jobs.Jobs[index] = jobs.Jobs[index] with { FtpRetry = retry };
            return jobs.Plan();
        });
    }

    private static Transfer Move(string root, Transfer record)
    {
        ReleaseSidecar.Segment(record.SourceName);
        var source = SafePath.ResolveInsideChecked(root, Inbox + "/" + record.SourceName);
        var target = Incoming(root, record.Id);
        if (!Path.Exists(target))
        {
            if (!Directory.Exists(source) || MaintenanceStorage.DirectoryIdentity(source) != record.DirectoryIdentity ||
                AuthorityDisk.DirectoryMountId(source) != AuthorityDisk.DirectoryMountId(Path.GetDirectoryName(target)!))
                throw new InvalidDataException("Original FTP folder identity or mount changed.");
            AuthorityDisk.Rename(source, target, directory: true);
        }
        if (MaintenanceStorage.DirectoryIdentity(target) != record.DirectoryIdentity)
            throw new InvalidDataException("FTP intake destination identity changed.");
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(target)!);
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(source)!);
        record = record with { Phase = "moved" };
        Write(root, record);
        return record;
    }

    private static async Task ResumeMoveAsync(string root, Transfer record, CancellationToken token)
    {
        ReleaseSidecar.Segment(record.SourceName);
        var target = Incoming(root, record.Id);
        var original = Path.Exists(target) ? target : SafePath.ResolveInsideChecked(root, Inbox + "/" + record.SourceName);
        await VerifyAsync(original, record, partial: false, token);
        Move(root, record);
    }

    private static async Task VerifyAsync(string directory, Transfer record, bool partial, CancellationToken token)
    {
        if (MaintenanceStorage.DirectoryIdentity(directory) != record.DirectoryIdentity)
            throw new InvalidDataException("FTP folder identity changed.");
        var approved = new Dictionary<string, string>(StringComparer.Ordinal)
        { [record.PackageFile] = record.ZipHash, ["release.json"] = record.MetadataHash };
        var actual = Directory.EnumerateFileSystemEntries(directory).Take(3).ToArray();
        if (actual.Length > 2 || !partial && actual.Length != 2)
            throw new InvalidDataException("FTP folder must contain the approved ZIP and release.json only.");
        foreach (var entry in actual)
        {
            var name = Path.GetFileName(entry);
            var path = SafePath.ResolveInsideChecked(directory, name);
            var identity = name == "release.json" ? record.MetadataIdentity : record.ZipIdentity;
            if (!approved.TryGetValue(name, out var hash))
                throw new InvalidDataException("FTP source changed or contains unapproved files.");
            await VerifyFileAsync(path, identity, hash, token);
        }
    }

    private static async Task VerifyDurableSnapshotAsync(string snapshot, Transfer record, CancellationToken token)
    {
        var sidecar = SafePath.ResolveInsideChecked(snapshot, "release.json");
        await VerifyFileAsync(sidecar, null, record.MetadataHash, token);
        var package = SafePath.ResolveInsideChecked(snapshot, record.PackageFile);
        await using (var input = OpenRegular(package))
        {
            if (input.Length != record.ZipBytes ||
                Convert.ToHexString(await SHA256.HashDataAsync(input, token)).ToLowerInvariant() != record.ZipHash)
                throw new InvalidDataException("The private FTP ZIP differs from the verified original.");
        }
        if (OperatingSystem.IsLinux()) AuthorityDisk.SyncFileSystem(snapshot);
        else
        {
            foreach (var file in new[] { sidecar, package })
            {
                using var handle = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.Read);
                handle.Flush(flushToDisk: true);
            }
        }
    }

    private static string Detached(string root, string id, string name)
    {
        var slot = name == "release.json" ? "metadata" : "zip";
        return SafePath.ResolveInsideChecked(root, WorkArea + "/" + id + "." + slot + ".deleting");
    }

    private static async Task DetachOriginalAsync(string root, string quarantine, string id, string name, string identity,
        string hash, CancellationToken token)
    {
        var original = SafePath.ResolveInsideChecked(quarantine, name);
        var detached = Detached(root, id, name);
        if (Path.Exists(original))
        {
            if (Path.Exists(detached)) throw new InvalidDataException("An FTP original reappeared during cleanup.");
            AuthorityDisk.Rename(original, detached);
            AuthorityDisk.FlushDirectory(quarantine);
            AuthorityDisk.FlushDirectory(Path.GetDirectoryName(detached)!);
        }
        if (!Path.Exists(detached)) throw new InvalidDataException("An approved FTP original disappeared before custody.");
        await VerifyFileAsync(detached, identity, hash, token);
    }

    private static async Task DeleteDetachedAsync(string root, string id, string name, string identity, string hash, CancellationToken token)
    {
        var detached = Detached(root, id, name);
        if (!Path.Exists(detached)) return; // Durable custody proves the file reached this private slot.
        await VerifyFileAsync(detached, identity, hash, token);
        File.Delete(detached);
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(detached)!);
    }

    private static FileStream OpenRegular(string path) => OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(path) : File.OpenRead(path);
    private static async Task VerifyFileAsync(string path, string? identity, string digest, CancellationToken token)
    {
        await using var stream = OpenRegular(path);
        var observed = MaintenanceStorage.RegularFileIdentity(stream);
        if (identity is not null && observed != identity ||
            Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).ToLowerInvariant() != digest)
            throw new InvalidDataException("FTP file identity or digest changed.");
    }
    private static string Incoming(string root, string id) => SafePath.ResolveInsideChecked(root, "incoming/ftp-" + id);
    private static string Quarantine(string root, string id) => SafePath.ResolveInsideChecked(root, WorkArea + "/" + id + ".delete");
    private static string Journal(string root, string id) => SafePath.ResolveInsideChecked(root, WorkArea + "/" + id + ".json");
    private static FileStream Lock(string root, string id) => new(SafePath.ResolveInsideChecked(root, WorkArea + "/" + id + ".lock"),
        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    private static void Write(string root, Transfer record)
    {
        var path = Journal(root, record.Id);
        AuthorityDisk.Write(path, JsonSerializer.SerializeToUtf8Bytes(record, JsonFiles.Options), head: File.Exists(path));
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
    }
    private static Transfer ReadJournal(string path)
    {
        using var stream = AuthorityDisk.OpenReader(path);
        if (stream.Length is < 1 or > 65536) throw new InvalidDataException("Invalid FTP journal size.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return JsonSerializer.Deserialize<Transfer>(bytes, JsonFiles.Options)
            ?? throw new InvalidDataException("FTP journal is empty.");
    }
    private static Transfer ReadTransfer(string root, string id)
    {
        var record = ReadJournal(Journal(root, id));
        if (record.Id != id || record.Phase is not ("prepared" or "moved" or "delete-intent" or "custody"))
            throw new InvalidDataException("Invalid FTP intake journal.");
        return record;
    }
    private static void RemoveJournal(string path)
    {
        File.Delete(path);
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
    }
}
