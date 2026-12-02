using System.Globalization;
using System.Text;

namespace UeDtLauncher.Distribution;

internal static class OperationsConsoleTables
{
    internal static string ShortId(string id) => id[..Math.Min(8, id.Length)];
    internal static string State(string state) => state switch
    {
        "waiting" => "대기",
        "validating" => "검사 중",
        "pending" => "승인 대기",
        "publishing" => "게시 중",
        "failed" => "실패",
        "rejected" => "거절",
        "published" => "게시됨",
        _ => "미확인"
    };
    internal static void Summary(TextWriter output, IReadOnlyList<string> states)
        => output.WriteLine($"승인 대기 {states.Count(state => state == "pending")} · 검사 중 {states.Count(state => state == "validating")} · 실패 {states.Count(state => state == "failed")} · 게시됨 {states.Count(state => state == "published")} · 대기 {states.Count(state => state == "waiting")}");

    internal static void Disk(TextWriter output, DiskCapacity capacity)
    {
        var label = capacity.Status switch { "critical" => "위험", "warn" => "경고", _ => "정상" };
        var reasons = capacity.Reasons.Select(reason => reason switch
        {
            "used-percent-critical" => "사용률이 위험 기준 이상",
            "used-percent-warning" => "사용률이 경고 기준 이상",
            "free-below-critical-zip-multiple" => "여유 공간이 위험 기준 미만",
            _ => "여유 공간이 경고 기준 미만"
        });
        var details = string.Join(", ", reasons);
        output.WriteLine(FormattableString.Invariant($"디스크 {label} | 사용률 {capacity.UsedPercent:F2}% | 전체 {HumanText.Size(capacity.TotalBytes)} | 여유 {HumanText.Size(capacity.FreeBytes)}{(details.Length == 0 ? "" : " | " + details)}"));
    }

    internal static void Usage(TextWriter output, StorageUsage usage)
    {
        Disk(output, usage.Capacity);
        output.WriteLine($"최대 ZIP {HumanText.Size(usage.Capacity.LargestZipBytes)} | 최대 게시 버전 {HumanText.Size(usage.LargestReleaseBytes)}");
        StorageAreas(output, usage.Directories);
        output.WriteLine("프로젝트 / 트랙 | 게시 버전 수 | 크기");
        foreach (var project in usage.Projects)
        {
            output.WriteLine($"{HumanText.Safe(project.ProjectId)} | {project.ReleaseCount} | {HumanText.Size(project.Bytes)}");
            foreach (var track in project.Tracks)
                output.WriteLine($"  {HumanText.Safe(track.Track)} | {track.ReleaseCount} | {HumanText.Size(track.Bytes)}");
        }
    }

    internal static void StorageAreas(TextWriter output, IReadOnlyList<StorageDirectoryUsage> directories)
    {
        output.WriteLine("저장 구분 | 크기");
        foreach (var area in directories) output.WriteLine($"{area.Name} | {HumanText.Size(area.Bytes)}");
    }

