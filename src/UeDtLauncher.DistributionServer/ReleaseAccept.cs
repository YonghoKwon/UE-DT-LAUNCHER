using System.Security.Cryptography;
using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static partial class ReleaseAccept
{
    internal static async Task<int> RunAsync(DistributionSettings settings, string uploadId, string? reason,
        bool noPromote, TextReader input, TextWriter output, bool interactive, CancellationToken token = default,
        bool exactIncoming = false, OperationsConsolePrompt? guided = null)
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
        if (!exactIncoming && Guid.TryParseExact(uploadId, "N", out var guid) && guid.ToString("N") == uploadId)
            names.AddRange(["http-" + uploadId, "ftp-" + uploadId]);
        var paths = names.Select(name => SafePath.ResolveInsideChecked(store.Root, "incoming/" + name)).ToArray();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        IntakeJob job;
        while (true)
        {
            var jobs = store.FindBySources(paths);
            var choices = paths.Where(path => Directory.Exists(path) ||
                jobs.Any(job => IntakeJobs.PathComparer.Equals(job.Source, path))).ToArray();
            if (choices.Length > 1)
            {
                output.WriteLine("동일한 ID에 여러 접수가 있습니다. 작업을 명시적으로 선택하세요.");
                foreach (var path in choices)
                {
                    var name = Path.GetFileName(path);
                    var match = jobs.SingleOrDefault(job => IntakeJobs.PathComparer.Equals(job.Source, path));
                    var kind = name == "ftp-" + uploadId ? "FTP" : name == "http-" + uploadId ? "HTTP" : "수동";
                    var selector = kind == "FTP" ? $"--ftp-upload-id {uploadId} / ftp-id {uploadId}"
                        : $"--incoming-name {name} / incoming {name}";
                    output.WriteLine($"{kind} | {name} | {match?.Id ?? "작업 ID 대기"} | {selector}");
                }
                Next(output, "원하는 접수 종류의 선택자로 다시 여세요.");
                return 1;
            }
            if (jobs.Count > 1) throw new IntakeOperationException("The same incoming source is recorded by multiple jobs.");
            if (jobs is [var current] && current.State is not ("waiting" or "validating" or "publishing"))
            {
                job = current;
                break;
            }
            if (guided is not null && jobs is [{ State: "publishing" } interrupted] &&
                ReadUnownedPublication(store, interrupted.Id) is { } resumable)
            {
                job = resumable;
                break;
            }
            if (jobs.Count == 0 && !paths.Any(Directory.Exists))
                throw new IntakeOperationException("Upload has not been submitted.");
            if (timer.Elapsed > TimeSpan.FromMinutes(30)) throw new IntakeOperationException("Intake still processing. Check list/inspect before retrying.");
            await Task.Delay(TimeSpan.FromSeconds(1), token);
        }
        return await ConfirmAsync(store, job, reason, noPromote, input, output, ftpId: null, token, guided);
    }

    private static IntakeJob? ReadUnownedPublication(IntakeStore store, string id)
    {
        using var maintenance = DistributionMaintenanceLease.Acquire(store.Root, false, create: false);
        IDisposable lease;
        try { lease = store.LockJob(id); }
        catch (IOException) { return null; }
        using (lease)
        {
            var current = store.Get(id);
            return current.State is "publishing" or "published" ? current : null;
        }
    }

    internal static async Task<int> RunFtpAsync(DistributionSettings settings, string? source, string? uploadId,
        string? reason, bool noPromote, TextReader input, TextWriter output, bool interactive, CancellationToken token = default,
        OperationsConsolePrompt? guided = null, SiteIntakeApproval? siteApproval = null, bool checkPublished = false)
    {
        if ((!interactive && siteApproval is null) || (source is null) == (uploadId is null) ||
            (siteApproval is not null && (!noPromote || guided is not null)) ||
            !noPromote && (string.IsNullOrWhiteSpace(reason) || reason.Length > 2048 || reason.Any(char.IsControl)))
        {
            if (!interactive) output.WriteLine("FTP 승인·승격에는 대화형 터미널이 필요합니다.");
            else output.WriteLine("FTP 폴더 또는 업로드 ID 하나와 승격 사유를 선택하세요.");
            Next(output, "서버 터미널에서 --reason 또는 --no-promote를 지정해 다시 실행하세요.");
            return 1;
        }
        string? selected = uploadId;
        try
        {
            var store = checkPublished ? IntakeStore.OpenExistingReadOnly(settings) : new IntakeStore(settings);
            if (siteApproval is not null &&
                store.Catalog.FindApprovedSiteRelease(siteApproval.ReleaseId, siteApproval.SidecarSha256) is { } existing)
            {
                output.WriteLine("게시 완료: " + existing.ReleaseId);
                return 0;
            }
            if (checkPublished) return 3;
            output.WriteLine("FTP 접수 상태를 확인합니다.");
            Next(output, "접수 결과가 표시될 때까지 기다리세요.");
            var submission = source is not null
                ? await FtpIntake.SubmitOrResumeAsync(store, source, id =>
                {
                    selected = id;
                    output.WriteLine($"FTP 업로드 ID: {id}");
                    Next(output, "연결이 끊기면 같은 폴더 또는 이 업로드 ID로 다시 실행하세요.");
                    output.Flush();
                }, token, siteApproval)
                : await FtpIntake.ResumeAsync(store, uploadId!, token);
            var job = store.Get(submission.JobId);
            if (!IntakeJobs.PathComparer.Equals(job.Source, SafePath.ResolveInsideChecked(store.Root, "incoming/ftp-" + submission.UploadId)))
                throw new InvalidDataException("FTP intake job refers to another source.");
            output.WriteLine($"FTP 업로드 ID: {submission.UploadId} | 작업 ID: {job.Id} | {FtpState(job.State)}");
            if (submission.PreservedAt is { } preserved)
                output.WriteLine("원본 보존 위치: " + OperatorPath(preserved));
            if (job.State == "pending" && !submission.OriginalRemoved)
            {
                Next(output, "원본 정리 상태를 확인한 뒤 같은 폴더 또는 업로드 ID로 다시 실행하세요.");
                return 1;
            }
            return await ConfirmAsync(store, job, reason, noPromote, input, output, submission.UploadId, token, guided, siteApproval);
        }
        catch (FtpSelectionException error)
        {
            output.WriteLine(error.Message);
            Next(output, "기존 작업은 표시된 FTP 업로드 ID로 열고, 새 반입에는 고유한 폴더 이름을 사용하세요.");
            return 1;
        }
        catch (IntakeOperationException error) when (error.Cleanup is { } cleanup)
        {
            output.WriteLine($"FTP 원본 정리 실패 | 업로드 ID: {cleanup.UploadId} | 작업 ID: {cleanup.JobId}");
            foreach (var path in cleanup.Locations) output.WriteLine("원본 및 정리 자료 확인 위치: " + OperatorPath(path));
            Next(output, "콘솔 2번에서 작업 상태와 비공개 검증 사본을 확인하고, 표시된 위치와 보존된 정리 기록을 점검하세요.");
            return 1;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException or JsonException or CryptographicException or FormatException)
        {
            CliErrors.Write(output, error, server: true);
            Next(output, selected is null
                ? "서버의 FTP 반입 폴더와 ZIP·release.json을 확인한 뒤 다시 실행하세요."
                : "같은 폴더 또는 업로드 ID로 다시 실행해 현재 상태를 확인하세요.");
            return 1;
        }
    }

    private static async Task<int> ConfirmAsync(IntakeStore store, IntakeJob job, string? reason, bool noPromote,
        TextReader input, TextWriter output, string? ftpId, CancellationToken token, OperationsConsolePrompt? guided,
        SiteIntakeApproval? siteApproval = null)
    {
        var ftp = ftpId is not null;
        if (job.State is "failed" or "rejected")
        {
            if (ftp) Next(output, "콘솔 2번에서 작업을 확인하고 원본이 필요 없으면 콘솔 7번에서 정리 계획을 검토하세요.");
            else output.WriteLine($"Job {job.Id}: {job.State}. Preserved at {job.Source}. Use console 7 or retention plan --jobs {job.Id}.");
            return 1;
        }
        if (guided is not null)
            return await ConfirmGuidedAsync(store, job, reason, noPromote, output, guided, token);

        var publisher = new ApprovedPublisher(store);
        PublishedRelease published;
        if (job.State == "pending" || ftp && job.State == "publishing")
        {
            var directory = job.Snapshot ?? throw new InvalidDataException("Missing private snapshot.");
            var bytes = await SidecarPackageValidator.ReadDocumentAsync(
                SafePath.ResolveInsideChecked(directory, "release.json"), token);
            var metadata = SidecarPackageValidator.Parse(bytes);
            var metadataDigest = AuthorityDocuments.Hash(bytes);
            if (siteApproval is not null &&
                (metadata.ReleaseId != siteApproval.ReleaseId || metadataDigest != siteApproval.SidecarSha256))
                throw new InvalidDataException("접수 자료가 승인한 런처와 다릅니다.");
            var payload = SafePath.ResolveInsideChecked(directory,
                metadata.PayloadRoot == "." ? "payload" : "payload/" + ReleaseSidecar.Relative(metadata.PayloadRoot));
            var count = 0;
            long size = 0;
            foreach (var file in DistributionBackup.Files(payload))
            {
                token.ThrowIfCancellationRequested();
                count++;
                size = checked(size + new FileInfo(file).Length);
            }
            output.WriteLine("게시 대상");
            Summary(output, metadata, count, size);
            var prompt = new OperationsConsolePrompt(input, output);
            if (siteApproval is null &&
                !await prompt.ConfirmAsync("게시 승인", metadata.ReleaseId, "선택한 버전을 게시합니다.", token))
            {
                if (ftp)
                {
                    output.WriteLine("게시 확인이 취소되었습니다.");
                    Next(output, "같은 폴더 또는 업로드 ID로 다시 실행해 게시 여부를 확인할 수 있습니다.");
                }
                return 1;
            }
            published = siteApproval is null
                ? await publisher.ApproveConfirmedAsync(job.Id, metadataDigest, token)
                : await publisher.ApproveConfirmedAsync(job, metadataDigest, token);
        }
        else if (job.State == "published")
        {
            published = publisher.FindByJob(job.Id) ?? throw new IntakeOperationException("Published job has no active release.");
            if (siteApproval is not null &&
                store.Catalog.FindApprovedSiteRelease(siteApproval.ReleaseId, siteApproval.SidecarSha256)?.JobId != job.Id)
                throw new InvalidDataException("게시 작업이 승인한 런처와 다릅니다.");
        }
        else throw new IntakeOperationException("Job is not awaiting approval.");

        output.WriteLine((ftp ? "게시 완료: " : "Published ") + published.ReleaseId);
        if (noPromote)
        {
            if (ftp) Next(output, $"정확한 버전을 검증한 뒤 --ftp-upload-id {ftpId}로 다시 실행해 승격하세요.");
            return 0;
        }
        var release = published.Metadata;
        var selection = new ReleaseSelection(release.ProjectId, release.Environment, release.Channel, release.Platform, release.Version);
        var promotions = new ReleasePromotions(store);
        var snapshot = promotions.Inspect(selection);
        var promote = ftp ? $"승격 {published.ReleaseId}" : $"promote {published.ReleaseId} {snapshot.Revision}";
        string? displayedManifestDigest = null;
        if (ftp)
        {
            output.WriteLine($"현재 권장판: {snapshot.RecommendedRelease ?? "없음"} | 리비전: {snapshot.Revision}");
            if (snapshot.History.Any(item => item.ReleaseId == published.ReleaseId))
            {
                output.WriteLine(snapshot.RecommendedRelease == published.ReleaseId ? "이미 현재 권장판입니다." : "이 배포의 승격 이력이 있습니다.");
                Next(output, "현재 권장판을 확인하세요. 이전 버전으로 돌아갈 때는 콘솔 6번에서 별도로 확인하세요.");
                return 0;
            }
            var (manifest, digest) = await DistributionBackup.ReadVerifiedManifestAsync(
                published.Directory, published.ReleaseId, release, store.Settings, token);
            displayedManifestDigest = digest;
            output.WriteLine("승격 대상");
            Summary(output, release, manifest.Files.Count, manifest.Files.Sum(file => file.Size));
            output.WriteLine("승격 사유: " + HumanText.Safe(reason));
            Next(output, $"권장판으로 지정하려면 '{promote}'을 입력하세요. 빈 줄은 취소합니다.");
        }
        else
        {
            output.WriteLine($"Current recommendation {snapshot.RecommendedRelease ?? "(none)"} | revision {snapshot.Revision} | reason {HumanText.Safe(reason)}");
            output.WriteLine("Type " + promote);
        }
        var accepted = await input.ReadLineAsync(token) == promote;
        if (!accepted)
        {
            if (ftp) Next(output, "게시되었습니다. 승격하려면 같은 폴더 또는 업로드 ID로 다시 실행하세요.");
            else output.WriteLine("Published. Promotion confirmation was not received.");
            return 1;
        }
        token.ThrowIfCancellationRequested();
        using var maintenance = ftp ? DistributionMaintenanceLease.Acquire(store.Root, false, create: false) : null;
        if (displayedManifestDigest is not null)
        {
            var current = publisher.FindByJob(job.Id);
            if (current is null || current.ReleaseId != published.ReleaseId)
                throw new InvalidDataException("The published release changed after confirmation.");
            var (_, currentDigest) = await DistributionBackup.ReadVerifiedManifestAsync(
                current.Directory, current.ReleaseId, current.Metadata, store.Settings, token);
            if (currentDigest != displayedManifestDigest)
                throw new InvalidDataException("The signed publication manifest changed after confirmation.");
        }
        token.ThrowIfCancellationRequested();
        var promoted = promotions.Promote(selection, snapshot.Revision, reason!);
        if (ftp)
        {
            output.WriteLine($"승격 완료: {promoted.RecommendedRelease} | 리비전: {promoted.Revision}");
            Next(output, "대상 트랙에서 권장판을 확인하세요.");
        }
        else output.WriteLine($"Recommended {promoted.RecommendedRelease} | revision {promoted.Revision}");
        return 0;
    }

    private static void Summary(TextWriter output, ReleaseSidecar release, int count, long size)
    {
        var build = release.Build switch
        {
            "shipping" => "Shipping",
            "development" => "Development",
            _ => null
        };
        output.WriteLine($"프로젝트: {release.ProjectId} | 버전: {release.Version} | 환경: {release.Environment} | 채널: {release.Channel} | 플랫폼: {release.Platform}");
        output.WriteLine($"파일: {count}개 | 펼친 크기: {size} B | ZIP: {release.PackageSize} B" +
            (build is null ? "" : $" | 빌드: {build}"));
    }

    private static void Next(TextWriter output, string text) => output.WriteLine("다음 할 일: " + text);

    private static string OperatorPath(string path) =>
        string.Concat(path.Select(character => char.IsControl(character) ? $"\\u{(int)character:x4}" : character.ToString()));

    private static string FtpState(string state) => state switch
    {
        "pending" => "검증 통과·승인 대기",
        "publishing" => "게시 진행 중·재개 가능",
        "published" => "게시 완료",
        "failed" => "검증 실패",
        "rejected" => "접수 거부",
        _ => "상태 확인 필요"
    };

    internal sealed record SiteIntakeApproval(string ReleaseId, string SidecarSha256);
}
