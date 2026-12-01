using System.Globalization;

namespace UeDtLauncher.Distribution;

public sealed partial class OperationsConsole
{
    private async Task ManageRegisteredClientAsync(CancellationToken token)
    {
        var clients = (await ClientEnrollment.ListClientsAsync(settings)).GroupBy(row => row.ClientId, StringComparer.Ordinal).ToArray();
        if (clients.Length == 0)
        {
            output.WriteLine("등록된 PC가 없습니다.");
            return;
        }
        output.WriteLine("등록 PC 번호와 키 상태");
        for (var index = 0; index < clients.Length; index++)
        {
            var rows = clients[index];
            output.WriteLine($"{index + 1} | {rows.Key}" + (rows.First().ClientRevoked ? " | 폐기됨" : ""));
            ClientEnrollment.WriteClientTable(output, rows);
        }
        var answer = await PromptAsync("목록 번호 또는 id:<등록 ID> (빈 줄은 취소)", token);
        if (string.IsNullOrWhiteSpace(answer)) return;
        var choice = answer.Trim();
        IGrouping<string, ClientEnrollment.ClientRow>? selected = null;
        if (choice.StartsWith("id:", StringComparison.Ordinal))
            selected = clients.SingleOrDefault(row => row.Key == choice[3..]);
        else if (int.TryParse(choice, NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
                 number >= 1 && number <= clients.Length)
            selected = clients[number - 1];
        if (selected is null || selected.First().ClientRevoked)
        {
            output.WriteLine("폐기되지 않은 등록 PC를 선택하세요.");
            return;
        }

        var pending = await ClientEnrollment.PendingClientEditAsync(settings);
        ClientEnrollment.ClientPolicyEdit edit;
        if (pending is not null)
        {
            if (pending.ClientId != selected.Key || pending.Action == "revoke")
            {
                output.WriteLine($"진행 중인 변경이 있습니다. 원래 작업의 PC와 명령을 확인하세요. PC {pending.ClientId}");
                return;
            }
            edit = pending;
        }
        else
        {
            var action = await PromptAsync("1 허용 IP/CIDR 교체 | 2 트랙 추가 | 3 트랙 제거 (빈 줄은 취소)", token);
            switch (action)
            {
                case "1":
                    var address = await PromptAsync("현재 허용 주소 전체를 교체할 IP 또는 CIDR 하나 (빈 줄은 취소)", token);
                    if (string.IsNullOrWhiteSpace(address)) return;
                    edit = new(selected.Key, "set-address", Address: address.Trim());
                    break;
                case "2":
                case "3":
                    var verb = action == "2" ? "추가" : "제거";
                    var track = await PromptAsync($"{verb}할 트랙 project:environment:channel (빈 줄은 취소)", token);
                    if (string.IsNullOrWhiteSpace(track)) return;
                    edit = new(selected.Key, action == "2" ? "add-track" : "remove-track", Track: track.Trim());
                    break;
                default:
                    if (!string.IsNullOrWhiteSpace(action)) output.WriteLine("1~3 중 작업을 선택하세요.");
                    return;
            }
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
        output.WriteLine($"PC {edit.ClientId} | {DescribeClientEdit(edit)}");
        if (preview.Before is { } before) WritePolicyState("변경 전", before);
        WritePolicyState(preview.Before is null ? "현재 적용된 정책" : "변경 후", preview.After);
        if (edit.Action == "add-track")
            output.WriteLine("새 트랙의 현재·미래 버전에 다운로드·실행 권한을 부여합니다. 업로드 권한은 별도 승인입니다.");
        if (preview.Resumed) output.WriteLine("확인하면 이전에 승인한 변경을 재개합니다.");
        if (!await ConfirmAsync((preview.Resumed ? "RESUME " : "UPDATE ") + edit.ClientId, token)) return;
        await ClientEnrollment.ApplyClientEditAsync(settings, edit, preview.Confirmation);
        output.WriteLine($"등록 PC 정책 변경 완료 · {edit.ClientId}");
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
        output.WriteLine($"{label} | IP/CIDR {string.Join(", ", state.Addresses)} | 다운로드·실행 {string.Join(", ", releases)} | 업로드 {string.Join(", ", state.UploadGrants)}");
    }
}