    internal static string Cell(string? text, int width, bool pad = false)
    {
        var safe = HumanText.Safe(text);
        var cells = DisplayWidth(safe);
        if (cells <= width) return pad ? safe + new string(' ', width - cells) : safe;

        var elements = StringInfo.GetTextElementEnumerator(safe);
        var display = new StringBuilder();
        var used = 0;
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            var size = GraphemeWidth(element);
            if (used + size > width - 1) break;
            display.Append(element);
            used += size;
        }
        display.Append('…');
        if (pad) display.Append(' ', width - used - 1);
        return display.ToString();
    }

    internal static int DisplayWidth(string text)
    {
        var cells = 0;
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext()) cells += GraphemeWidth(elements.GetTextElement());
        return cells;
    }

    internal static int GraphemeWidth(string element)
    {
        var width = 0;
        foreach (var rune in element.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
                continue;
            // CJK, Hangul, full-width forms and wide emoji occupy two terminal cells.
            if (rune.Value is >= 0x1100 and <= 0x115F or 0x2329 or 0x232A or
                >= 0x2E80 and <= 0xA4CF or >= 0xA960 and <= 0xA97C or >= 0xAC00 and <= 0xD7A3 or
                >= 0xF900 and <= 0xFAFF or >= 0xFE10 and <= 0xFE19 or >= 0xFE30 and <= 0xFE6F or
                >= 0xFF01 and <= 0xFF60 or >= 0xFFE0 and <= 0xFFE6 or >= 0x1F1E6 and <= 0x1F1FF or
                >= 0x1F300 and <= 0x1FAFF or >= 0x20000 and <= 0x3FFFD)
                return 2;
            width = 1;
        }
        return width;
    }

    internal static void Jobs(TextWriter output, IReadOnlyList<ConsoleJobDetail> rows)
    {
        var numberWidth = Math.Max(4, rows.Count.ToString(CultureInfo.InvariantCulture).Length);
        var projectWidth = 12 - numberWidth;
        string Format(string number, string state, string? project, string? version, string? platform,
            string size, string progress, string id) => string.Join(" | ", number,
                Cell(state, 9, pad: true), Cell(project, projectWidth, pad: true), Cell(version, 7, pad: true),
                Cell(platform, 11, pad: true), Cell(size, 6, pad: true), Cell(progress, 5, pad: true), Cell(id, 8));
        output.WriteLine(Format(Cell("번호", numberWidth, pad: true), "상태", "프로젝트", "버전", "플랫폼", "크기", "진행", "작업 ID"));
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var progress = row.TotalBytes > 0 ? Math.Clamp((double)row.ProcessedBytes / row.TotalBytes * 100, 0, 100).ToString("0", CultureInfo.InvariantCulture) + "%" : row.Phase ?? "대기";
            output.WriteLine(Format((i + 1).ToString(CultureInfo.InvariantCulture).PadLeft(numberWidth), State(row.State), row.ProjectId, row.Version,
                row.Platform, row.PackageSize is { } size ? HumanText.Size(size) : "미확인", progress, ShortId(row.Id)));
        }
        if (rows.Count == 0) output.WriteLine("해당 작업이 없습니다.");
    }

    internal static void Detail(TextWriter output, ConsoleJobDetail row)
    {
        output.WriteLine("작업 ID: " + HumanText.Safe(row.Id));
        output.WriteLine("상태: " + State(row.State));
        output.WriteLine("프로젝트: " + HumanText.Safe(row.ProjectId));
        output.WriteLine("버전: " + HumanText.Safe(row.Version));
        output.WriteLine("환경/채널: " + HumanText.Safe(row.Environment) + "/" + HumanText.Safe(row.Channel));
        output.WriteLine("플랫폼: " + HumanText.Safe(row.Platform));
        output.WriteLine("실행 파일: " + HumanText.Safe(row.EntryPoint));
        output.WriteLine("ZIP 크기: " + (row.PackageSize is { } size ? HumanText.Size(size) : "미확인"));
        if (row.Error is not null) output.WriteLine("오류 원인: " + HumanText.Safe(row.Error));
        if (row.State == "failed") output.WriteLine("다음 할 일: 원인 수정 후 새 업로드 ID로 다시 올리거나 5번 재시도를 선택하세요.");
    }

    internal static void Releases(TextWriter output, IReadOnlyList<PublishedRelease> releases, IReadOnlyList<PromotionEvent> events)
    {
        output.WriteLine("번호 | 버전         | 권장 상태 | ReleaseId (선택 후 상세)");
        string? previous = null;
        for (var i = 0; i < releases.Count; i++)
        {
            var release = releases[i];
            var meta = release.Metadata;
            var track = ReleasePromotions.Track(new(meta.ProjectId, meta.Environment, meta.Channel, meta.Platform, meta.Version));
            if (track != previous) { output.WriteLine("트랙: " + Cell(track, 72)); previous = track; }
            var current = events.LastOrDefault(e => e.Track == track)?.ReleaseId;
            output.WriteLine($"{i + 1,4} | {Cell(meta.Version, 12, pad: true)} | {Cell(current == release.ReleaseId ? "* 추천" : "", 9, pad: true)} | {Cell(release.ReleaseId, 38)}");
        }
        if (releases.Count == 0) output.WriteLine("게시된 버전이 없습니다.");
    }
}
