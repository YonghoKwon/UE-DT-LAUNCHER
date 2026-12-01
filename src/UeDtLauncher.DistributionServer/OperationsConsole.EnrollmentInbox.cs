using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

public sealed partial class OperationsConsole
{
    private sealed record EnrollmentRequest(string Path, DeviceEnrollmentBundle Bundle, string Identity,
        string Digest, DateTime ReceivedEstimate, string? InboxIdentity);

    private async Task<EnrollmentRequest?> SelectEnrollmentRequestAsync(CancellationToken token)
    {
        var inbox = Path.TrimEndingDirectorySeparator(Path.GetFullPath(settings.ConsoleEnrollmentInbox ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "uedt-enroll")));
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
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                            InvalidDataException or EnrollmentInputException or JsonException or CryptographicException or ArgumentException)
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
            output.WriteLine("번호 | 등록 ID / PC 이름 | PC가 보고한 IP | 수신 추정 (서버 파일 수정 시각, UTC)");
            for (var index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                output.WriteLine($"{index + 1} | {row.Bundle.ClientId} / {row.Bundle.HostName} | {string.Join(", ", row.Bundle.Ipv4Addresses)} | {row.ReceivedEstimate:O}");
            }
        }

        var choice = (await PromptAsync(rows.Count > 0
            ? "요청 번호 (Enter = 1번) 또는 등록 요청 파일 경로 (취소 = 뒤로)"
            : "등록 요청 파일 경로 (빈 줄 또는 취소 = 뒤로)", token))?.Trim();
        if (choice is null or "취소") return null;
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

    private static async Task<EnrollmentRequest> ReadEnrollmentRequestAsync(string path, string? inboxIdentity)
    {
        var modified = File.GetLastWriteTimeUtc(path);
        var (bundle, _, digest, identity) = await EnrollmentInputs.ReadBundleAsync(path, captureIdentity: true);
        return new(path, bundle, identity!, digest, modified, inboxIdentity);
    }

    private async Task ArchiveEnrollmentRequestAsync(EnrollmentRequest selected)
    {
        if (selected.InboxIdentity is null) return;
        var inbox = Path.GetDirectoryName(selected.Path)!;
        var fileName = Path.GetFileName(selected.Path);
        var id = Guid.NewGuid().ToString("N");
        string? pending = null;
        try
        {
            SafePath.EnsureNoReparsePoints(Path.GetPathRoot(inbox)!, inbox);
            if (MaintenanceStorage.DirectoryIdentity(inbox) != selected.InboxIdentity ||
                !await EnrollmentInputs.MatchesBundleFileAsync(selected.Path, selected.Identity, selected.Digest))
                throw new IOException("Inbox or enrollment request changed.");
            var done = SafePath.ResolveInsideChecked(inbox, "done");
            if (new DirectoryInfo(done).LinkTarget is not null) throw new IOException("Linked archive.");
            AuthorityDisk.ReserveInitializationDirectory(done);
            var archiveIdentity = MaintenanceStorage.DirectoryIdentity(done);
            if (MaintenanceStorage.DirectoryIdentity(inbox) != selected.InboxIdentity)
                throw new IOException("Inbox changed.");

            // Recheck the actual renamed file before publishing the completed archive entry.
            // If an incoming copy replaced the source at the rename boundary, put it back without overwriting.
            var staging = Path.Combine(done, ".pending-" + id + "-" + fileName);
            AuthorityDisk.Rename(selected.Path, staging);
            pending = staging;
            if (MaintenanceStorage.DirectoryIdentity(done) != archiveIdentity ||
                !await EnrollmentInputs.MatchesBundleFileAsync(staging, selected.Identity, selected.Digest))
                throw new IOException("Enrollment request changed during archival.");
            var destination = Path.Combine(done, id + "-" + fileName);
            AuthorityDisk.Rename(staging, destination);
            pending = null;
            output.WriteLine($"등록 완료 · 요청 파일 보관 {destination}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            if (pending is not null)
            {
                try
                {
                    if (MaintenanceStorage.DirectoryIdentity(inbox) == selected.InboxIdentity)
                    {
                        AuthorityDisk.Rename(pending, selected.Path);
                        pending = null;
                    }
                }
                catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException) { }
            }
            output.WriteLine($"등록 완료 · 파일 보관 필요. 요청 파일을 확인하세요. {pending ?? selected.Path}");
        }
    }
}
