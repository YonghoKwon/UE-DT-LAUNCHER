using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal sealed class ClientPolicyPendingException()
    : InvalidOperationException("A client policy change is pending. Repeat the same client command to finish it.");

internal static partial class ClientEnrollment
{
    private const string ClientPolicyJournal = ".client-policy-change.json";

    private sealed record ClientPolicyChange(Guid Id, string ClientId, string Action, string? Address,
        string PolicyPathHash, string Before, string After);

    internal sealed record ClientRow(string ClientId, string? KeyId, IReadOnlyList<string> Addresses,
        IReadOnlyList<ReleaseGrant> Grants, IReadOnlyList<string> UploadGrants, bool HasUploadPermission,
        DateTimeOffset? RegisteredAtUtc, string? ExpiresAtUtc, bool Expired, bool KeyRevoked, bool ClientRevoked);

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
            var pending = JsonSerializer.Deserialize<ClientPolicyChange>(await ReadPolicyAsync(path), JsonFiles.Options);
            if (pending is null || pending.Id == Guid.Empty || string.IsNullOrWhiteSpace(pending.ClientId) ||
                pending.Action is not ("set-address" or "revoke") || !Digest(pending.Before) || !Digest(pending.After)) return 503;
            return pending.ClientId != client ? null : pending.Action == "revoke" ? 401 : 503;
        }
        catch (IOException) when (!Path.Exists(path)) { return null; } // A completed operation retired the journal.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        { return 503; }
    }

    internal static async Task<ClientRow[]> ListClientsAsync(DistributionSettings settings)
    {
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        using var lease = DistributionMaintenanceLease.Acquire(store.Root, false, create: false, openExistingLock: true);
        var snapshot = store.Authority.ReadSnapshot();
        var (keys, tokens, revoked) = CredentialAuthority.ClientInventory(snapshot);
        var policy = ParsePolicy(await ReadPolicyAsync(Path.GetFullPath(settings.PolicyPath)));
        var clients = policy.Clients.ToDictionary(row => row.Id, StringComparer.Ordinal);
        var dates = store.Authority.ReadAudit(snapshot).Where(row => row.Action == "device-key-added")
            .GroupBy(row => row.Job, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First().At, StringComparer.Ordinal);
        var clientKeys = keys.ToLookup(row => row.ClientId, StringComparer.Ordinal);
        var ids = clients.Keys.Concat(keys.Select(row => row.ClientId)).Concat(tokens.Select(row => row.Client))
            .Concat(revoked).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;
        return ids.SelectMany(id => clientKeys[id].OrderBy(key => key.KeyId, StringComparer.Ordinal).DefaultIfEmpty().Select(key =>
        {
            var row = clients.GetValueOrDefault(id);
            var inactive = revoked.Contains(id);
            var addresses = inactive ? [] : row?.Addresses ?? [];
            var grants = inactive ? [] : row?.Grants ?? [];
            var upload = inactive ? [] : row?.UploadGrants ?? [];
            var canUpload = settings.AuthenticationMode == "request-signature-v1" && settings.HttpUploads?.Enabled == true &&
                addresses.Count > 0 && key is not null && DistributionDeviceKeys.IsActive(key, now) &&
                grants.Any(grant => upload.Contains(CompiledClientAccess.UploadScope(grant.ProjectId, grant.Environment, grant.Channel), StringComparer.Ordinal));
            return new ClientRow(id, key?.KeyId, addresses, grants, upload, canUpload,
                key is not null && dates.TryGetValue(key.KeyId, out var date) ? date : null, key?.ExpiresAtUtc,
                key?.Expired == true || CredentialLifecycle.Due(key?.ExpiresAtUtc, now), key?.Revoked == true, inactive);
        })).ToArray();
    }

    internal static void WriteClientTable(TextWriter output, IEnumerable<ClientRow> rows)
    {
        output.WriteLine("ClientId | KeyId | IP/CIDR | Release grants | Upload | Registered UTC | Expires UTC | Status");
        foreach (var row in rows)
        {
            var grants = row.Grants.Select(grant => $"{grant.ProjectId}:{grant.Environment}:{grant.Channel}" +
                (grant.Versions.Count == 0 ? "" : " (" + string.Join(",", grant.Versions) + ")"));
            output.WriteLine(string.Join(" | ", row.ClientId, row.KeyId ?? "—", string.Join(",", row.Addresses),
                string.Join(", ", grants), row.HasUploadPermission ? "yes" : "no", row.RegisteredAtUtc?.ToString("O") ?? "—",
                row.ExpiresAtUtc ?? "—", row.ClientRevoked ? "client revoked" : row.KeyRevoked ? "key revoked" :
                row.Expired ? "expired" : row.KeyId is null ? "no key" : "registered"));
        }
    }

    internal static async Task<object> ChangeClientAsync(DistributionSettings settings, string action, string client, string? address,
        bool dryRun, Action? beforePolicyReplace = null, Action? afterPolicyReplace = null)
    {
        ReleaseSidecar.Segment(client);
        if (action == "set-address") address = CanonicalAddress(address ?? "");
        else if (action != "revoke" || address is not null) throw new ArgumentException("Invalid client operation.");
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        var path = Path.GetFullPath(settings.PolicyPath);
        var journal = SafePath.ResolveInsideChecked(store.Root, ClientPolicyJournal);
        if (dryRun)
        {
            RequireNoClientPolicyChange(store.Root);
            var preview = await Prepare();
            return new { DryRun = true, ClientId = client, Action = action, preview.Before, preview.After, preview.Changed };
        }

        using var writer = store.LockWriter();
        if (Path.Exists(journal))
        {
            var pending = JsonSerializer.Deserialize<ClientPolicyChange>(await ReadPolicyAsync(journal), JsonFiles.Options);
            if (pending is null || pending.Id == Guid.Empty || pending.ClientId != client || pending.Action != action ||
                pending.Address != address || pending.PolicyPathHash != HashPath(path) || !Digest(pending.Before) || !Digest(pending.After))
                throw new InvalidOperationException("A different or invalid client change is pending. Review the journal and repeat the original command.");
            await Complete(pending);
            return new { DryRun = false, ClientId = client, Action = action, Changed = true, Resumed = true };
        }

        var state = await Prepare();
        if (!state.Changed) return new { DryRun = false, ClientId = client, Action = action, Changed = false };
        var change = new ClientPolicyChange(Guid.NewGuid(), client, action, address, HashPath(path),
            AuthorityDocuments.Hash(state.Original), AuthorityDocuments.Hash(state.Updated));
        AuthorityDisk.Write(journal, JsonSerializer.SerializeToUtf8Bytes(change, JsonFiles.Options));
        await Complete(change);
        return new { DryRun = false, ClientId = client, Action = action, Changed = true };

        async Task<(byte[] Original, byte[] Updated, IReadOnlyList<string> Before, IReadOnlyList<string> After, bool Changed)> Prepare()
        {
            var original = await ReadPolicyAsync(path);
            var policy = ParsePolicy(original);
            var row = policy.Clients.SingleOrDefault(item => item.Id == client);
            var inventory = CredentialAuthority.ClientInventory(store.Authority.ReadSnapshot());
            var revoked = inventory.Revoked.Contains(client);
            if (row is null && !revoked && !inventory.Keys.Any(key => key.ClientId == client) && !inventory.Tokens.Any(token => token.Client == client))
                throw new InvalidDataException("Unknown client ID.");
            if (action == "set-address" && (revoked || row is null))
                throw new InvalidDataException("Address changes require a policy entry for a client that has not been permanently revoked.");
            var before = row?.Addresses ?? [];
            var after = action == "revoke" ? [] : new[] { address! };
            var rewrite = !before.SequenceEqual(after, StringComparer.Ordinal) ||
                action == "revoke" && ((row?.Grants.Count ?? 0) > 0 || (row?.UploadGrants?.Count ?? 0) > 0);
            if (revoked && rewrite) throw new InvalidOperationException("The client is permanently revoked. Review the stale policy entry.");
            return (original, rewrite ? Rewrite(original, client, after, action == "revoke") : original, before, after,
                rewrite || action == "revoke" && !revoked);
        }

        async Task Complete(ClientPolicyChange change)
        {
            var original = await ReadPolicyAsync(path);
            var hash = AuthorityDocuments.Hash(original);
            if (hash != change.Before && hash != change.After)
                throw new IOException("The access policy changed outside the pending client operation. Review it before resuming.");
            if (change.Action == "revoke") store.Credentials.CompleteClientChange(client, action, change.Id, writer);
            if (hash != change.After)
            {
                var updated = Rewrite(original, client, action == "revoke" ? [] : [address!], action == "revoke");
                if (AuthorityDocuments.Hash(updated) != change.After) throw new IOException("Pending client policy fingerprint differs.");
                await ApplyAsync(new([], original, updated), path, store.Credentials, writer, beforePolicyReplace);
            }
            afterPolicyReplace?.Invoke();
            AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
            if (change.Action == "set-address") store.Credentials.CompleteClientChange(client, action, change.Id, writer);
            File.Delete(journal);
            AuthorityDisk.FlushDirectory(store.Root);
        }
    }

    private static byte[] Rewrite(byte[] original, string client, IReadOnlyList<string> addresses, bool revoke)
    {
        var document = JsonNode.Parse(original)!.AsObject();
        foreach (var node in document.Single(property => property.Key.Equals("clients", StringComparison.OrdinalIgnoreCase)).Value!.AsArray())
        {
            var row = node!.AsObject();
            if (row.Single(property => property.Key.Equals("id", StringComparison.OrdinalIgnoreCase)).Value!.GetValue<string>() != client) continue;
            Replace("addresses", JsonSerializer.SerializeToNode(addresses));
            if (revoke)
            {
                Replace("grants", new JsonArray());
                Replace("uploadGrants", new JsonArray());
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
