using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static class ReleaseAccept
{
    internal static async Task<int> RunAsync(DistributionSettings settings, string uploadId, string? reason,
        bool noPromote, TextReader input, TextWriter output, bool interactive, CancellationToken token = default)
    {
        ReleaseSidecar.Segment(uploadId);
        if (!noPromote && (string.IsNullOrWhiteSpace(reason) || reason.Length > 2048 || reason.Any(char.IsControl)))
            throw new ArgumentException("Provide a bounded --reason or select --no-promote.");
        if (!interactive)
        {
            await output.WriteLineAsync("Release acceptance requires an interactive terminal.");
            return 1;
        }
        var store = new IntakeStore(settings);
        var names = new List<string> { uploadId };
        if (Guid.TryParseExact(uploadId, "N", out var guid) && guid.ToString("N") == uploadId)
            names.AddRange(["http-" + uploadId, "ftp-" + uploadId]);
        var paths = names.Select(name => SafePath.ResolveInsideChecked(store.Root, "incoming/" + name)).ToArray();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        IntakeJob job;
        while (true)
        {
            var jobs = paths.Select(path => store.Find(IntakeStore.JobId(path))).OfType<IntakeJob>().ToArray();
            if (jobs.Length > 1) throw new IntakeOperationException("Upload ID refers to more than one job. Specify the exact incoming folder name.");
            if (jobs is [var current] && current.State is not ("waiting" or "validating" or "publishing"))
            {
                job = current;
                break;
            }
            if (jobs.Length == 0 && !paths.Any(Directory.Exists))
                throw new IntakeOperationException("Upload has not been submitted.");
            if (timer.Elapsed > TimeSpan.FromMinutes(30)) throw new IntakeOperationException("Intake still processing. Check list/inspect before retrying.");
            await Task.Delay(TimeSpan.FromSeconds(1), token);
        }
        if (job.State is "failed" or "rejected")
        {
            await output.WriteLineAsync($"Job {job.Id}: {job.State}. Preserved at {job.Source}. Use console 7 or retention plan --jobs {job.Id}.");
            return 1;
        }
        var publisher = new ApprovedPublisher(store);
        PublishedRelease published;
        if (job.State == "pending")
        {
            var bytes = await SidecarPackageValidator.ReadDocumentAsync(
                SafePath.ResolveInsideChecked(job.Snapshot ?? throw new InvalidDataException("Missing private snapshot."), "release.json"), token);
            var metadata = SidecarPackageValidator.Parse(bytes);
            await output.WriteLineAsync($"Pending {metadata.ReleaseId} | entry {HumanText.Safe(metadata.EntryPoint)} | ZIP {metadata.PackageSize} B | job {job.Id}");
            var confirmation = "approve " + metadata.ReleaseId;
            await output.WriteLineAsync("Type " + confirmation);
            if (await input.ReadLineAsync(token) != confirmation) return 1;
            published = await publisher.ApproveConfirmedAsync(job.Id, AuthorityDocuments.Hash(bytes), token);
        }
        else if (job.State == "published")
        {
            published = publisher.FindByJob(job.Id) ?? throw new IntakeOperationException("Published job has no active release.");
        }
        else throw new IntakeOperationException("Job is not awaiting approval.");

        await output.WriteLineAsync("Published " + published.ReleaseId);
        if (noPromote) return 0;
        var release = published.Metadata;
        var selection = new ReleaseSelection(release.ProjectId, release.Environment, release.Channel, release.Platform, release.Version);
        var promotions = new ReleasePromotions(store);
        var snapshot = promotions.Inspect(selection);
        await output.WriteLineAsync($"Current recommendation {snapshot.RecommendedRelease ?? "(none)"} | revision {snapshot.Revision} | reason {HumanText.Safe(reason)}");
        var promote = $"promote {published.ReleaseId} {snapshot.Revision}";
        await output.WriteLineAsync("Type " + promote);
        if (await input.ReadLineAsync(token) != promote)
        {
            await output.WriteLineAsync("Published. Promotion confirmation was not received.");
            return 1;
        }
        var promoted = promotions.Promote(selection, snapshot.Revision, reason!);
        await output.WriteLineAsync($"Recommended {promoted.RecommendedRelease} | revision {promoted.Revision}");
        return 0;
    }
}
