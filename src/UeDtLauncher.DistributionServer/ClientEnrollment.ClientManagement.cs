using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal sealed class ClientPolicyPendingException()
    : InvalidOperationException("A client policy change is pending. Repeat the same client command to finish it.");

internal static partial class ClientEnrollment
{
    private const string ClientPolicyJournal = ".client-policy-change.json";

    private sealed record ClientPolicyChange(Guid Id, string ClientId, string Action, string? Address,
        string PolicyPathHash, string Before, string After, string? Track = null, string[]? BatchClients = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AuthBefore = null)
    {
        internal ClientPolicyEdit Edit => new(ClientId, Action, Address, Track);
        internal bool IsTrackBatch => Action is LauncherBatchAction or AppBatchAction;
        internal bool IsRevokeBatch => Action == RevokeBatchAction;
    }

    internal sealed record ClientPolicyEdit(string ClientId, string Action, string? Address = null, string? Track = null);
    internal sealed record ClientPolicyState(IReadOnlyList<string> Addresses, IReadOnlyList<ReleaseGrant> Grants,
        IReadOnlyList<string> UploadGrants);
    internal sealed record ClientPolicyPreview(ClientPolicyState? Before, ClientPolicyState After,
        bool Changed, string Confirmation, bool Resumed = false);
    private sealed record ClientPolicyPlan(byte[] Original, byte[] Updated, ClientPolicyPreview Preview);

    internal sealed record ClientRow(string ClientId, string? KeyId, IReadOnlyList<string> Addresses,
        IReadOnlyList<ReleaseGrant> Grants, IReadOnlyList<string> UploadGrants, bool HasUploadPermission,
        DateTimeOffset? RegisteredAtUtc, string? ExpiresAtUtc, bool Expired, bool KeyRevoked, bool ClientRevoked,
        DateTimeOffset? LastAccessAtUtc = null, string? LauncherVersion = null);

    internal static void RequireNoClientPolicyChange(string root)
    {
        if (Path.Exists(SafePath.ResolveInsideChecked(root, ClientPolicyJournal)))
            throw new ClientPolicyPendingException();
    }

