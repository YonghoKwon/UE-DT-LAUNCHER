using System.Globalization;

namespace UeDtLauncher.Distribution;

public sealed partial class OperationsConsole
{
    private async Task ManageStaleClientsAsync(CancellationToken token)
    {
        ClientEnrollment.WriteStaleClients(output, await ClientEnrollment.ListClientsAsync(settings), DateTimeOffset.UtcNow);
        var ids = await PromptAsync("폐기할 ID를 쉼표로 구분해 입력 [Enter 돌아가기]", token);
        if (!string.IsNullOrWhiteSpace(ids)) await RunRevocationAsync(ids, token);
    }

    private async Task RunRevocationAsync(string ids, CancellationToken token)
    {
        try { await ClientEnrollment.RevokeClientsAsync(settings, ids, prompt, output, false, true, token); }
        catch (Exception error) when (error is not (EnrollmentInputException or OperationCanceledException))
        { ClientEnrollment.WriteRevocationFailure(output, error, false); }
    }

    private async Task ManageRegisteredClientAsync(CancellationToken token)
    {
        output.WriteLine("13 등록 PC");
        var (rows, tokenStatuses) = await SharedAsync(async store =>
        {
            var snapshot = store.Authority.ReadSnapshot();
            var audit = snapshot.Store.ReadAudit(snapshot).ToArray();
            var inventory = CredentialAuthority.ClientInventory(snapshot, audit);
            var now = DateTimeOffset.UtcNow;
            var listed = await ClientEnrollment.ListClientsAsync(settings, inventory, audit, now);
            return (listed, inventory.Tokens.ToLookup(c => c.Client,
                c => CredentialStatus(c.Revoked, CredentialLifecycle.IsExpired(c.ExpiresAtUtc, c.Expired, now)),
                StringComparer.Ordinal));
        });
        var clients = rows.GroupBy(row => row.ClientId, StringComparer.Ordinal)
            .Select(group => (Group: group, Status: ClientStatus(group))).ToArray();
        if (clients.Length == 0)
        {
            output.WriteLine("등록된 PC가 없습니다.");
            return;
        }
        var revoked = clients.Count(row => row.Status == "폐기됨");
        var expired = clients.Count(row => row.Status == "만료");
        var visible = clients.Where(row => row.Status == "사용 중").ToArray();
        var hidden = clients.Length > visible.Length;
        WriteRows(visible);
        if (hidden) WriteHiddenRegistrations(revoked, expired, clients.Length - visible.Length - revoked - expired);
        var pick = "목록 번호 또는 id:<등록 ID>";
        var back = " [Enter 또는 0 돌아가기]";
        var answer = await PromptAsync(pick + (hidden ? " | a 모두 보기" : "") + back, token);
        var showAll = answer is "a" or "A";
        if (showAll)
        {
            visible = clients;
            WriteRows(visible);
            answer = await PromptAsync(pick + back, token);
        }
        if (string.IsNullOrWhiteSpace(answer)) return;
        var choice = answer.Trim();
        if (choice == "0") return;
        IGrouping<string, ClientEnrollment.ClientRow>? selected = null;
        if (choice.StartsWith("id:", StringComparison.Ordinal))
            selected = clients.SingleOrDefault(row => row.Group.Key == choice[3..]).Group;
        else if (int.TryParse(choice, NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
                 number >= 1 && number <= visible.Length)
            selected = visible[number - 1].Group;
        if (selected is null)
        {
            output.WriteLine("목록의 등록 PC를 선택하세요.");
            return;
        }
        output.WriteLine("등록 ID · " + HumanText.Safe(selected.Key));
        foreach (var key in selected.Where(key => showAll || choice.StartsWith("id:", StringComparison.Ordinal) ||
                                                  !key.KeyRevoked && !key.Expired))
        {
            var status = key.KeyId is null && !key.ClientRevoked ? "키 없음" :
                CredentialStatus(key.ClientRevoked || key.KeyRevoked, key.Expired);
            output.WriteLine($"키 · {HumanText.Safe(key.KeyId ?? "없음")} · {status}");
            output.WriteLine($"  등록 UTC {key.RegisteredAtUtc:O} · 만료 UTC {HumanText.Safe(key.ExpiresAtUtc ?? "미지정")}");
        }

        string ClientStatus(IGrouping<string, ClientEnrollment.ClientRow> group)
        {
            if (group.First().ClientRevoked) return "폐기됨";
            var statuses = group.Where(key => key.KeyId is not null)
                .Select(key => CredentialStatus(key.KeyRevoked, key.Expired)).Concat(tokenStatuses[group.Key]).ToArray();
            if (statuses.Length == 0) return "키 없음";
            if (statuses.Contains("사용 중")) return "사용 중";
            return statuses.Contains("만료") ? "만료" : "폐기됨";
        }

        void WriteRows((IGrouping<string, ClientEnrollment.ClientRow> Group, string Status)[] entries)
        {
            output.WriteLine("번호 | 등록 ID | 상태 (선택 후 주소·권한·키 상세)");
            for (var index = 0; index < entries.Length; index++)
                output.WriteLine($"{index + 1} | {OperationsConsoleTables.Cell(entries[index].Group.Key, 60)} | {entries[index].Status}");
        }
        var pending = await ClientEnrollment.PendingClientEditAsync(settings);
        if (selected.First().ClientRevoked && (pending is not { Action: "revoke" } || pending.ClientId != selected.Key)) return;
        ClientEnrollment.ClientPolicyEdit edit;
        if (pending is not null)
        {
            if (pending.ClientId != selected.Key)
            {
                output.WriteLine($"진행 중인 변경이 있습니다. 원래 작업의 PC와 명령을 확인하세요. PC {pending.ClientId}");
                return;
            }
            edit = pending;
        }
        else
        {
            var current = selected.First();
            WritePolicyState("현재 정책", new(current.Addresses, current.Grants, current.UploadGrants));
            output.WriteLine(selected.Any(row => row.HasUploadPermission)
                ? "서명 HTTP 업로드 · 사용 가능" : "서명 HTTP 업로드 · 사용 불가");
            var action = await ChooseAsync("1 허용 IP/CIDR 교체 | 2 트랙 추가 | 3 트랙 제거 | 4 PC 폐기", token);
            switch (action)
            {
                case "1":
                    var address = await PromptAsync("교체할 IP 또는 CIDR 하나 [Enter 돌아가기]", token);
                    if (string.IsNullOrWhiteSpace(address)) return;
                    edit = new(selected.Key, "set-address", Address: address.Trim());
                    break;
                case "2":
                case "3":
                    var verb = action == "2" ? "추가" : "제거";
                    var track = await PromptAsync($"{verb}할 트랙 project:environment:channel [Enter 돌아가기]", token);
                    if (string.IsNullOrWhiteSpace(track)) return;
                    edit = new(selected.Key, action == "2" ? "add-track" : "remove-track", Track: track.Trim());
                    break;
                case "4":
                    await RunRevocationAsync(selected.Key, token);
                    return;
                default:
                    if (!string.IsNullOrWhiteSpace(action)) output.WriteLine("1~4 중 작업을 선택하세요.");
                    return;
            }
        }

        if (edit.Action == "revoke")
        {
            await RunRevocationAsync(selected.Key, token);
            return;
        }
        ClientEnrollment.ClientPolicyPreview preview;
        try { preview = await ClientEnrollment.PreviewClientEditAsync(settings, edit); }
        catch (ArgumentException) when (edit.Action == "set-address")
        {
            output.WriteLine("정규 형식의 IP 또는 CIDR 하나를 입력하세요.");
            return;
        }
        if (!preview.Changed)
        {
            output.WriteLine("현재 정책과 같아 변경할 내용이 없습니다.");
            return;
        }
        output.WriteLine("PC 정책 변경 미리보기");
        if (preview.Before is { } before) WritePolicyState("변경 전", before);
        WritePolicyState(preview.Before is null ? "현재 적용된 정책" : "변경 후", preview.After);
        if (edit.Action == "add-track")
        {
            output.WriteLine("새 트랙의 현재·미래 버전에 다운로드·실행 권한을 부여합니다.");
            output.WriteLine("업로드 권한은 별도 승인입니다.");
        }
        if (preview.Resumed) output.WriteLine("확인하면 이전에 승인한 변경을 재개합니다.");
        var effect = preview.Resumed ? "이전에 승인한 정책 변경을 이어서 완료합니다."
            : "표시된 PC의 주소와 트랙 정책에 미리보기 결과를 적용합니다.";
        if (!await prompt.ConfirmAsync(DescribeClientEdit(edit), edit.ClientId, effect, token)) return;
        await ClientEnrollment.ApplyClientEditAsync(settings, edit, preview.Confirmation);
        output.WriteLine($"등록 PC 정책 변경 완료 · {edit.ClientId}");
        await WriteCurrentClientAsync(edit.ClientId);
    }

    private static string DescribeClientEdit(ClientEnrollment.ClientPolicyEdit edit) => edit.Action switch
    {
        "set-address" => $"허용 IP/CIDR 전체 교체 {edit.Address}",
        "add-track" => $"트랙 추가 {edit.Track}",
        "remove-track" => $"트랙 제거 {edit.Track}",
        _ => throw new ArgumentException("Invalid registered PC action.")
    };

    private void WritePolicyState(string label, ClientEnrollment.ClientPolicyState state)
    {
        var releases = state.Grants.Select(grant => ClientEnrollment.ClientGrantTrack(grant) +
            (grant.Versions.Count == 0 ? " (전체 버전)" : $" ({string.Join(", ", grant.Versions)})"));
        output.WriteLine($"{label} | IP/CIDR {HumanText.Safe(string.Join(", ", state.Addresses))}");
        if (state.Grants.Count == 0) output.WriteLine("  다운로드·실행 · 없음");
        foreach (var release in releases) output.WriteLine("  다운로드·실행 · " + HumanText.Safe(release));
        if (state.UploadGrants.Count == 0) output.WriteLine("  업로드 · 없음");
        foreach (var grant in state.UploadGrants) output.WriteLine("  업로드 · " + HumanText.Safe(grant));
    }
}
