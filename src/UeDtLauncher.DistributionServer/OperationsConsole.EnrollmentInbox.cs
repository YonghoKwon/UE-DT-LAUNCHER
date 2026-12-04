using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher.Distribution;

public sealed partial class OperationsConsole
{
    private sealed record EnrollmentRequest(string Path, DeviceEnrollmentBundle Bundle, string Identity,
        string Digest, DateTime ReceivedEstimate, string? InboxIdentity);

    private string EnrollmentInboxPath() => Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.ConsoleEnrollmentInbox ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "uedt-enroll")));

    private async Task<EnrollmentRequest?> SelectEnrollmentRequestAsync(CancellationToken token)
    {
        var inbox = EnrollmentInboxPath();
        var rows = new List<EnrollmentRequest>();
        string? inboxIdentity = null;
        var skipped = 0;
        try
        {
            SafePath.EnsureNoReparsePoints(Path.GetPathRoot(inbox)!, inbox);
            if (new DirectoryInfo(inbox).LinkTarget is not null) throw new IOException("Linked inbox.");
            if (Directory.Exists(inbox))
            {
                inboxIdentity = MaintenanceStorage.DirectoryIdentity(inbox);
                var files = Directory.EnumerateFiles(inbox, "*.enroll.json").Take(EnrollmentInputs.MaxBundles + 1).ToArray();
                if (files.Length > EnrollmentInputs.MaxBundles)
                    output.WriteLine($"등록 요청이 {EnrollmentInputs.MaxBundles}개를 초과합니다. 등록 요청 파일 경로를 입력하세요.");
                else
                {
                    foreach (var path in files)
                    {
                        token.ThrowIfCancellationRequested();
                        try { rows.Add(await ReadEnrollmentRequestAsync(path, inboxIdentity)); }
                        catch (Exception error) when (UnreadableEnrollmentRequest(error))
                        { skipped++; }
                    }
                    rows = rows.OrderByDescending(row => row.ReceivedEstimate)
                        .ThenBy(row => Path.GetFileName(row.Path), StringComparer.Ordinal).ToList();
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            output.WriteLine("등록 요청 받은 편지함을 확인할 수 없습니다. 등록 요청 파일 경로를 입력하세요.");
        }

        if (skipped > 0) output.WriteLine($"읽을 수 없거나 형식이 잘못된 등록 요청 {skipped}개를 목록에서 제외했습니다.");
        if (rows.Count == 0) output.WriteLine("받은 편지함에 선택할 수 있는 등록 요청이 없습니다.");
        else
        {
            output.WriteLine("번호 | 등록 ID / PC 이름 | 보고 IP | 수신 추정 UTC (파일 수정 시각)");
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                var pc = OperationsConsoleTables.Cell($"{row.Bundle.ClientId} / {row.Bundle.HostName}", 26);
                var addresses = OperationsConsoleTables.Cell(string.Join(", ", row.Bundle.Ipv4Addresses), 17);
                output.WriteLine($"{index + 1} | {pc} | {addresses} | {row.ReceivedEstimate:yyyy-MM-dd HH:mm:ss}");
            }
        }

        var choice = (await PromptAsync(rows.Count > 0
            ? "요청 번호 (Enter = 1번, 0 돌아가기) 또는 등록 요청 파일 경로 (숫자 이름은 ./이름)"
            : "등록 요청 파일 경로 [Enter 또는 0 돌아가기, 숫자 이름은 ./이름]", token))?.Trim();
        if (choice is null or "0" or "취소") return null;
        if (choice.Length == 0) return rows.FirstOrDefault();
        if (int.TryParse(choice, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            if (number >= 1 && number <= rows.Count) return rows[number - 1];
            output.WriteLine("화면에 표시된 요청 번호를 선택하세요.");
            return null;
        }
        var fullPath = Path.GetFullPath(choice);
        return await ReadEnrollmentRequestAsync(fullPath,
            IntakeJobs.PathComparer.Equals(Path.GetDirectoryName(fullPath), inbox) ? inboxIdentity : null);
    }

    private async Task CleanEnrollmentInboxAsync(CancellationToken token)
    {
        output.WriteLine("20 대기 중 등록 요청");
        var selected = await SelectCleanupRequestAsync(token);
        if (selected?.InboxIdentity is null) return;
        output.WriteLine("등록 ID · " + HumanText.Safe(selected.Bundle.ClientId));
        output.WriteLine("요청 파일 · " + HumanText.Safe(selected.Path));
        if (!await prompt.ConfirmAsync("대기 요청 삭제", selected.Bundle.ClientId, "선택한 요청 파일을 삭제합니다.", token)) return;
        var recoveryPath = selected.Path;
        try
        {
            await EnrollmentArchive.DeleteAsync(selected.Path, selected.InboxIdentity, selected.Identity, selected.Digest,
                path => recoveryPath = path);
            output.WriteLine("대기 요청 삭제 완료");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            output.WriteLine("요청 삭제 결과를 확인하세요. · " + HumanText.Safe(recoveryPath));
        }
    }

    private async Task<EnrollmentRequest?> SelectCleanupRequestAsync(CancellationToken token)
    {
        const int pageSize = 25;
        var inbox = EnrollmentInboxPath();
        string[] files;
        string identity;
        try
        {
            using var directory = EnrollmentDirectory.Open(inbox);
            identity = directory.Identity;
            files = Directory.EnumerateFiles(directory.PathOnHandle, "*.enroll.json")
                .Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            output.WriteLine("등록 요청 받은 편지함을 확인할 수 없습니다. · " + HumanText.Safe(inbox));
            return null;
        }
        if (files.Length == 0)
        {
            output.WriteLine("받은 편지함에 대기 중인 요청이 없습니다.");
            return null;
        }

        var pages = (files.Length - 1) / pageSize + 1;
        var page = 0;
        while (true)
        {
            output.WriteLine($"요청 파일 {files.Length}개 · {page + 1}/{pages}쪽");
            var rows = new List<EnrollmentRequest>(pageSize);
            var skipped = 0;
            foreach (var name in files.Skip(page * pageSize).Take(pageSize))
            {
                token.ThrowIfCancellationRequested();
                try { rows.Add(await ReadEnrollmentRequestAsync(Path.Combine(inbox, name), identity)); }
                catch (Exception error) when (UnreadableEnrollmentRequest(error)) { skipped++; }
            }
            for (var index = 0; index < rows.Count; index++)
                output.WriteLine($"{index + 1} | " + HumanText.Safe(Path.GetFileName(rows[index].Path)));
            if (skipped > 0) output.WriteLine($"이 쪽에서 읽을 수 없는 요청 {skipped}개를 표시하지 않았습니다.");
            var answer = (await PromptAsync("삭제할 요청 번호 [n 다음 / p 이전 / Enter 또는 0 돌아가기]", token))?.Trim();
            if (answer is null or "" or "0" or "취소") return null;
            if (answer is "n" && page + 1 < pages) page++;
            else if (answer is "p" && page > 0) page--;
            else if (int.TryParse(answer, NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
                     number >= 1 && number <= rows.Count)
                return rows[number - 1];
            else output.WriteLine("이 쪽의 요청 번호나 이동할 쪽을 확인하세요.");
        }
    }

    private static bool UnreadableEnrollmentRequest(Exception error) => error is IOException or UnauthorizedAccessException or
        InvalidDataException or EnrollmentInputException or JsonException or CryptographicException or ArgumentException;

    private static async Task<EnrollmentRequest> ReadEnrollmentRequestAsync(string path, string? inboxIdentity)
    {
        var (bundle, _, digest, identity, modified) = await EnrollmentInputs.ReadBundleAsync(path, captureIdentity: true);
        return new(path, bundle, identity!, digest, modified, inboxIdentity);
    }

    private async Task ArchiveEnrollmentRequestAsync(EnrollmentRequest selected)
    {
        if (selected.InboxIdentity is null) return;
        string recoveryPath = selected.Path;
        try
        {
            var destination = await EnrollmentArchive.MoveAsync(selected.Path, selected.InboxIdentity, selected.Identity,
                selected.Digest, path => recoveryPath = path);
            output.WriteLine($"등록 완료 · 요청 파일 보관 {destination}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            var detail = recoveryPath == selected.Path
                ? "요청 파일을 확인하세요." : "이동한 파일과 최초 요청을 대조하세요.";
            output.WriteLine($"등록 완료 · 파일 보관 필요. {detail} {recoveryPath}");
        }
    }
}
