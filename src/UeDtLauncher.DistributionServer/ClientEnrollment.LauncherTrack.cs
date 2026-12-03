using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static partial class ClientEnrollment
{
    internal static async Task<int> AddLauncherTrackAsync(DistributionSettings settings, OperationsConsolePrompt prompt,
        TextWriter output, CancellationToken token, bool dryRun = false)
    {
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        var path = Path.GetFullPath(settings.PolicyPath);
        var preview = await PrepareAsync();
        output.WriteLine($"추가할 다운로드·실행 트랙 · {EnrollmentInputs.LauncherTrack}");
        foreach (var row in preview.Rows) output.WriteLine($"{HumanText.Safe(row.Id)} | {row.Status}");
        var count = preview.Edits.Count;
        output.WriteLine($"추가 대상 {count}대");
        if (dryRun || count == 0) return 0;
        if (!await prompt.ConfirmAsync("런처 트랙 일괄 추가", $"{count}대",
            "표시된 PC에 런처 다운로드·실행을 허용합니다.", token)) return 1;

        token.ThrowIfCancellationRequested();
        using var writer = store.LockWriter();
        var current = await PrepareAsync();
        if (current.Fingerprint != preview.Fingerprint)
            throw new EnrollmentInputException(["일괄 추가 대상 또는 권한이 바뀌었습니다. 다시 미리 본 뒤 확인하세요."]);
        var updated = Rewrite(current.Original, current.Edits);
        await ApplyAsync(new([], current.Original, updated), path, store.Credentials, writer, null);
        output.WriteLine($"런처 트랙 추가 완료 · {count}대");
        return 0;

        async Task<LauncherTrackPlan> PrepareAsync()
        {
            RequireNoClientPolicyChange(store.Root);
            var original = await ReadPolicyAsync(path);
            var clients = ParsePolicy(original).Clients.ToDictionary(row => row.Id, StringComparer.Ordinal);
            var snapshot = store.Authority.ReadSnapshot();
            var (keys, tokens, revoked) = CredentialAuthority.ClientInventory(snapshot);
            var registered = keys.Select(key => key.ClientId).Concat(tokens.Select(token => token.Client))
                .ToHashSet(StringComparer.Ordinal);
            var live = keys.Where(key => !key.Revoked).Select(key => key.ClientId)
                .Concat(tokens.Where(token => !token.Revoked).Select(token => token.Client)).ToHashSet(StringComparer.Ordinal);
            var ids = registered.Concat(revoked).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            var rows = new List<(string Id, string Status)>();
            var edits = new Dictionary<string, (ClientPolicyEdit, ClientPolicyState)>(StringComparer.Ordinal);
            foreach (var id in ids)
            {
                if (revoked.Contains(id) || !live.Contains(id)) rows.Add((id, "폐기됨 · 제외"));
                else if (!clients.TryGetValue(id, out var client)) rows.Add((id, "권한 정책 없음 · 제외"));
                else
                {
                    var edit = new ClientPolicyEdit(id, "add-track", Track: EnrollmentInputs.LauncherTrack);
                    var (after, changed) = EditPolicyState(PolicyState(client), edit);
                    if (changed) edits.Add(id, (edit, after));
                    rows.Add((id, changed ? "추가" : "이미 있음"));
                }
            }
            var fingerprint = AuthorityDocuments.Hash(JsonSerializer.SerializeToUtf8Bytes(new
            {
                Policy = AuthorityDocuments.Hash(original), Auth = snapshot.Head.Sha256["auth"],
                Revoked = revoked.Order(StringComparer.Ordinal).ToArray()
            }, JsonFiles.Options));
            return new(original, rows, edits, fingerprint);
        }
    }

    private sealed record LauncherTrackPlan(byte[] Original, List<(string Id, string Status)> Rows,
        Dictionary<string, (ClientPolicyEdit, ClientPolicyState)> Edits, string Fingerprint);
}
