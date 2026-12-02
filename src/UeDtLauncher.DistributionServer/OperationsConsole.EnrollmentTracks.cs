using System.Globalization;

namespace UeDtLauncher.Distribution;

public sealed partial class OperationsConsole
{
    private sealed record EnrollmentTrack(string Project, string Environment, string Channel, bool Recommended)
    {
        internal string Key => $"{Project}:{Environment}:{Channel}";
    }

    private EnrollmentTrack[] ReadPublishedEnrollmentTracks() => StorageMaintenance.Inspect(settings, snapshot =>
    {
        if (snapshot is null) return Array.Empty<EnrollmentTrack>();
        var catalog = new CatalogAuthority(snapshot.Store, Path.GetFullPath(settings.Root)).Snapshot(snapshot);
        var recommendations = catalog.Events.GroupBy(row => row.Track, StringComparer.Ordinal)
            .Select(rows => rows.Last().ReleaseId).ToHashSet(StringComparer.Ordinal);
        return catalog.Releases.GroupBy(release => (release.Metadata.ProjectId, release.Metadata.Environment, release.Metadata.Channel))
            .Select(rows => new EnrollmentTrack(rows.Key.ProjectId, rows.Key.Environment, rows.Key.Channel,
                rows.Any(row => recommendations.Contains(row.ReleaseId))))
            .OrderBy(row => row.Key, StringComparer.Ordinal).ToArray();
    });

    private async Task<List<string>?> PromptEnrollmentGrantsAsync(CancellationToken token)
    {
        var tracks = ReadPublishedEnrollmentTracks();
        output.WriteLine("다운로드·실행 권한 형식 project:environment:channel (여러 트랙은 쉼표 구분)");
        if (tracks.Length == 0) output.WriteLine("현재 공개 릴리스가 있는 트랙이 없습니다.");
        for (var index = 0; index < tracks.Length; index++)
        {
            var track = tracks[index];
            output.WriteLine($"{index + 1,3} | {OperationsConsoleTables.Cell(track.Key, 60)}" + (track.Recommended ? "" : " | 권장판 없음"));
        }

        var general = tracks.Where(row => row.Project != "ue-dt-launcher" && row is { Environment: "prod", Channel: "stable" }).ToArray();
        var developer = tracks.FirstOrDefault(row => row is { Environment: "dev", Channel: "beta" } &&
            general.Any(track => track.Project == row.Project));
        var ordinary = developer is null ? general.FirstOrDefault() : general.Single(row => row.Project == developer.Project);
        var launcher = tracks.FirstOrDefault(row => row.Project == "ue-dt-launcher" && row is { Environment: "prod", Channel: "stable" });
        if (ordinary is not null) output.WriteLine($"일반 예시 {ordinary.Key}");
        if (developer is not null) output.WriteLine($"개발자 예시 {ordinary!.Key},{developer.Key}");
        if (launcher is not null) output.WriteLine($"런처 업데이트를 함께 허용할 때 뒤에 ,{launcher.Key} 추가");

        var label = "허용 트랙 번호 또는 직접 입력 (쉼표 구분)";
        var answer = await PromptAsync(label + (tracks.Length == 1 ? " [1, Enter / 0 돌아가기]" : " [Enter 또는 0 돌아가기]"), token);
        if (answer is null or "0") return null;
        if (answer == "" && tracks.Length == 1) answer = "1";
        if (string.IsNullOrWhiteSpace(answer)) return null;
        var grants = new List<string>();
        foreach (var part in answer.Split(',', StringSplitOptions.TrimEntries))
        {
            if (int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                if (number < 1 || number > tracks.Length)
                    throw new EnrollmentInputException(["화면에 표시된 트랙 번호를 선택하세요."]);
                grants.Add(tracks[number - 1].Key);
            }
            else grants.Add(part);
        }
        foreach (var grant in grants.Except(tracks.Select(track => track.Key), StringComparer.Ordinal))
            output.WriteLine($"직접 입력한 트랙 {grant}의 공개 릴리스가 현재 없습니다. 미리보기에서 부여할 권한을 확인하세요.");
        return grants;
    }
}
