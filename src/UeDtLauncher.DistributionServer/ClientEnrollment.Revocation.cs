using System.Net;
using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static partial class ClientEnrollment
{
    private const string RevokeBatchAction = "revoke-batch";
    private const int MaxRevocationClients = 100;
    private static readonly TimeSpan StaleAfter = TimeSpan.FromDays(30);
    private static readonly TimeSpan RecentWithin = TimeSpan.FromDays(7);

    internal static void WriteClientSummary(TextWriter output, IEnumerable<ClientRow> rows)
    {
        output.WriteLine("ID | 상태 | 런처 권한 | 마지막 접속 UTC | 런처 버전");
        foreach (var row in rows.DistinctBy(row => row.ClientId))
        {
            var grants = row.Grants.Where(grant => ClientGrantTrack(grant) == EnrollmentInputs.LauncherTrack).ToArray();
            var launcher = grants.Any(grant => grant.Versions.Count == 0) ? "있음" :
                grants.Length > 0 ? "버전 제한" : "없음";
            output.WriteLine($"{HumanText.Safe(row.ClientId)} | {(row.ClientRevoked ? "폐기" : "사용 중")} | {launcher} | " +
                $"{row.LastAccessAtUtc?.ToUniversalTime().ToString("O") ?? "미확인"} | {row.LauncherVersion ?? "미확인"}");
        }
    }

    internal static bool IsStale(ClientRow row, DateTimeOffset now) => row.LastAccessAtUtc is { } last && now - last >= StaleAfter;

    internal static void WriteStaleClients(TextWriter output, ClientRow[] rows, DateTimeOffset now)
    {
        var active = rows.Where(row => !row.ClientRevoked).GroupBy(row => row.ClientId, StringComparer.Ordinal).ToArray();
        // Shared individual addresses are a hint. A CIDR or a common NAT cannot identify a PC.
        var byAddress = active.SelectMany(group => group.First().Addresses.Select(IndividualAddress)
            .OfType<IPAddress>().Select(address => (Address: address, Id: group.Key)))
            .ToLookup(row => row.Address, row => row.Id);
        output.WriteLine("ID | 점검 이유 | 마지막 접속 UTC | 런처 버전 | 같은 IP 등록 후보");
        foreach (var group in active)
        {
            var row = group.First();
            var matches = row.Addresses.Select(IndividualAddress).OfType<IPAddress>()
                .SelectMany(address => byAddress[address]).Where(id => id != row.ClientId)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            if (!IsStale(row, now) && row.LastAccessAtUtc is not null && matches.Length == 0) continue;
            var reason = IsStale(row, now) ? "30일 이상 접속 없음" : row.LastAccessAtUtc is null ? "접속 기록 미확인" : "같은 IP";
            output.WriteLine($"{HumanText.Safe(row.ClientId)} | {reason} | " +
                $"{row.LastAccessAtUtc?.ToUniversalTime().ToString("O") ?? "미확인"} | {row.LauncherVersion ?? "미확인"} | " +
                HumanText.Safe(string.Join(", ", matches)));
        }
        output.WriteLine("표시된 등록은 관리자 검토 대상입니다. 같은 IP는 등록 정보를 대조할 때 참고하세요.");
    }

    private static IPAddress? IndividualAddress(string value)
    {
        if (!IPAddress.TryParse(value, out var address))
        {
            if (!IPNetwork.TryParse(value, out var network) ||
                network.PrefixLength != (network.BaseAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128))
                return null;
            address = network.BaseAddress;
        }
        return address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }

    internal static async Task<int> RevokeClientsAsync(DistributionSettings settings, string selection,
        OperationsConsolePrompt prompt, TextWriter output, bool dryRun, bool interactive, CancellationToken token,
        Action? afterAuthorityCommit = null)
    {
        var requested = selection.Split(',', StringSplitOptions.TrimEntries).Order(StringComparer.Ordinal).ToArray();
        if (requested.Length > MaxRevocationClients || requested.Distinct(StringComparer.Ordinal).Count() != requested.Length)
            throw new EnrollmentInputException(["서로 다른 등록 ID를 최대 100개까지 입력하세요."]);
        try { foreach (var id in requested) ReleaseSidecar.Segment(id); }
        catch (InvalidDataException)
        { throw new EnrollmentInputException(["등록 ID 형식을 확인하세요. 여러 ID는 쉼표로 구분합니다."]); }
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        var path = Path.GetFullPath(settings.PolicyPath);
        var journal = SafePath.ResolveInsideChecked(store.Root, ClientPolicyJournal);
        var preview = await PrepareAsync();
        output.WriteLine("등록 PC 폐기 미리보기");
        WriteClientSummary(output, preview.Rows);
        if (preview.Targets.Length == 0)
        {
            output.WriteLine("모두 폐기 상태입니다.");
            return 0;
        }
        if (preview.Pending is not null) output.WriteLine("진행 중인 폐기를 이어서 완료합니다.");
        var now = DateTimeOffset.UtcNow;
        foreach (var row in preview.Rows.Where(row => preview.Targets.Contains(row.ClientId, StringComparer.Ordinal)))
        {
            if (row.LastAccessAtUtc is { } last && now - last < RecentWithin)
                prompt.Warning($"{HumanText.Safe(row.ClientId)} · 최근 7일 안에 접속했습니다. 현재 사용 여부를 확인하세요.");
            if (row.LastAccessAtUtc is null)
                prompt.Warning($"{HumanText.Safe(row.ClientId)} · 접속 이력이 없습니다. 실제 PC에서 등록 ID를 확인하세요.");
        }
        if (dryRun) return 0;
        if (!interactive) throw new EnrollmentInputException(["폐기하려면 대화형 터미널에서 등록 ID를 다시 입력하세요."]);
        output.WriteLine("폐기하면 접속이 영구 차단됩니다. 표시된 ID를 쉼표로 이어서 다시 입력하세요.");
        output.WriteLine(string.Join(",", preview.Targets));
        if ((await prompt.ReadAsync(token))?.Trim() != string.Join(",", preview.Targets))
        {
            output.WriteLine("폐기를 취소했습니다.");
            return 1;
        }

        token.ThrowIfCancellationRequested();
        using var writer = store.LockWriter();
        var current = await PrepareAsync();
        if (current.Fingerprint != preview.Fingerprint)
            throw new EnrollmentInputException(["등록 상태나 최근 접속 기록이 바뀌었습니다. 다시 미리 보고 확인하세요."]);
        var change = current.Pending;
        if (change is null)
        {
            change = new(Guid.NewGuid(), current.Targets[0], RevokeBatchAction, null, HashPath(path),
                AuthorityDocuments.Hash(current.Original), AuthorityDocuments.Hash(current.Updated), BatchClients: current.Targets);
            AuthorityDisk.Write(journal, JsonSerializer.SerializeToUtf8Bytes(change, JsonFiles.Options));
        }
        store.Credentials.CompleteRevocationBatch(current.Targets, change.Id, writer);
        afterAuthorityCommit?.Invoke();
        if (!current.Original.AsSpan().SequenceEqual(current.Updated))
            await ApplyAsync(new([], current.Original, current.Updated), path, store.Credentials, writer, null);
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
        File.Delete(journal);
        AuthorityDisk.FlushDirectory(store.Root);
        output.WriteLine($"등록 PC 폐기 완료 · {current.Targets.Length}대");
        return 0;

        async Task<RevocationPlan> PrepareAsync()
        {
            var pending = Path.Exists(journal) ? await ReadClientPolicyChangeAsync(journal) : null;
            var previousTargets = pending?.Action switch
            {
                RevokeBatchAction => pending.BatchClients,
                "revoke" => [pending.ClientId],
                _ => null
            };
            if (pending is not null && (pending.PolicyPathHash != HashPath(path) || previousTargets is null ||
                    !previousTargets.All(id => requested.Contains(id, StringComparer.Ordinal))))
                throw new ClientPolicyPendingException();
            var original = await ReadPolicyAsync(path);
            var policy = ParsePolicy(original);
            var snapshot = store.Authority.ReadSnapshot();
            var audit = snapshot.Store.ReadAudit(snapshot).ToArray();
            var inventory = CredentialAuthority.ClientInventory(snapshot, audit);
            var rows = (await ListClientsAsync(settings, inventory, audit, DateTimeOffset.UtcNow, policy))
                .Where(row => requested.Contains(row.ClientId, StringComparer.Ordinal)).DistinctBy(row => row.ClientId).ToArray();
            var missing = requested.Except(rows.Select(row => row.ClientId), StringComparer.Ordinal).ToArray();
            if (missing.Length != 0)
                throw new EnrollmentInputException(["등록 목록에 없는 ID · " + HumanText.Safe(string.Join(", ", missing))]);
            if (previousTargets is not null && rows.Any(row => !row.ClientRevoked && !previousTargets.Contains(row.ClientId, StringComparer.Ordinal)))
                throw new ClientPolicyPendingException();
            var inconsistent = policy.Clients.Where(row => requested.Contains(row.Id, StringComparer.Ordinal) &&
                inventory.Revoked.Contains(row.Id) && previousTargets?.Contains(row.Id, StringComparer.Ordinal) != true &&
                EditPolicyState(PolicyState(row), new(row.Id, "revoke")).Changed).Select(row => row.Id).ToArray();
            if (inconsistent.Length > 0)
                throw new EnrollmentInputException(["폐기 상태와 접근 정책이 일치하지 않습니다. 관리자 검토 대상 · " +
                    HumanText.Safe(string.Join(", ", inconsistent))]);
            var targets = previousTargets ?? rows.Where(row => !row.ClientRevoked).Select(row => row.ClientId).ToArray();
            var expected = pending is null ? null : RequirePendingPolicy(pending, original);
            var edits = new Dictionary<string, (ClientPolicyEdit, ClientPolicyState)>(StringComparer.Ordinal);
            if (pending is null || expected != pending.After)
            {
                foreach (var row in policy.Clients.Where(row => targets.Contains(row.Id, StringComparer.Ordinal)))
                {
                    var edit = new ClientPolicyEdit(row.Id, "revoke");
                    var (after, rewrite) = EditPolicyState(PolicyState(row), edit);
                    if (rewrite) edits.Add(row.Id, (edit, after));
                }
            }
            var updated = edits.Count > 0 ? Rewrite(original, edits) : original;
            var policyHash = AuthorityDocuments.Hash(original);
            var updatedHash = AuthorityDocuments.Hash(updated);
            if (pending is not null && updatedHash != pending.After)
                throw new InvalidDataException("Pending revocation no longer matches the recorded policy.");
            var targetIds = targets.ToHashSet(StringComparer.Ordinal);
            var fingerprint = AuthorityDocuments.Hash(JsonSerializer.SerializeToUtf8Bytes(new
            {
                Policy = policyHash, Updated = updatedHash, Pending = pending, Targets = targets,
                Keys = inventory.Keys.Where(key => targetIds.Contains(key.ClientId)),
                Tokens = inventory.Tokens.Where(credential => targetIds.Contains(credential.Client)),
                Access = rows.Select(row => new { row.LastAccessAtUtc, row.LauncherVersion, row.ClientRevoked })
            }, JsonFiles.Options));
            return new(original, updated, targets, rows, pending, fingerprint);
        }
    }

    internal static void WriteRevocationFailure(TextWriter output, Exception error, bool details)
    {
        var (code, message) = error switch
        {
            ClientPolicyPendingException => ("pending", "진행 중인 PC 변경이 있습니다. 원래 명령과 ID를 확인하세요."),
            AuthorityRootException => ("authority", "등록 저장소를 열 수 없습니다. 서버 설정의 root, 파일시스템과 저장소 상태를 확인하세요."),
            InvalidDataException => ("invalid-state", "등록 저장소 또는 접근 정책에 읽을 수 없는 데이터가 있습니다. overview와 client list로 상태를 확인하세요."),
            System.Text.Json.JsonException => ("invalid-json", "서버 설정 또는 접근 정책의 JSON 형식을 확인하세요."),
            UnauthorizedAccessException => ("access", "서버 운영 계정의 저장소와 접근 정책 권한을 확인하세요."),
            ArgumentException => ("input", "등록 ID와 옵션을 확인하세요. client revoke --help에서 사용법을 볼 수 있습니다."),
            IOException => ("storage", "저장소나 접근 정책을 열거나 저장할 수 없습니다. 파일, 공간, 실행 중인 변경을 확인하세요."),
            _ => ("state", "폐기 준비 또는 저장을 완료하지 못했습니다. client list로 상태를 확인하세요.")
        };
        output.WriteLine($"ERROR [client-revoke-{code}] {message}");
        if (details)
            output.WriteLine("오류 형식 · " + (error is AuthorityRootException root ? $"{error.GetType().Name}/{root.Kind}" : error.GetType().Name));
    }

    private sealed record RevocationPlan(byte[] Original, byte[] Updated, string[] Targets, ClientRow[] Rows,
        ClientPolicyChange? Pending, string Fingerprint);
}
