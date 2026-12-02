namespace UeDtLauncher.Distribution;

public sealed partial class OperationsConsole
{
    private sealed record TrackChoice(string Track);

    private static string? JobTrack(ConsoleJobDetail job) => job.ProjectId is null ? null :
        string.Join('/', job.ProjectId, job.Environment, job.Channel, job.Platform);

    private async Task SelectCurrentStateAsync(CancellationToken token)
    {
        var tracks = StorageMaintenance.Inspect(settings, snapshot => snapshot is null ? [] :
            new CatalogAuthority(snapshot.Store, Path.GetFullPath(settings.Root)).Snapshot(snapshot).Releases
                .Select(release => ReleaseRetention.Track(release.Metadata)).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).Select(track => new TrackChoice(track)).ToArray());
        if (tracks.Length == 0)
        {
            WriteCurrentState(settings, output, null, null);
            return;
        }
        for (var i = 0; i < tracks.Length; i++)
            output.WriteLine($"{i + 1,3} | {HumanText.Safe(tracks[i].Track)}");
        var selected = await SelectAsync("번호 또는 트랙 전체 선택", tracks, row => row.Track,
            "Select a displayed track.", token, defaultSingle: true);
        if (selected is not null) WriteCurrentState(settings, output, selected.Track, null);
    }

    internal static void WriteCurrentState(DistributionSettings settings, TextWriter output, string? track,
        string? jobId, string? next = null) => WriteLatest(output, () =>
    {
        var state = StorageMaintenance.Inspect(settings, snapshot =>
        {
            var catalog = snapshot is null ? null : new CatalogAuthority(snapshot.Store, Path.GetFullPath(settings.Root)).Snapshot(snapshot);
            var releases = catalog?.Releases.Where(release => ReleaseRetention.Track(release.Metadata) == track).ToArray() ?? [];
            var history = catalog?.Events.Where(row => row.Track == track).ToArray() ?? [];
            var recommendation = history.LastOrDefault();
            var jobs = snapshot is null ? [] : IntakeJobs.Read(snapshot).Jobs;
            var job = jobId is not null ? jobs.Find(row => row.Id == jobId) :
                jobs.Where(row => releases.Any(release => release.JobId == row.Id))
                    .OrderByDescending(row => row.PublishedAt).FirstOrDefault();
            var promoted = history.Select(row => row.ReleaseId).ToHashSet(StringComparer.Ordinal);
            return (releases, recommendation, job, promoted);
        });
        output.WriteLine("조회 대상 · " + HumanText.Safe(track ?? "접수"));
        var selectedId = jobId ?? state.job?.Id;
        if (selectedId is not null)
            output.WriteLine($"작업 상태 · {OperationsConsoleTables.State(state.job?.State ?? "없음")} · {HumanText.Safe(selectedId)}");
        output.WriteLine($"현재 권장 · {HumanText.Safe(state.recommendation?.ReleaseId ?? "없음")} (리비전 {state.recommendation?.Revision ?? 0})");
        output.WriteLine("직전 권장 · " + HumanText.Safe(state.recommendation?.PreviousRelease ?? "없음"));
        output.WriteLine("게시 버전");
        if (state.releases.Length == 0) output.WriteLine("  없음");
        var awaitingPromotion = false;
        foreach (var release in state.releases.OrderByDescending(row => row.Metadata.Version, StringComparer.Ordinal))
        {
            var promoted = state.promoted.Contains(release.ReleaseId);
            awaitingPromotion |= !promoted;
            var label = release.ReleaseId == state.recommendation?.ReleaseId ? "현재 권장" :
                promoted ? "승격 이력 있음" : "게시만 됨 · 승격 필요(6번)";
            output.WriteLine($"  {HumanText.Safe(release.Metadata.Version)} · {label}");
        }
        output.WriteLine("다음 단계 · " + (next ?? (awaitingPromotion
            ? "게시만 된 버전을 검증한 뒤 6번에서 승격하세요."
            : state.recommendation is null ? "1번에서 접수를 확인하세요." : "클라이언트에서 목록을 새로고침하세요.")));
    });

    private async Task WriteCurrentClientAsync(string clientId)
    {
        output.WriteLine("현재 상태");
        try
        {
            var current = (await ClientEnrollment.ListClientsAsync(settings)).FirstOrDefault(row => row.ClientId == clientId);
            if (current is null) { output.WriteLine("등록 PC 조회 결과 없음"); return; }
            WritePolicyState(current.ClientId, new(current.Addresses, current.Grants, current.UploadGrants));
        }
        catch (Exception error) when (StateReadError(error)) { CurrentStateUnavailable(output, error); }
    }

    private static void WriteCurrentStorage(DistributionSettings settings, TextWriter output) =>
        WriteLatest(output, () => OperationsConsoleTables.Disk(output, StorageMaintenance.Capacity(settings)));

    internal static void WriteLatest(TextWriter output, Action read)
    {
        output.WriteLine("현재 상태");
        try { read(); }
        catch (Exception error) when (StateReadError(error)) { CurrentStateUnavailable(output, error); }
    }

    private static bool StateReadError(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException;

    private static void CurrentStateUnavailable(TextWriter output, Exception error)
    {
        output.WriteLine("최신 상태 조회 실패");
        CliErrors.Write(output, error, server: true);
    }
}
