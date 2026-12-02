using System.Security.Cryptography;
using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static partial class ReleaseAccept
{
    private static async Task<int> ConfirmGuidedAsync(IntakeStore store, IntakeJob job, string? reason, bool noPromote,
        TextWriter output, OperationsConsolePrompt prompt, CancellationToken token)
    {
        var publisher = new ApprovedPublisher(store, quiet: true);
        var promotions = new ReleasePromotions(store);
        var alreadyPublished = job.State == "published";
        PublishedRelease? published = null;
        string? metadataDigest = null, manifestDigest = null;
        ReleaseSidecar metadata;
        PromotionInspection prior;
        string authDigest;
        int fileCount;
        long expandedBytes;
        string? policyDigest = null;
        using (DistributionMaintenanceLease.Acquire(store.Root, false, create: false))
        {
            if (store.Get(job.Id) != job) throw new InvalidOperationException("Job preview changed; inspect again.");
            if (alreadyPublished)
            {
                published = publisher.FindByJob(job.Id) ?? throw new IntakeOperationException("Published job has no active release.");
                metadata = published.Metadata;
                var verified = await DistributionBackup.ReadVerifiedManifestAsync(published.Directory, published.ReleaseId,
                    metadata, store.Settings, token);
                manifestDigest = verified.Digest;
                fileCount = verified.Manifest.Files.Count;
                expandedBytes = verified.Manifest.Files.Sum(file => file.Size);
            }
            else
            {
                if (job.State is not ("pending" or "publishing")) throw new IntakeOperationException("Job is not awaiting approval.");
                var directory = job.Snapshot ?? throw new InvalidDataException("Missing private snapshot.");
                var bytes = await SidecarPackageValidator.ReadDocumentAsync(SafePath.ResolveInsideChecked(directory, "release.json"), token);
                metadata = SidecarPackageValidator.Parse(bytes);
                metadataDigest = AuthorityDocuments.Hash(bytes);
                var payload = SafePath.ResolveInsideChecked(directory,
                    metadata.PayloadRoot == "." ? "payload" : "payload/" + ReleaseSidecar.Relative(metadata.PayloadRoot));
                fileCount = 0;
                expandedBytes = 0;
                foreach (var file in DistributionBackup.Files(payload))
                {
                    token.ThrowIfCancellationRequested();
                    fileCount++;
                    expandedBytes = checked(expandedBytes + new FileInfo(file).Length);
                }
            }
            var snapshot = store.Authority.ReadSnapshot();
            prior = ReleasePromotions.Inspect(store.Catalog.Snapshot(snapshot), ReleasePromotions.Track(Selection(metadata)));
            authDigest = snapshot.Head.Sha256["auth"];
            if (!noPromote) policyDigest = await AccessPolicyDigestAsync(store.Settings.PolicyPath, token);
        }

        if (alreadyPublished && (noPromote || prior.History.Any(row => row.ReleaseId == metadata.ReleaseId)))
        {
            output.WriteLine("게시 완료 · " + HumanText.Safe(metadata.ReleaseId));
            if (!noPromote) output.WriteLine(prior.RecommendedRelease == metadata.ReleaseId ? "이미 현재 권장판입니다." : "이 배포의 승격 이력이 있습니다.");
            ShowState("다시 권장하려면 6번에서 현재 권장판을 확인하세요.");
            return 0;
        }

        var action = noPromote ? "게시 승인" : alreadyPublished ? "승격" : "게시·승격";
        output.WriteLine($"접수 작업 · {HumanText.Safe(job.Id)} · {OperationsConsoleTables.State(job.State)}");
        output.WriteLine("트랙 · " + HumanText.Safe(prior.Track));
        output.WriteLine($"버전 · {HumanText.Safe(metadata.Version)} · 파일 {fileCount}개 · {HumanText.Size(expandedBytes)}");
        output.WriteLine($"ZIP · {HumanText.Size(metadata.PackageSize)}");
        output.WriteLine($"현재 권장 · {HumanText.Safe(prior.RecommendedRelease ?? "없음")} (리비전 {prior.Revision})");
        if (!noPromote) output.WriteLine("승격 사유 · " + HumanText.Safe(reason));
        if (!await prompt.ConfirmAsync(action, metadata.ReleaseId, noPromote
                ? "선택한 버전을 게시합니다. 권장판은 유지합니다."
                : "선택한 버전을 이 트랙의 권장판으로 지정합니다.", token)) return 1;

        try
        {
            using var lease = DistributionMaintenanceLease.Acquire(store.Root, false, create: false);
            token.ThrowIfCancellationRequested();
            if (store.Get(job.Id) != job) throw new InvalidOperationException("Job preview changed; inspect and confirm again.");
            if (!noPromote)
            {
                if (promotions.Inspect(Selection(metadata)).Revision != prior.Revision)
                    throw new InvalidOperationException("Promotion revision changed; inspect and confirm again.");
                await CheckAccessAsync();
            }
            if (!alreadyPublished)
                published = await publisher.ApproveConfirmedAsync(job, metadataDigest!, token);
            output.WriteLine("게시 완료 · " + HumanText.Safe(published!.ReleaseId));
            if (noPromote)
            {
                output.WriteLine("게시 승인 완료 · 승격 미실행");
                ShowState("정확한 버전을 검증한 뒤 6번에서 승격하세요.");
                return 0;
            }
            var current = publisher.FindByJob(job.Id);
            if (current is null || !OperationsConsole.SameRelease(current, published))
                throw new InvalidDataException("The published release changed after confirmation.");
            var verified = await DistributionBackup.ReadVerifiedManifestAsync(current.Directory, current.ReleaseId,
                current.Metadata, store.Settings, token);
            if (manifestDigest is not null && verified.Digest != manifestDigest)
                throw new InvalidDataException("The signed publication manifest changed after confirmation.");
            await CheckAccessAsync();
            token.ThrowIfCancellationRequested();
            var result = promotions.Promote(Selection(metadata), prior.Revision, reason!, authDigest);
            output.WriteLine($"승격 완료 · {HumanText.Safe(result.RecommendedRelease)} (리비전 {result.Revision})");
            ShowState("클라이언트에서 목록을 새로고침하세요.");
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            UnauthorizedAccessException or ArgumentException or JsonException or CryptographicException or OperationCanceledException)
        {
            output.WriteLine(published is null ? "게시·승격 처리 중단" : "게시 완료 · 이번 승격 처리 중단");
            CliErrors.Write(output, error, server: true);
            ShowState("현재 작업과 권장판을 확인하세요. 같은 업로드 ID로 12번에서 다시 조회할 수 있습니다.");
            if (error is OperationCanceledException && token.IsCancellationRequested) throw;
            return 1;
        }

        void ShowState(string next) => OperationsConsole.WriteCurrentState(store.Settings, output, prior.Track, job.Id, next);

        async Task CheckAccessAsync()
        {
            if (store.Authority.ReadSnapshot().Head.Sha256["auth"] != authDigest ||
                await AccessPolicyDigestAsync(store.Settings.PolicyPath, token) != policyDigest)
                throw new InvalidOperationException("Client access changed; inspect and confirm again.");
        }
    }

    private static ReleaseSelection Selection(ReleaseSidecar release) =>
        new(release.ProjectId, release.Environment, release.Channel, release.Platform, release.Version);

    private static async Task<string?> AccessPolicyDigestAsync(string path, CancellationToken token)
    {
        try
        {
            using var policy = File.OpenRead(path);
            return Convert.ToHexString(await SHA256.HashDataAsync(policy, token));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
