using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static partial class ClientEnrollment
{
    private const string LauncherBatchAction = "add-launcher-track";
    private const string AppBatchAction = "add-app-track";
    private const string InactiveLauncherTrackStatus = "폐기됨 · 제외";

    internal static async Task<int> AddLauncherTrackAsync(DistributionSettings settings, OperationsConsolePrompt prompt,
        TextWriter output, CancellationToken token, bool dryRun = false, TimeProvider? clock = null,
        Action? afterPolicyReplace = null, bool planJson = false, string? expectedPlan = null,
        string? appTrack = null, string[]? selected = null)
    {
        var track = appTrack ?? EnrollmentInputs.LauncherTrack;
        var action = appTrack is null ? LauncherBatchAction : AppBatchAction;
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        var path = Path.GetFullPath(settings.PolicyPath);
        var journal = SafePath.ResolveInsideChecked(store.Root, ClientPolicyJournal);
        var pending = await ReadPendingAsync();
        var preview = pending is null ? await PrepareAsync() : null;
        var rows = preview?.Rows ?? pending!.BatchClients!.Select(id => (Id: id, Status: "완료 대기")).ToList();
        var count = preview?.Edits.Count ?? pending!.BatchClients!.Length;
        var fingerprint = preview?.Fingerprint ??
            AuthorityDocuments.Hash(JsonSerializer.SerializeToUtf8Bytes(pending, JsonFiles.Options));
        if (expectedPlan is not null && expectedPlan != fingerprint) throw PreviewChanged();
        if (planJson)
        {
            var planRows = rows.Select(row => new { ClientId = row.Id, row.Status });
            var result = selected is null ? (object)new { Fingerprint = fingerprint, Count = count, Rows = planRows } : new
            {
                Fingerprint = fingerprint, Count = count, Rows = planRows,
                Preview = preview?.Edits.Select(row => new
                {
                    ClientId = row.Key, Before = preview.Before[row.Key], row.Value.After
                })
            };
            output.WriteLine(JsonSerializer.Serialize(result, JsonFiles.Options));
        }
        else
        {
            output.WriteLine($"추가할 다운로드·실행 트랙 · {EnrollmentInputs.LauncherTrack}");
            foreach (var row in rows)
                output.WriteLine($"{HumanText.Safe(row.Id)} | {(row.Status == InactiveLauncherTrackStatus ? "관리자 검토 대상 · 권한 추가 제외" : row.Status)}");
            output.WriteLine($"추가 대상 {count}대");
        }
        if (dryRun || count == 0) return 0;
        if (expectedPlan is null && !await prompt.ConfirmAsync("런처 트랙 일괄 추가", $"{count}대",
            "표시된 PC에 런처 다운로드·실행을 허용합니다.", token)) return 1;

        token.ThrowIfCancellationRequested();
        using var writer = store.LockWriter();
        var currentPending = await ReadPendingAsync();
        if (pending is not null)
        {
            if (currentPending is null || pending.Id != currentPending.Id || pending.Before != currentPending.Before ||
                pending.After != currentPending.After || !pending.BatchClients!.SequenceEqual(currentPending.BatchClients!, StringComparer.Ordinal))
                throw PreviewChanged();
            var original = await ReadPolicyAsync(path);
            if (RequirePendingPolicy(pending, original) == pending.Before)
                await ApplyPendingPolicy(pending, await PrepareAsync());
        }
        else
        {
            if (currentPending is not null) throw PreviewChanged();
            var current = await PrepareAsync();
            if (current.Fingerprint != preview!.Fingerprint) throw PreviewChanged();
            var updated = Rewrite(current.Original, current.Edits);
            var clients = current.Edits.Keys.ToArray();
            pending = new(Guid.NewGuid(), clients[0], action, null, HashPath(path),
                AuthorityDocuments.Hash(current.Original), AuthorityDocuments.Hash(updated), track, clients);
            AuthorityDisk.Write(journal, JsonSerializer.SerializeToUtf8Bytes(pending, JsonFiles.Options));
            await ApplyAsync(new([], current.Original, updated), path, store.Credentials, writer, null);
        }
        afterPolicyReplace?.Invoke();
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
        store.Credentials.CompleteTrackBatch(pending.BatchClients!, pending.Id, writer, track);
        RetireJournal();
        if (appTrack is null) output.WriteLine($"런처 트랙 추가 완료 · {count}대");
        return 0;

        async Task<ClientPolicyChange?> ReadPendingAsync()
        {
            if (!Path.Exists(journal)) return null;
            ClientPolicyChange change;
            try { change = await ReadClientPolicyChangeAsync(journal); }
            catch (IOException) when (!Path.Exists(journal)) { return null; }
            if (change.Action != action || change.Track != track || change.PolicyPathHash != HashPath(path) ||
                selected is not null && !change.BatchClients!.All(id => selected.Contains(id, StringComparer.Ordinal)))
                throw new ClientPolicyPendingException();
            return change;
        }

        async Task ApplyPendingPolicy(ClientPolicyChange change, LauncherTrackPlan current)
        {
            if (RequirePendingPolicy(change, current.Original) != change.Before) throw PreviewChanged();
            if (!current.Edits.Keys.SequenceEqual(change.BatchClients!, StringComparer.Ordinal))
            {
                RetireJournal();
                throw PreviewChanged();
            }
            var updated = Rewrite(current.Original, current.Edits);
            if (AuthorityDocuments.Hash(updated) != change.After) throw new IOException("Pending client policy fingerprint differs.");
            await ApplyAsync(new([], current.Original, updated), path, store.Credentials, writer, null);
        }

        void RetireJournal()
        {
            File.Delete(journal);
            AuthorityDisk.FlushDirectory(store.Root);
        }

        static EnrollmentInputException PreviewChanged() =>
            new(["일괄 추가 대상 또는 권한이 바뀌었습니다. 다시 미리 본 뒤 확인하세요."]);

        async Task<LauncherTrackPlan> PrepareAsync()
        {
            var original = await ReadPolicyAsync(path);
            var clients = ParsePolicy(original).Clients.ToDictionary(row => row.Id, StringComparer.Ordinal);
            var snapshot = store.Authority.ReadSnapshot();
            var (keys, tokens, revoked) = CredentialAuthority.ClientInventory(snapshot);
            var registered = keys.Select(key => key.ClientId).Concat(tokens.Select(token => token.Client))
                .ToHashSet(StringComparer.Ordinal);
            var live = keys.Where(key => !key.Revoked).Select(key => key.ClientId)
                .Concat(tokens.Where(token => !token.Revoked).Select(token => token.Client)).ToHashSet(StringComparer.Ordinal);
            var now = (clock ?? TimeProvider.System).GetUtcNow();
            var active = keys.Where(key => DistributionDeviceKeys.IsActive(key, now)).Select(key => key.ClientId)
                .Concat(tokens.Where(token => !token.Revoked && !CredentialLifecycle.IsExpired(token.ExpiresAtUtc, token.Expired, now))
                    .Select(token => token.Client)).ToHashSet(StringComparer.Ordinal);
            if (selected is not null && !selected.All(registered.Contains))
                throw new EnrollmentInputException(["등록 PC 목록이 바뀌었습니다. 다시 선택하세요."]);
            var ids = (selected ?? registered.Concat(revoked)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            var rows = new List<(string Id, string Status)>();
            var edits = new Dictionary<string, (ClientPolicyEdit, ClientPolicyState)>(StringComparer.Ordinal);
            var before = new Dictionary<string, ClientPolicyState>(StringComparer.Ordinal);
            foreach (var id in ids)
            {
                if (revoked.Contains(id) || !live.Contains(id)) rows.Add((id, InactiveLauncherTrackStatus));
                else if (!active.Contains(id)) rows.Add((id, "제외(만료)"));
                else if (!clients.TryGetValue(id, out var client)) rows.Add((id, "권한 정책 없음 · 제외"));
                else
                {
                    var edit = new ClientPolicyEdit(id, "add-track", Track: track);
                    before[id] = PolicyState(client);
                    var (after, changed) = EditPolicyState(before[id], edit);
                    if (changed) edits.Add(id, (edit, after));
                    rows.Add((id, changed ? "추가" : "이미 있음"));
                }
            }
            var policy = AuthorityDocuments.Hash(original);
            var auth = snapshot.Head.Sha256["auth"];
            var planRows = rows.Select(row => new { row.Id, row.Status });
            var binding = selected is null ? (object)new { Policy = policy, Auth = auth, Rows = planRows } : new
            {
                Policy = policy, Auth = auth, Track = track, Rows = planRows
            };
            var fingerprint = AuthorityDocuments.Hash(JsonSerializer.SerializeToUtf8Bytes(binding, JsonFiles.Options));
            return new(original, rows, edits, before, fingerprint);
        }
    }

    internal static async Task<JsonElement> AppTrackPlanAsync(DistributionSettings settings, string track, string[] selected,
        string? confirmation, CancellationToken token)
    {
        if (selected.Length == 0 || selected.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("등록 PC를 선택하세요.");
        var scope = NormalizePolicyEdit(new(selected[0], "add-track", Track: track)).Track!;
        var store = IntakeStore.OpenExistingReadOnly(settings);
        if (!store.Catalog.Snapshot().Releases.Any(row =>
            $"{row.Metadata.ProjectId}:{row.Metadata.Environment}:{row.Metadata.Channel}" == scope))
            throw new InvalidOperationException("게시된 트랙을 선택하세요.");
        using var output = new StringWriter();
        await AddLauncherTrackAsync(settings, new OperationsConsolePrompt(TextReader.Null, output), output, token,
            dryRun: confirmation is null, planJson: true, expectedPlan: confirmation, appTrack: scope, selected: selected);
        using var document = JsonDocument.Parse(output.ToString());
        return document.RootElement.Clone();
    }

    private sealed record LauncherTrackPlan(byte[] Original, List<(string Id, string Status)> Rows,
        Dictionary<string, (ClientPolicyEdit Edit, ClientPolicyState After)> Edits,
        Dictionary<string, ClientPolicyState> Before, string Fingerprint);
}
