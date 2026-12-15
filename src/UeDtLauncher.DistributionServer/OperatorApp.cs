using System.Text.Json;
using System.Text.RegularExpressions;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static class OperatorApp
{
    internal static async Task RunAsync(DistributionSettings settings, string[] args)
    {
        using var cancel = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) => { e.Cancel = true; cancel.Cancel(); };
        Console.CancelKeyPress += handler;
        try
        {
            object result = args switch
            {
                ["status"] => Status(settings),
                ["check-sidecar"] => await ReadSidecarAsync(settings.Limits.MaxZipBytes),
                ["intake", var folder, var release, var digest] =>
                    await IntakeAsync(settings, folder, release, Digest(digest), cancel.Token),
                ["intake-job", var folder] => IntakeJobStatus(settings, folder),
                ["approve", var job, var release, var digest] =>
                    await ApproveAsync(settings, job, release, Digest(digest), cancel.Token),
                ["verify", var release] => await VerifyAsync(settings, release, cancel.Token),
                ["grant", var track, var ids, var decision] => await ClientEnrollment.AppTrackPlanAsync(settings, track,
                    ids.Split(','), decision == "preview" ? null : Digest(decision), cancel.Token),
                ["grant-clients"] => await ClientEnrollment.AppTrackClientsAsync(settings),
                ["grant-recovery", var decision] => await ClientEnrollment.ResumeAppTrackAsync(settings,
                    decision == "preview" ? null : Digest(decision), cancel.Token),
                _ => throw new ArgumentException("앱 작업의 인자를 확인하세요.")
            };
            Console.WriteLine(JsonSerializer.Serialize(result, JsonFiles.Options));
        }
        finally { Console.CancelKeyPress -= handler; }
    }

    private static async Task<ReleaseSidecar> ReadSidecarAsync(long zipLimit)
    {
        using var input = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(0, ownsHandle: false), FileAccess.Read);
        var metadata = SidecarPackageValidator.Parse(await EnrollmentInputs.ReadBoundedAsync(input, UploadProtocol.MaxSidecarBytes));
        if (metadata.PackageSize > zipLimit)
            throw new ReleaseMaintenanceException("app-zip-limit", "ZIP이 서버 크기 한도를 넘었습니다.");
        return metadata;
    }

    private static object Status(DistributionSettings settings)
    {
        var store = IntakeStore.OpenExistingReadOnly(settings);
        var snapshot = store.Authority.ReadSnapshot();
        var catalog = store.Catalog.Snapshot(snapshot);
        var jobs = store.List(snapshot);
        var publishedAt = jobs.Where(job => job.State == "published").ToDictionary(job => job.Id, job => job.ProgressUpdatedAt);
        return new
        {
            Releases = catalog.Releases.Select(row => new
            {
                row.ReleaseId, row.JobId, PublishedAt = publishedAt.GetValueOrDefault(row.JobId)
            }),
            Retired = store.Catalog.MetadataIds(snapshot).Except(catalog.Releases.Select(row => row.ReleaseId), StringComparer.Ordinal),
            History = catalog.Events,
            Jobs = jobs.Where(job => job.State is "waiting" or "validating" or "pending" or "publishing"),
        };
    }

    private static async Task<object> IntakeAsync(DistributionSettings settings, string folder, string release,
        string digest, CancellationToken token)
    {
        RequireIntakeFolder(folder);
        var store = new IntakeStore(settings);
        var source = Path.Combine(store.Root, FtpIntake.Inbox, folder);
        return await FtpIntake.SubmitOrResumeAsync(store, source, _ => { }, token,
            new(release, digest), new TerminalProgress("접수"));
    }

    private static object IntakeJobStatus(DistributionSettings settings, string folder)
    {
        RequireIntakeFolder(folder);
        var store = IntakeStore.OpenExistingReadOnly(settings);
        var source = Path.Combine(store.Root, "incoming", "ftp-" + FtpIntake.FolderId(folder));
        var job = store.FindBySources([source]).SingleOrDefault();
        return new { Job = job };
    }

    private static void RequireIntakeFolder(string folder)
    {
        if (!Regex.IsMatch(folder, @"\Ar14-add-[a-f0-9]{32}\z")) throw new ArgumentException("작업 폴더 이름을 확인하세요.");
    }

    private static async Task<object> ApproveAsync(DistributionSettings settings, string job, string release,
        string digest, CancellationToken token)
    {
        var store = new IntakeStore(settings);
        var publisher = new ApprovedPublisher(store, quiet: true);
        var pending = store.Get(job);
        if (pending.State != "published")
        {
            var bytes = await SidecarPackageValidator.ReadDocumentAsync(Path.Combine(
                pending.Snapshot ?? throw new InvalidDataException("접수 사본을 확인하세요."), "release.json"), token);
            if (SidecarPackageValidator.Parse(bytes).ReleaseId != release || AuthorityDocuments.Hash(bytes) != digest)
                throw new InvalidDataException("접수 사본이 승인한 패키지와 다릅니다.");
            await publisher.ApproveConfirmedAsync(job, digest, token, new TerminalProgress("게시"));
        }
        var published = publisher.FindByJob(job);
        if (published?.ReleaseId != release)
            throw new InvalidDataException("게시 기록이 승인한 릴리스와 다릅니다.");
        return await VerifyAsync(settings, release, token, job);
    }

    private static async Task<object> VerifyAsync(DistributionSettings settings, string release, CancellationToken token,
        string? job = null)
    {
        var store = IntakeStore.OpenExistingReadOnly(settings);
        using var lease = DistributionMaintenanceLease.Acquire(store.Root, false, create: false, openExistingLock: true);
        var row = store.Catalog.Find(release) ?? throw new InvalidDataException("현재 게시된 릴리스를 찾을 수 없습니다.");
        if (job is not null && row.JobId != job) throw new InvalidDataException("게시 작업 ID가 바뀌었습니다.");
        var (manifest, _) = await DistributionBackup.ReadVerifiedManifestAsync(row.Directory, row.ReleaseId, row.Metadata, settings, token);
        var files = SafePath.ResolveInsideChecked(row.Directory, "files");
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            var path = SafePath.ResolveInsideChecked(files, ReleaseSidecar.Relative(file.Path));
            if (!File.Exists(path))
                throw new ReleaseMaintenanceException("app-payload-missing", "게시 파일이 없습니다. FTP 원본을 보존하세요 · " + HumanText.Safe(path));
            using var input = OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(path) : File.OpenRead(path);
            if (input.Length != file.Size)
                throw new ReleaseMaintenanceException("app-payload-size", "게시 파일 크기가 다릅니다. FTP 원본을 보존하세요 · " + HumanText.Safe(path));
        }
        return new { row.ReleaseId, row.JobId, row.Metadata.PackageSha256 };
    }

    private static string Digest(string text) => Regex.IsMatch(text, @"\A[a-f0-9]{64}\z")
        ? text : throw new ArgumentException("SHA-256을 확인하세요.");

    private sealed class TerminalProgress(string stage) : IProgress<PackageWorkProgress>
    {
        private (string Phase, decimal? Percent)? last;

        public void Report(PackageWorkProgress value)
        {
            decimal? percent = value.TotalBytes > 0
                ? Math.Min(100, decimal.Floor(100m * value.ProcessedBytes / value.TotalBytes)) : null;
            var current = (value.Phase, percent);
            if (current == last) return;
            last = current;
            var phase = value.Phase switch
            {
                "hash" => "해시",
                "snapshot-copy" => "접수 사본",
                "archive-scan" => "ZIP 목록 검사",
                "extract" => "압축 풀기",
                "awaiting-approval" => "접수 확인",
                "manifest" => "배포 목록",
                "activate" => "반영",
                _ => value.Phase
            };
            Console.Error.WriteLine($"{stage} · {phase}" + (percent is null ? "" : $" · {percent}%"));
        }
    }
}
