using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static partial class ReleaseRetention
{
    private sealed record Cursor(string Fingerprint, int Candidate, int Entry, bool DeleteIntent, bool Completed = false);

    internal static async Task<object> ApplyAsync(DistributionSettings settings, string action, ReleaseRetentionPlan plan, bool confirm,
        Action<string>? notice = null, Func<DistributionSettings>? refreshSettings = null)
    {
        if (!confirm) throw new ArgumentException("Release maintenance apply requires --confirm.");
        var root = Root(settings);
        ValidatePlan(root, action, plan);
        using var maintenance = Offline(root);
        // Policy saves hold a shared maintenance lease through config publication.
        if (refreshSettings is not null) settings = refreshSettings();
        using var authentication = ExistingAuthenticationLease(root);
        var journal = SafePath.ResolveInsideChecked(root, JournalName);
        var validated = false;
        if (Pending(root))
        {
            if (ReadPlan(journal).Fingerprint != plan.Fingerprint)
                throw new InvalidOperationException("A different release maintenance plan is interrupted.");
        }
        else
        {
            var snapshot = AuthorityStore.InspectExisting(root);
            if (IsCommitted(root, snapshot, plan)) return new { Applied = false, Completed = true, plan.PlanId };
            await ValidateCurrentPlanAsync(settings, snapshot, plan);
            if (plan.Candidates.Count == 0) return new { Applied = false, Completed = true, plan.PlanId };
            VerifyMounts(root, plan);
            VerifyDestinations(root, plan);
            ClearCompletedCursor(root, snapshot);
            if (plan.CatalogSchema == AuthorityDocuments.Schema) notice?.Invoke(FirstArchiveWarning);
            AuthorityDisk.Write(journal, EncodePlan(plan));
            validated = true;
            Boundary.Value?.Invoke("journal-written");
        }
        await CompleteAsync(settings, maintenance, plan, validated);
        return new { Applied = true, Completed = true, plan.PlanId, Count = plan.Candidates.Count };
    }

    internal static async Task RecoverAsync(DistributionSettings settings)
    {
        var root = Root(settings);
        if (!Pending(root)) return;
        using var maintenance = Offline(root);
        if (!Pending(root)) return;
        using var authentication = ExistingAuthenticationLease(root);
        var plan = ReadPlan(SafePath.ResolveInsideChecked(root, JournalName));
        ValidatePlan(root, plan.Action, plan);
        await CompleteAsync(settings, maintenance, plan, validated: false);
    }

    private static DistributionMaintenanceLease Offline(string root)
    {
        _ = AuthorityStore.InspectExisting(root, validateHistory: false);
        DistributionMaintenanceLease lease;
        try { lease = DistributionMaintenanceLease.Acquire(root, exclusive: true, create: false); }
        catch (IOException error) { throw new ReleaseMaintenanceException("release-maintenance-lock", StopService, error); }
        try
        {
            if (!Path.Exists(SafePath.ResolveInsideChecked(root, "restore-staged.json"))) return lease;
            throw new ReleaseMaintenanceException("release-staged-root", "Release maintenance cannot run against a staged restore.");
        }
        catch { lease.Dispose(); throw; }
    }

    private static AuthenticationProcessLease? ExistingAuthenticationLease(string root)
    {
        if (!Path.Exists(SafePath.ResolveInsideChecked(root, ".http-auth.lock"))) return null;
        try { return new AuthenticationProcessLease(root); }
        catch (IOException error) { throw new ReleaseMaintenanceException("release-maintenance-lock", StopService, error); }
    }

    private static void ValidatePlan(string root, string action, ReleaseRetentionPlan plan)
    {
        if (plan.SchemaVersion != 1 || plan.PlanId == Guid.Empty || plan.Action != action ||
            !IntakeJobs.PathComparer.Equals(root, plan.Root) || plan.Candidates is null ||
            plan.Fingerprint != Hash(plan with { Fingerprint = "" }))
            throw new InvalidDataException("Release maintenance plan is invalid.");
    }

    private static async Task ValidateCurrentPlanAsync(DistributionSettings settings, AuthoritySnapshot snapshot, ReleaseRetentionPlan plan)
    {
        if (snapshot.Head.HeadSha256 != plan.Head)
            throw new InvalidOperationException("Authority HEAD changed after preview. Create a new plan.");
        if (plan.CreatedAt > Now)
            throw new InvalidOperationException("The plan creation time is ahead of the server clock. Create a new plan.");
        var fresh = await BuildAsync(settings, snapshot, plan.Action, plan.Selection, plan.CreatedAt, plan.PlanId);
        if (fresh.Fingerprint != plan.Fingerprint)
            throw new InvalidOperationException("Release protection, policy or file inventory changed after preview. Create a new plan.");
    }

    private static bool IsCommitted(string root, AuthoritySnapshot snapshot, ReleaseRetentionPlan plan)
    {
        if (plan.Candidates.Count == 0 || snapshot.Head.HeadSha256 == plan.Head) return false;
        var rows = new CatalogAuthority(snapshot.Store, root).Retired(snapshot)
            .Where(row => row.Fingerprint == plan.Fingerprint && (row.PurgedAt is not null) == (plan.Action == "purge"))
            .Select(row => row.Release.ReleaseId).ToHashSet(StringComparer.Ordinal);
        return rows.SetEquals(plan.Candidates.Select(candidate => candidate.ReleaseId));
    }

    private static async Task CompleteAsync(DistributionSettings settings, DistributionMaintenanceLease maintenance,
        ReleaseRetentionPlan plan, bool validated)
    {
        var root = Root(settings);
        var snapshot = AuthorityStore.InspectExisting(root);
        if (!validated) VerifyMounts(root, plan);
        if (!IsCommitted(root, snapshot, plan))
        {
            if (!validated)
            {
                await ValidateCurrentPlanAsync(settings, snapshot, plan);
                VerifyDestinations(root, plan);
            }
            var catalog = new CatalogAuthority(snapshot.Store, root);
            var result = snapshot.Store.CommitOffline(maintenance, current =>
            {
                if (current.Head.HeadSha256 != plan.Head)
                    throw new InvalidOperationException("Authority HEAD changed after preview. Create a new plan.");
                return catalog.Retire(current, plan, Now);
            });
            if (result.MaintenanceError is { } error) throw error;
            Boundary.Value?.Invoke("head-committed");
        }
        AuthorityDisk.FlushDirectory(snapshot.Store.DirectoryPath);

        var purge = plan.Action == "purge";
        var cursorPath = SafePath.ResolveInsideChecked(root, CursorName);
        var cursor = Path.Exists(cursorPath) ? ReadBounded<Cursor>(cursorPath, 4096) : new Cursor(plan.Fingerprint, 0, 0, false);
        if (cursor.Fingerprint != plan.Fingerprint || cursor.Candidate < 0 || cursor.Candidate > plan.Candidates.Count ||
            cursor.Entry < 0 || (!purge && (cursor.Entry != 0 || cursor.DeleteIntent)) ||
            (cursor.Candidate == plan.Candidates.Count && (cursor.Entry != 0 || cursor.DeleteIntent)) ||
            (cursor.Completed && cursor.Candidate != plan.Candidates.Count))
            throw new InvalidDataException("Release maintenance cursor is invalid.");

        // Recovery must check the completed prefix before trusting a resumed or terminal cursor.
        foreach (var completed in plan.Candidates.Take(cursor.Candidate))
        {
            var (source, destination) = Locations(root, plan, completed);
            if (Path.Exists(source) || (purge && Path.Exists(destination)))
                throw new InvalidDataException("A completed release maintenance path was recreated. Preserve the journal for review.");
            if (!purge) await VerifyInventoryAsync(destination, completed);
        }

        void Checkpoint(Cursor value)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(value, JsonFiles.Options);
            AuthorityDisk.Write(cursorPath, bytes, head: File.Exists(cursorPath));
            AuthorityDisk.FlushDirectory(root);
            cursor = value;
        }

        for (; cursor.Candidate < plan.Candidates.Count; Checkpoint(new(plan.Fingerprint, cursor.Candidate + 1, 0, false)))
        {
            var candidate = plan.Candidates[cursor.Candidate];
            var (source, destination) = Locations(root, plan, candidate);
            var entries = candidate.Files.Count + candidate.Directories.Count;
            if (cursor.Entry > entries || (cursor.Entry == entries && cursor.DeleteIntent))
                throw new InvalidDataException("Release maintenance cursor exceeds its inventory.");
            if (cursor.Entry == 0 && !cursor.DeleteIntent)
            {
                if (Directory.Exists(source))
                {
                    if (Path.Exists(destination)) throw new InvalidDataException("Release maintenance destination is occupied.");
                    await VerifyInventoryAsync(source, candidate);
                    EnsureDestinationParents(root, destination);
                    AuthorityDisk.Rename(source, destination, directory: true);
                    Boundary.Value?.Invoke("directory-moved");
                }
                await VerifyInventoryAsync(destination, candidate);
                AuthorityDisk.FlushDirectory(Path.GetDirectoryName(source)!);
                AuthorityDisk.FlushDirectory(Path.GetDirectoryName(destination)!);
            }
            if (Path.Exists(source)) throw new InvalidDataException("Retired release source was recreated.");
            if (purge)
            {
                var approved = candidate.Files.Select(file => (file.Path, File: (BackupFile?)file, Directory: (RetentionDirectory?)null))
                    .Concat(candidate.Directories.OrderByDescending(directory => directory.Path == "." ? 0 : directory.Path.Length)
                        .Select(directory => (directory.Path, File: (BackupFile?)null, Directory: (RetentionDirectory?)directory))).ToArray();
                await VerifyRemainderAsync(destination, candidate.ReleaseId, approved, cursor);
                while (cursor.Entry < approved.Length)
                {
                    var item = approved[cursor.Entry];
                    var path = item.Path == "." ? destination : SafePath.ResolveInsideChecked(destination, item.Path);
                    if (!cursor.DeleteIntent)
                    {
                        Checkpoint(cursor with { DeleteIntent = true });
                        Boundary.Value?.Invoke("delete-intent");
                    }
                    if (Path.Exists(path))
                    {
                        if (item.File is { } file)
                        {
                            await VerifyFileAsync(path, file);
                            File.Delete(path);
                        }
                        else
                        {
                            if (MaintenanceStorage.DirectoryIdentity(path) != item.Directory!.Identity)
                                throw new InvalidDataException("Purge directory identity changed.");
                            Directory.Delete(path, recursive: false);
                        }
                        Boundary.Value?.Invoke("entry-deleted");
                    }
                    AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
                    Checkpoint(cursor with { Entry = cursor.Entry + 1, DeleteIntent = false });
                }
            }
        }

        // Keep the terminal cursor until the journal is durably removed. The next plan clears any orphan.
        Checkpoint(cursor with { Completed = true });
        File.Delete(SafePath.ResolveInsideChecked(root, JournalName));
        AuthorityDisk.FlushDirectory(root);
        File.Delete(cursorPath);
        AuthorityDisk.FlushDirectory(root);
    }

    private static void VerifyDestinations(string root, ReleaseRetentionPlan plan)
    {
        foreach (var candidate in plan.Candidates)
        {
            var (_, destination) = Locations(root, plan, candidate);
            if (Path.Exists(destination)) throw new InvalidDataException("Release maintenance destination is occupied.");
        }
    }

    private static void ClearCompletedCursor(string root, AuthoritySnapshot snapshot)
    {
        var path = SafePath.ResolveInsideChecked(root, CursorName);
        if (!Path.Exists(path)) return;
        var cursor = ReadBounded<Cursor>(path, 4096);
        var count = new CatalogAuthority(snapshot.Store, root).Retired(snapshot).Count(row => row.Fingerprint == cursor.Fingerprint);
        if (!cursor.Completed || cursor.Entry != 0 || cursor.DeleteIntent || count == 0 || count != cursor.Candidate)
            throw new InvalidDataException("A release maintenance cursor without a journal needs review.");
        File.Delete(path);
        AuthorityDisk.FlushDirectory(root);
    }

    private static (string Source, string Destination) Locations(string root, ReleaseRetentionPlan plan, ReleaseRetentionCandidate candidate)
    {
        var archive = ArchiveArea + "/" + candidate.ReleaseId;
        var purge = plan.Action == "purge";
        return (SafePath.ResolveInsideChecked(root, purge ? archive : "releases/" + candidate.ReleaseId),
            SafePath.ResolveInsideChecked(root, purge ? QuarantineArea + "/" + plan.PlanId.ToString("N") + "/" + candidate.ReleaseId : archive));
    }

    private static void VerifyMounts(string root, ReleaseRetentionPlan plan)
    {
        var mount = AuthorityDisk.DirectoryMountId(root);
        foreach (var candidate in plan.Candidates)
        {
            var (source, destination) = Locations(root, plan, candidate);
            foreach (var path in new[] { source, destination })
            {
                var directory = root;
                foreach (var component in Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar))
                {
                    directory = Path.Combine(directory, component);
                    CheckExistingDirectory(directory, mount);
                }
                foreach (var entry in candidate.Directories)
                {
                    if (entry.Path != ".") CheckExistingDirectory(SafePath.ResolveInsideChecked(path, entry.Path), mount);
                }
            }
        }
    }

    private static void CheckExistingDirectory(string directory, string? mount)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(directory); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return; }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new InvalidDataException("A release maintenance directory is occupied by a file or link.");
        if (AuthorityDisk.DirectoryMountId(directory) != mount)
            throw new IOException("Published, archive and quarantine directories must share the store mount.");
    }

    private static void EnsureDestinationParents(string root, string destination)
    {
        var parent = Path.GetDirectoryName(destination)!;
        var missing = new Stack<string>();
        while (!Directory.Exists(parent))
        {
            missing.Push(parent);
            parent = Path.GetDirectoryName(parent)!;
        }
        while (missing.TryPop(out var path))
        {
            _ = SafePath.ResolveInsideChecked(root, Path.GetRelativePath(root, path));
            AuthorityDisk.ReserveInitializationDirectory(path);
            AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
        }
    }

    private static async Task<ReleaseRetentionCandidate> InventoryAsync(string id, string path)
    {
        var files = new List<BackupFile>();
        foreach (var file in DistributionBackup.Files(path))
            files.Add(new(Path.GetRelativePath(path, file).Replace('\\', '/'), new FileInfo(file).Length, await Hashing.Sha256FileAsync(file)));
        return new(id, files, RetentionMaintenance.Directories(path));
    }

    private static async Task VerifyInventoryAsync(string path, ReleaseRetentionCandidate candidate)
    {
        if (!Directory.Exists(path) || Hash(await InventoryAsync(candidate.ReleaseId, path)) != Hash(candidate))
            throw new InvalidDataException("Release directory no longer matches the approved inventory.");
    }

    private static async Task VerifyRemainderAsync(string root, string id,
        (string Path, BackupFile? File, RetentionDirectory? Directory)[] entries, Cursor cursor)
    {
        var remaining = entries.Skip(cursor.Entry).ToArray();
        var intent = remaining.FirstOrDefault().Path;
        var actual = Directory.Exists(root) ? await InventoryAsync(id, root) : new(id, [], []);
        var approvedFiles = remaining.Select(item => item.File).OfType<BackupFile>();
        var approvedDirectories = remaining.Select(item => item.Directory).OfType<RetentionDirectory>();
        bool Matches<T>(IEnumerable<T> expected, IEnumerable<T> observed, Func<T, string> path)
        {
            var observedSet = observed.ToHashSet();
            return expected.ToHashSet().SetEquals(observedSet) ||
                cursor.DeleteIntent && expected.Where(item => path(item) != intent).ToHashSet().SetEquals(observedSet);
        }
        if (!Matches(approvedFiles, actual.Files, file => file.Path) ||
            !Matches(approvedDirectories, actual.Directories, directory => directory.Path))
            throw new InvalidDataException("Quarantine has changed or an unapproved entry remains. Release maintenance stays fenced.");
    }

    private static async Task VerifyFileAsync(string path, BackupFile file)
    {
        if (new FileInfo(path).Length != file.Bytes || !await Hashing.Sha256MatchesAsync(path, file.Sha256))
            throw new InvalidDataException("Approved release file has changed.");
    }
}
