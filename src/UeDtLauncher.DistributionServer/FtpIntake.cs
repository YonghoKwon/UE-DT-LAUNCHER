using System.Security.Cryptography;
using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal sealed record FtpSubmission(string UploadId, string JobId, string State, bool OriginalRemoved, string? PreservedAt);
internal sealed class IntakeOperationException(string message) : InvalidOperationException(message);

internal static class FtpIntake
{
    internal const string Inbox = "ftp-inbox";
    private const string WorkArea = ".ftp-intake";
    private sealed record Transfer(string Id, string SourceName, string PackageFile, string ZipHash,
        string MetadataHash, string DirectoryIdentity, string ZipIdentity, string MetadataIdentity, long ZipBytes, string Phase);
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
        var inbox = SafePath.ResolveInsideChecked(store.Root, Inbox);
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (!IntakeJobs.PathComparer.Equals(Path.GetDirectoryName(source), inbox))
            throw new IntakeOperationException("Select a completed folder immediately under the store's ftp-inbox.");
        var name = Path.GetFileName(source);
        ReleaseSidecar.Segment(name);
        source = SafePath.ResolveInsideChecked(inbox, name);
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
        var record = new Transfer(Guid.NewGuid().ToString("N"), name, release.PackageFile, release.PackageSha256.ToLowerInvariant(),
            Convert.ToHexString(SHA256.HashData(sidecar)).ToLowerInvariant(), MaintenanceStorage.DirectoryIdentity(source),
            zipIdentity, metadataIdentity, release.PackageSize, "prepared");

        // Only move a completed pair. Intake will verify its own private copy again.
        await VerifyAsync(source, record, partial: false, token);
        MaintenanceStorage.PrivateDirectory(SafePath.ResolveInsideChecked(store.Root, WorkArea));
        using (Lock(store.Root, record.Id))
        {
            Write(store.Root, record);
            reserved?.Invoke(Incoming(store.Root, record.Id));
            Move(store.Root, record);
        }
        var target = Incoming(store.Root, record.Id);
        var jobId = IntakeStore.JobId(target);
        var job = store.Find(jobId);
        if (job is null || job.State is "waiting" or "validating")
        {
            try { job = await store.IngestAsync(target, token); }
            catch (IOException) when (Directory.Exists(target)) { job = store.Find(jobId); }
        }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (job is null || job.State is "waiting" or "validating" or "publishing")
        {
            if (timer.Elapsed > TimeSpan.FromMinutes(30)) throw new IntakeOperationException("FTP intake is waiting; check job " + jobId);
            await Task.Delay(TimeSpan.FromSeconds(1), token);
            job = store.Find(jobId);
        }
        Boundary.Value?.Invoke("intake-completed", job);
        for (var attempt = 0; ; attempt++)
        {
            try { await ReconcileAsync(store, record.Id, token); break; }
            catch (IOException) when (attempt < 4 && File.Exists(Journal(store.Root, record.Id)))
            { await Task.Delay(TimeSpan.FromMilliseconds(250), token); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            { throw new IntakeOperationException($"FTP job {jobId}: inspect {target} and {Quarantine(store.Root, record.Id)} before retrying."); }
        }
        return new(record.Id, jobId, job.State, !Directory.Exists(target), Directory.Exists(target) ? target : null);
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
        using var lease = Lock(store.Root, id);
        var journal = Journal(store.Root, id);
        if (!File.Exists(journal)) return;
        var record = ReadJournal(journal);
        if (record.Id != id || record.Phase is not ("prepared" or "moved" or "delete-intent" or "custody"))
            throw new InvalidDataException("Invalid FTP intake journal.");
        var target = Incoming(store.Root, id);
        if (record.Phase == "prepared") record = Move(store.Root, record);
        var jobId = IntakeStore.JobId(target);
        var job = store.Find(jobId);
        if (job is null || job.State is "waiting" or "validating" or "publishing") return;
        using var jobLease = store.LockJob(jobId);
        job = store.Get(jobId);
        if (!IntakeJobs.PathComparer.Equals(job.Source, target))
            throw new InvalidDataException("FTP intake job refers to another source.");
        if (job.State is "failed" or "rejected")
        {
            if (record.Phase is "delete-intent" or "custody") throw new InvalidDataException("FTP cleanup state changed after deletion intent.");
            RemoveJournal(journal);
            return;
        }
        if (job.State is not ("pending" or "published") || job.Snapshot is null)
            return;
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
            return jobs.Plan(new AuthorityEvent(now, "ftp-source-deleted", jobId));
        });
        RemoveJournal(journal);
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
    private static void RemoveJournal(string path)
    {
        File.Delete(path);
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
    }
}