    internal static async Task<int?> PendingClientStatusAsync(string root, string client)
    {
        var path = Path.Combine(root, ClientPolicyJournal);
        if (!Path.Exists(path)) return null;
        try
        {
            _ = SafePath.ResolveInsideChecked(root, ClientPolicyJournal);
            var pending = await ReadClientPolicyChangeAsync(path);
            var affected = pending.BatchClients?.Contains(client, StringComparer.Ordinal) ?? pending.ClientId == client;
            return !affected ? null : pending.Action is "revoke" or RevokeBatchAction ? 401 : 503;
        }
        catch (IOException) when (!Path.Exists(path)) { return null; } // A completed operation retired the journal.
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or
            UnauthorizedAccessException or JsonException or InvalidOperationException)
        { return 503; }
    }

    internal static async Task<ClientPolicyEdit?> PendingClientEditAsync(DistributionSettings settings)
    {
        var journal = SafePath.ResolveInsideChecked(Path.GetFullPath(settings.Root), ClientPolicyJournal);
        if (!Path.Exists(journal)) return null;
        try { return SingleClientEdit(await ReadClientPolicyChangeAsync(journal)); }
        catch (IOException) when (!Path.Exists(journal)) { return null; }
    }

    private static async Task<ClientPolicyChange> ReadClientPolicyChangeAsync(string path)
    {
        var pending = JsonSerializer.Deserialize<ClientPolicyChange>(await ReadPolicyAsync(path), JsonFiles.Options);
        if (pending is null || pending.Id == Guid.Empty || string.IsNullOrWhiteSpace(pending.ClientId) ||
            !Digest(pending.PolicyPathHash) || !Digest(pending.Before) || !Digest(pending.After) ||
            pending.AuthBefore is not null && (pending.Action != AppBatchAction || !Digest(pending.AuthBefore)) ||
            !ValidJournalEdit(pending))
            throw new InvalidDataException("Invalid client policy journal.");
        return pending;
    }

    private static bool ValidJournalEdit(ClientPolicyChange pending)
    {
        if (!pending.IsTrackBatch && !pending.IsRevokeBatch)
            return pending.BatchClients is null && NormalizePolicyEdit(pending.Edit) == pending.Edit;
        if (pending.BatchClients is not { Length: > 0 } clients || pending.ClientId != clients[0] ||
            pending.Address is not null ||
            (pending.IsTrackBatch ? (pending.Action == LauncherBatchAction
                ? pending.Track != EnrollmentInputs.LauncherTrack
                : pending.Track is null || NormalizePolicyEdit(pending.Edit with { Action = "add-track" }).Track != pending.Track)
                || pending.Before == pending.After
                : pending.Track is not null || clients.Length > MaxRevocationClients) ||
            !clients.SequenceEqual(clients.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), StringComparer.Ordinal))
            return false;
        foreach (var client in clients) ReleaseSidecar.Segment(client);
        return true;
    }

    private static ClientPolicyEdit SingleClientEdit(ClientPolicyChange pending) => pending.Action switch
    {
        AppBatchAction => throw new EnrollmentInputException(["앱 트랙 추가가 진행 중입니다. 같은 app grants 명령으로 재개하세요."]),
        LauncherBatchAction => throw new EnrollmentInputException(["런처 트랙 일괄 추가가 진행 중입니다. 콘솔 17에서 완료하세요."]),
        RevokeBatchAction => throw new EnrollmentInputException(["PC 폐기가 진행 중입니다. 같은 ID 목록으로 다시 실행하거나 콘솔 22에서 완료하세요."]),
        _ => pending.Edit
    };

    internal static async Task<ClientRow[]> ListClientsAsync(DistributionSettings settings)
    {
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        using var lease = DistributionMaintenanceLease.Acquire(store.Root, false, create: false, openExistingLock: true);
        var snapshot = store.Authority.ReadSnapshot();
        var audit = snapshot.Store.ReadAudit(snapshot).ToArray();
        return await ListClientsAsync(settings, CredentialAuthority.ClientInventory(snapshot, audit), audit, DateTimeOffset.UtcNow);
    }

    internal static async Task<string> GetEnrollmentNameStateAsync(DistributionSettings settings, string name)
    {
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        using var lease = DistributionMaintenanceLease.Acquire(store.Root, false, create: false, openExistingLock: true);
        RequireNoClientPolicyChange(store.Root);
        var snapshot = store.Authority.ReadSnapshot();
        var audit = snapshot.Store.ReadAudit(snapshot).ToArray();
        var inventory = CredentialAuthority.ClientInventory(snapshot, audit);
        var policy = ParsePolicy(await ReadPolicyAsync(Path.GetFullPath(settings.PolicyPath)));
        RequireNoClientPolicyChange(store.Root);
        if (store.Authority.ReadSnapshot().Head.HeadSha256 != snapshot.Head.HeadSha256)
            throw new EnrollmentInputException(["조회 중 등록 상태가 바뀌었습니다. 다시 확인하세요."]);
        bool Matches(string id) => id.Equals(name, StringComparison.OrdinalIgnoreCase);
        if (inventory.Revoked.Any(Matches)) return "폐기됨";
        return inventory.Keys.Any(key => Matches(key.ClientId)) || policy.Clients.Any(client => Matches(client.Id))
            ? "사용 중" : "사용 가능";
    }

    internal static async Task<ClientRow[]> ListClientsAsync(DistributionSettings settings,
        (RegisteredDeviceKey[] Keys, CredentialMetadata[] Tokens, HashSet<string> Revoked) inventory,
        IReadOnlyList<StoredAuthorityEvent> audit, DateTimeOffset now, AccessPolicy? loadedPolicy = null)
    {
        var (keys, tokens, revoked) = inventory;
        var policy = loadedPolicy ?? ParsePolicy(await ReadPolicyAsync(Path.GetFullPath(settings.PolicyPath)));
        var clients = policy.Clients.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var dates = audit.Where(row => row.Action == "device-key-added")
            .GroupBy(row => row.Job, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First().At, StringComparer.Ordinal);
        var clientKeys = keys.ToLookup(row => row.ClientId, StringComparer.Ordinal);
        var ids = clients.Keys.Concat(keys.Select(row => row.ClientId)).Concat(tokens.Select(row => row.Client))
            .Concat(revoked).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        return ids.SelectMany(id =>
        {
            var contact = ClientContacts.Read(settings.Root, id);
            var row = clients.GetValueOrDefault(id);
            var inactive = revoked.Contains(id);
            var addresses = inactive ? [] : row?.Addresses ?? [];
            var grants = inactive ? [] : row?.Grants ?? [];
            var upload = inactive ? [] : row?.UploadGrants ?? [];
            return clientKeys[id].OrderBy(key => key.KeyId, StringComparer.Ordinal).DefaultIfEmpty().Select(key =>
            {
                var canUpload = settings.AuthenticationMode == "request-signature-v1" && settings.HttpUploads?.Enabled == true &&
                addresses.Count > 0 && key is not null && DistributionDeviceKeys.IsActive(key, now) &&
                grants.Any(grant => upload.Contains(CompiledClientAccess.UploadScope(grant.ProjectId, grant.Environment, grant.Channel), StringComparer.Ordinal));
                return new ClientRow(id, key?.KeyId, addresses, grants, upload, canUpload,
                    key is not null && dates.TryGetValue(key.KeyId, out var date) ? date : null, key?.ExpiresAtUtc,
                    key is not null && CredentialLifecycle.IsExpired(key.ExpiresAtUtc, key.Expired, now), key?.Revoked == true, inactive,
                    contact?.AtUtc, contact?.LauncherVersion);
            });
        }).ToArray();
    }

    internal static void WriteClientTable(TextWriter output, IEnumerable<ClientRow> rows)
    {
        output.WriteLine("ClientId | KeyId | IP/CIDR | Release grants | 런처 트랙 | Upload | Registered UTC | Expires UTC | Status");
        foreach (var row in rows)
        {
            var grants = row.Grants.Select(grant => $"{grant.ProjectId}:{grant.Environment}:{grant.Channel}" +
                (grant.Versions.Count == 0 ? "" : " (" + string.Join(",", grant.Versions) + ")"));
            var launcher = row.Grants.Where(grant => ClientGrantTrack(grant) == EnrollmentInputs.LauncherTrack).ToArray();
            var launcherStatus = launcher.Any(grant => grant.Versions.Count == 0) ? "있음" :
                launcher.Length != 0 ? "버전 제한" : "없음";
            output.WriteLine(string.Join(" | ", row.ClientId, row.KeyId ?? "—", string.Join(",", row.Addresses),
                string.Join(", ", grants), launcherStatus, row.HasUploadPermission ? "yes" : "no", row.RegisteredAtUtc?.ToString("O") ?? "—",
                row.ExpiresAtUtc ?? "—", row.ClientRevoked ? "client revoked" : row.KeyRevoked ? "key revoked" :
                row.Expired ? "expired" : row.KeyId is null ? "no key" : "registered"));
        }
    }

    internal static async Task<object> ChangeClientAsync(DistributionSettings settings, string action, string client, string? address,
        bool dryRun, Action? beforePolicyReplace = null, Action? afterPolicyReplace = null)
    {
        var preview = await RunClientPolicyEditAsync(settings, new(client, action, address), dryRun,
            legacy: true, beforePolicyReplace: beforePolicyReplace, afterPolicyReplace: afterPolicyReplace);
        if (dryRun)
            return new { DryRun = true, ClientId = client, Action = action, Before = preview.Before!.Addresses,
                After = preview.After.Addresses, preview.Changed };
        if (preview.Resumed) return new { DryRun = false, ClientId = client, Action = action, Changed = true, Resumed = true };
        return new { DryRun = false, ClientId = client, Action = action, preview.Changed };
    }

    internal static Task<ClientPolicyPreview> PreviewClientEditAsync(DistributionSettings settings, ClientPolicyEdit edit) =>
        RunClientPolicyEditAsync(settings, edit, true);

    internal static Task<ClientPolicyPreview> ApplyClientEditAsync(DistributionSettings settings, ClientPolicyEdit edit,
        string confirmation, Action? beforePolicyReplace = null, Action? afterPolicyReplace = null) =>
        RunClientPolicyEditAsync(settings, edit, false, confirmation,
            beforePolicyReplace: beforePolicyReplace, afterPolicyReplace: afterPolicyReplace);

    private static async Task<ClientPolicyPreview> RunClientPolicyEditAsync(DistributionSettings settings, ClientPolicyEdit input,
        bool dryRun, string? confirmation = null, bool legacy = false, Action? beforePolicyReplace = null,
        Action? afterPolicyReplace = null)
    {
        var edit = NormalizePolicyEdit(input);
        var client = edit.ClientId;
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        var path = Path.GetFullPath(settings.PolicyPath);
        var journal = SafePath.ResolveInsideChecked(store.Root, ClientPolicyJournal);
        if (dryRun)
        {
            if (legacy) RequireNoClientPolicyChange(store.Root);
            if (Path.Exists(journal))
                return await PreviewPending(await ReadClientPolicyChangeAsync(journal));
            return (await Prepare()).Preview;
        }

        using var writer = store.LockWriter();
        if (Path.Exists(journal))
        {
            var pending = await ReadClientPolicyChangeAsync(journal);
            var preview = await PreviewPending(pending);
            RequireConfirmation(preview);
            await Complete(pending);
            return preview;
        }

        var plan = await Prepare();
        RequireConfirmation(plan.Preview);
        if (!plan.Preview.Changed) return plan.Preview;
        var change = new ClientPolicyChange(Guid.NewGuid(), client, edit.Action, edit.Address, HashPath(path),
            AuthorityDocuments.Hash(plan.Original), AuthorityDocuments.Hash(plan.Updated), edit.Track);
        AuthorityDisk.Write(journal, JsonSerializer.SerializeToUtf8Bytes(change, JsonFiles.Options));
        await Complete(change);
        return plan.Preview;

        void RequireConfirmation(ClientPolicyPreview preview)
        {
            if (!legacy && preview.Confirmation != confirmation)
                throw new EnrollmentInputException(["등록 PC 변경 미리보기가 바뀌었습니다. 다시 미리 본 뒤 확인하세요."]);
        }

        async Task<ClientPolicyPlan> Prepare()
        {
            var original = await ReadPolicyAsync(path);
            var policy = ParsePolicy(original);
            var row = policy.Clients.SingleOrDefault(item => item.Id == client);
            var snapshot = store.Authority.ReadSnapshot();
            var audit = snapshot.Store.ReadAudit(snapshot).ToArray();
            var inventory = CredentialAuthority.ClientInventory(snapshot, audit);
            var keys = inventory.Keys.Where(key => key.ClientId == client).ToArray();
            var tokens = inventory.Tokens.Where(token => token.Client == client).ToArray();
            var revoked = inventory.Revoked.Contains(client);
            if (row is null && !revoked && keys.Length == 0 && tokens.Length == 0)
                throw new InvalidDataException("Unknown client ID.");
            if (legacy && edit.Action == "set-address" && (revoked || row is null))
                throw new InvalidDataException("Address changes require a policy entry for a client that has not been permanently revoked.");
            if (edit.Action != "revoke" && (revoked || row is null))
                throw new EnrollmentInputException(["변경하려면 폐기되지 않은 PC의 권한 정책이 필요합니다."]);
            var before = PolicyState(row);
            var (after, rewrite) = EditPolicyState(before, edit);
            if (revoked && rewrite) throw new InvalidOperationException("The client is permanently revoked. Review the stale policy entry.");
            var updated = rewrite ? Rewrite(original, edit, after) : original;
            var lastPolicyEdit = audit.LastOrDefault(row =>
                row.Job.StartsWith(client + "/", StringComparison.Ordinal) &&
                row.Action is "client-address-changed" or "client-track-added" or "client-track-removed" or "client-revoked")?.Job;
            var fingerprint = AuthorityDocuments.Hash(JsonSerializer.SerializeToUtf8Bytes(new
            {
                store.Root, Path = path, Edit = edit, Keys = keys, Tokens = tokens, LastPolicyEdit = lastPolicyEdit,
                Before = AuthorityDocuments.Hash(original), After = AuthorityDocuments.Hash(updated)
            }, JsonFiles.Options));
            return new(original, updated, new(before, after, rewrite || edit.Action == "revoke" && !revoked, fingerprint));
        }

        async Task<ClientPolicyPreview> PreviewPending(ClientPolicyChange pending)
        {
            if (SingleClientEdit(pending) != edit || pending.PolicyPathHash != HashPath(path))
            {
                if (legacy) throw new ClientPolicyPendingException();
                throw new EnrollmentInputException(["다른 등록 PC 변경이 진행 중입니다. 원래 작업을 먼저 완료하세요."]);
            }
            var current = await ReadPolicyAsync(path);
            var hash = RequirePendingPolicy(pending, current);
            var state = PolicyState(ParsePolicy(current).Clients.SingleOrDefault(item => item.Id == client));
            var fingerprint = AuthorityDocuments.Hash(JsonSerializer.SerializeToUtf8Bytes(pending, JsonFiles.Options));
            if (hash == pending.After) return new(null, state, true, fingerprint, Resumed: true);
            var after = EditPolicyState(state, edit).State;
            if (AuthorityDocuments.Hash(Rewrite(current, edit, after)) != pending.After)
                throw new IOException("Pending client policy fingerprint differs.");
            return new(state, after, true, fingerprint, Resumed: true);
        }

        async Task Complete(ClientPolicyChange change)
        {
            var original = await ReadPolicyAsync(path);
            var hash = RequirePendingPolicy(change, original);
            if (change.Action == "revoke") store.Credentials.CompleteClientChange(client, edit.Action, change.Id, writer);
            if (hash != change.After)
            {
                var row = ParsePolicy(original).Clients.SingleOrDefault(item => item.Id == client);
                var updated = Rewrite(original, edit, EditPolicyState(PolicyState(row), edit).State);
                if (AuthorityDocuments.Hash(updated) != change.After) throw new IOException("Pending client policy fingerprint differs.");
                await ApplyAsync(new([], original, updated), path, store.Credentials, writer, beforePolicyReplace);
            }
            afterPolicyReplace?.Invoke();
            AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
            if (change.Action != "revoke") store.Credentials.CompleteClientChange(client, edit.Action, change.Id, writer, edit.Track);
            File.Delete(journal);
            AuthorityDisk.FlushDirectory(store.Root);
        }
    }

    private static ClientPolicyEdit NormalizePolicyEdit(ClientPolicyEdit edit)
    {
        ReleaseSidecar.Segment(edit.ClientId);
        switch (edit.Action)
        {
            case "set-address" when edit.Track is null:
                return edit with { Address = CanonicalAddress(edit.Address ?? "") };
            case "add-track" or "remove-track" when edit.Address is null && edit.Track is not null:
                _ = EnrollmentInputs.ParseGrant(edit.Track);
                return edit;
            case "revoke" when edit.Address is null && edit.Track is null:
                return edit;
            default:
                throw new ArgumentException("Invalid client operation.");
        }
    }

    private static string RequirePendingPolicy(ClientPolicyChange change, byte[] current)
    {
        var hash = AuthorityDocuments.Hash(current);
        if (hash != change.Before && hash != change.After)
            throw new EnrollmentInputException(["진행 중인 작업 바깥에서 접근 정책이 변경되었습니다. 복구 전에 정책을 확인하세요."]);
        return hash;
    }

    private static ClientPolicyState PolicyState(ClientAccess? row) =>
        new(row?.Addresses ?? [], row?.Grants ?? [], row?.UploadGrants ?? []);

    private static (ClientPolicyState State, bool Changed) EditPolicyState(ClientPolicyState before, ClientPolicyEdit edit)
    {
        if (edit.Action == "set-address")
        {
            var addresses = new[] { edit.Address! };
            return (before with { Addresses = addresses }, !before.Addresses.SequenceEqual(addresses, StringComparer.Ordinal));
        }
        if (edit.Action == "revoke")
            return (PolicyState(null), before.Addresses.Count > 0 || before.Grants.Count > 0 || before.UploadGrants.Count > 0);

        var track = edit.Track!;
        var exists = before.Grants.Any(grant => ClientGrantTrack(grant) == track);
        var scope = "upload:" + track;
        if (edit.Action == "add-track")
        {
            if (exists) return (before, false);
            if (before.UploadGrants.Contains(scope, StringComparer.Ordinal))
                throw new EnrollmentInputException(["이 트랙의 업로드 권한이 정책에 남아 있습니다. 다운로드 추가 전에 별도 업로드 정책을 정리하세요."]);
            return (before with { Grants = [.. before.Grants, EnrollmentInputs.ParseGrant(track)] }, true);
        }
        if (!exists) return (before, false);
        return (before with
        {
            Grants = before.Grants.Where(grant => ClientGrantTrack(grant) != track).ToArray(),
            UploadGrants = before.UploadGrants.Where(value => value != scope).ToArray()
        }, true);
    }

    internal static string ClientGrantTrack(ReleaseGrant grant) =>
        $"{grant.ProjectId}:{grant.Environment}:{grant.Channel}";

    private static byte[] Rewrite(byte[] original, ClientPolicyEdit edit, ClientPolicyState after) =>
        Rewrite(original, new Dictionary<string, (ClientPolicyEdit, ClientPolicyState)>(StringComparer.Ordinal)
        {
            [edit.ClientId] = (edit, after)
        });

    private static byte[] Rewrite(byte[] original, IReadOnlyDictionary<string, (ClientPolicyEdit Edit, ClientPolicyState After)> edits)
    {
        var document = JsonNode.Parse(original)!.AsObject();
        foreach (var node in document.Single(property => property.Key.Equals("clients", StringComparison.OrdinalIgnoreCase)).Value!.AsArray())
        {
            var row = node!.AsObject();
            var id = row.Single(property => property.Key.Equals("id", StringComparison.OrdinalIgnoreCase)).Value!.GetValue<string>();
            if (!edits.TryGetValue(id, out var change)) continue;
            var (edit, after) = change;
            if (edit.Action is "set-address" or "revoke")
                Replace("addresses", JsonSerializer.SerializeToNode(after.Addresses));
            if (edit.Action == "revoke")
            {
                Replace("grants", new JsonArray());
                Replace("uploadGrants", new JsonArray());
            }
            if (edit.Action is "add-track" or "remove-track")
            {
                var grants = row.SingleOrDefault(property => property.Key.Equals("grants", StringComparison.OrdinalIgnoreCase)).Value as JsonArray;
                if (edit.Action == "add-track")
                {
                    if (grants is null)
                    {
                        grants = new JsonArray();
                        Replace("grants", grants);
                    }
                    grants.Add(JsonSerializer.SerializeToNode(after.Grants[^1], JsonFiles.Options));
                }
                else
                {
                    if (grants is null) throw new InvalidDataException("Missing grants for track removal.");
                    for (var index = grants.Count - 1; index >= 0; index--)
                    {
                        var grant = grants[index].Deserialize<ReleaseGrant>(JsonFiles.Options)!;
                        if (ClientGrantTrack(grant) == edit.Track) grants.RemoveAt(index);
                    }
                    var uploads = row.SingleOrDefault(property => property.Key.Equals("uploadGrants", StringComparison.OrdinalIgnoreCase)).Value as JsonArray;
                    var removed = uploads?.SingleOrDefault(scope => scope!.GetValue<string>() == "upload:" + edit.Track);
                    if (removed is not null) uploads!.Remove(removed);
                }
            }
            void Replace(string field, JsonNode? value)
            {
                var aliases = row.Where(property => property.Key.Equals(field, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (aliases.Length > 1) throw new InvalidDataException("Duplicate client policy field.");
                row[aliases.Length == 1 ? aliases[0].Key : field] = value;
            }
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonFiles.Options);
        _ = ParsePolicy(bytes);
        return bytes;
    }

    private static string CanonicalAddress(string address)
    {
        if (address.Contains('/'))
        {
            if (IPNetwork.TryParse(address, out var network) && network.ToString() == address) return address;
        }
        else if (IPAddress.TryParse(address, out var ip) && ip.ToString() == address && ip.ScopeIdOrZero() == 0) return address;
        throw new ArgumentException("Use a canonical IP address or network CIDR.");
    }

    private static long ScopeIdOrZero(this IPAddress address) => address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? address.ScopeId : 0;
    private static string HashPath(string path) => AuthorityDocuments.Hash(System.Text.Encoding.UTF8.GetBytes(path));
    private static bool Digest(string value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
