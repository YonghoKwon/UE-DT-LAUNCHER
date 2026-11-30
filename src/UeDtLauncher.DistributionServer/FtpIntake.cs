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
        string MetadataHash, string DirectoryIdentity, string Phase);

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
        if (RuntimeIdentities.DirectoryOwner(source) != RuntimeIdentities.Current().Owner)
            throw new IntakeOperationException("FTP folder must belong to the store operator.");
        var income = SafePath.ResolveInsideChecked(store.Root, "incoming");
        if (AuthorityDisk.DirectoryMountId(source) != AuthorityDisk.DirectoryMountId(income))
            throw new IntakeOperationException("FTP inbox and incoming must be on the same filesystem.");

        var sidecarPath = SafePath.ResolveInsideChecked(source, "release.json");
        byte[] sidecar;
        await using (var input = OpenRegular(sidecarPath))
            sidecar = await EnrollmentInputs.ReadBoundedAsync(input, UploadProtocol.MaxSidecarBytes);
        var release = SidecarPackageValidator.Parse(sidecar);
        if (ReleaseSidecar.Relative(release.PackageFile) != release.PackageFile)
            throw new InvalidDataException("Invalid FTP package filename.");
        var record = new Transfer(Guid.NewGuid().ToString("N"), name, release.PackageFile, release.PackageSha256.ToLowerInvariant(),
            Convert.ToHexString(SHA256.HashData(sidecar)).ToLowerInvariant(), MaintenanceStorage.DirectoryIdentity(source), "prepared");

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
        for (var attempt = 0; ; attempt++)
        {
            try { await ReconcileAsync(store, record.Id, token); break; }
            catch (IOException) when (attempt < 4 && File.Exists(Journal(store.Root, record.Id)))
            { await Task.Delay(TimeSpan.FromMilliseconds(250), token); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            { throw new IntakeOperationException($"FTP job {jobId}: original or journal preserved at {target}. Inspect before retrying."); }
        }
        return new(record.Id, jobId, job.State, !Directory.Exists(target), Directory.Exists(target) ? target : null);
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
        var record = await JsonFiles.ReadAsync<Transfer>(journal, token);
        if (record.Id != id || record.Phase is not ("prepared" or "moved" or "delete-intent"))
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
            if (record.Phase == "delete-intent") throw new InvalidDataException("FTP cleanup state changed after deletion intent.");
            RemoveJournal(journal);
            return;
        }
        if (job.State is not ("pending" or "published") || job.Snapshot is null)
            return;
        var snapshotSidecar = SafePath.ResolveInsideChecked(job.Snapshot, "release.json");
        if (await HashRegularAsync(snapshotSidecar, token) != record.MetadataHash)
            throw new InvalidDataException("The validated FTP snapshot has a different sidecar.");
        if (Directory.Exists(target))
        {
            await VerifyAsync(target, record, partial: record.Phase == "delete-intent", token);
            if (record.Phase != "delete-intent")
            {
                record = record with { Phase = "delete-intent" };
                Write(store.Root, record);
            }
            File.Delete(SafePath.ResolveInsideChecked(target, record.PackageFile));
            File.Delete(SafePath.ResolveInsideChecked(target, "release.json"));
            Directory.Delete(target, recursive: false);
            AuthorityDisk.FlushDirectory(Path.GetDirectoryName(target)!);
        }
        else if (record.Phase != "delete-intent" || Path.Exists(target))
            throw new InvalidDataException("FTP source disappeared without a durable deletion intent.");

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
            if (!approved.TryGetValue(name, out var hash) || await HashRegularAsync(path, token) != hash)
                throw new InvalidDataException("FTP source changed or contains unapproved files.");
        }
    }

    private static FileStream OpenRegular(string path) => OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(path) : File.OpenRead(path);
    private static async Task<string> HashRegularAsync(string path, CancellationToken token)
    {
        await using var stream = OpenRegular(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).ToLowerInvariant();
    }
    private static string Incoming(string root, string id) => SafePath.ResolveInsideChecked(root, "incoming/ftp-" + id);
    private static string Journal(string root, string id) => SafePath.ResolveInsideChecked(root, WorkArea + "/" + id + ".json");
    private static FileStream Lock(string root, string id) => new(SafePath.ResolveInsideChecked(root, WorkArea + "/" + id + ".lock"),
        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    private static void Write(string root, Transfer record)
    {
        var path = Journal(root, record.Id);
        AuthorityDisk.Write(path, JsonSerializer.SerializeToUtf8Bytes(record, JsonFiles.Options), head: File.Exists(path));
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
    }
    private static void RemoveJournal(string path)
    {
        File.Delete(path);
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
    }
}
