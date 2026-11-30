using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UeDtLauncher.Distribution;

internal static partial class ClientEnrollment
{
    private static List<string> UploadScopes(IEnumerable<ReleaseGrant> grants) => grants
        .Select(row => CompiledClientAccess.UploadScope(row.ProjectId, row.Environment, row.Channel))
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    internal static async Task<object> UploadGrantsAsync(DistributionSettings settings, string action,
        string[] clientIds, bool dryRun, string? confirmation)
    {
        var path = Path.GetFullPath(settings.PolicyPath);
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        var credentials = new DistributionDeviceKeys(store);
        if (action == "list")
        {
            var policy = ParsePolicy(await ReadPolicyAsync(path));
            var now = DateTimeOffset.UtcNow;
            var active = credentials.List().Where(key => DistributionDeviceKeys.IsActive(key, now)).ToLookup(key => key.ClientId, StringComparer.Ordinal);
            return policy.Clients.Select(row => new { ClientId = row.Id, RegisteredKeys = active[row.Id].Count(),
                UploadGrants = row.UploadGrants ?? [], ReleaseGrants = row.Grants }).ToArray();
        }
        if (action is not ("grant" or "revoke") || clientIds.Length == 0 || dryRun == (confirmation is not null))
            throw new ArgumentException("Use client-upload list, or grant/revoke --client <id> [--client <id>] --dry-run or --confirm <fingerprint>.");
        var selected = clientIds.ToHashSet(StringComparer.Ordinal);
        if (selected.Count != clientIds.Length) throw new ArgumentException("Duplicate client ID.");
        foreach (var id in clientIds) ReleaseSidecar.Segment(id);

        async Task<(EnrollmentPlan Plan, string Fingerprint, object[] Clients)> Prepare()
        {
            RequireNoClientPolicyChange(store.Root);
            var original = await ReadPolicyAsync(path);
            var policy = ParsePolicy(original);
            var now = DateTimeOffset.UtcNow;
            var keys = credentials.List().Where(key => DistributionDeviceKeys.IsActive(key, now)).Select(key => key.ClientId).ToHashSet(StringComparer.Ordinal);
            var rows = policy.Clients.Where(row => selected.Contains(row.Id)).ToArray();
            if (rows.Length != selected.Count || action == "grant" && rows.Any(row => !keys.Contains(row.Id) || row.Grants.Count == 0))
                throw new EnrollmentInputException(["Each grant requires an existing client with an active key and a release grant."]);
            var replacements = rows.ToDictionary(row => row.Id,
                row => action == "grant" ? UploadScopes(row.Grants) : [], StringComparer.Ordinal);
            var updated = ReplaceUploadScopes(original, replacements);
            _ = ParsePolicy(updated);
            var changes = rows.OrderBy(row => row.Id, StringComparer.Ordinal).Select(row =>
                (object)new { ClientId = row.Id, Before = row.UploadGrants ?? [], After = replacements[row.Id] }).ToArray();
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                Path = path, Action = action, Clients = changes, Policy = Convert.ToHexString(SHA256.HashData(original))
            }))).ToLowerInvariant();
            var unchanged = rows.All(row => (row.UploadGrants ?? []).SequenceEqual(replacements[row.Id], StringComparer.Ordinal));
            return (new([], original, unchanged ? null : updated), fingerprint, changes);
        }

        if (dryRun)
        {
            var preview = await Prepare();
            return new { DryRun = true, preview.Fingerprint, preview.Clients };
        }
        using var writer = store.LockWriter();
        var plan = await Prepare();
        if (confirmation != plan.Fingerprint) throw new InvalidOperationException("Client policy preview changed. Preview again before applying.");
        if (plan.Plan.HasChanges) await ApplyAsync(plan.Plan, path, store.Credentials, writer, null);
        return new { DryRun = false, plan.Fingerprint, plan.Clients };
    }

    private static byte[] ReplaceUploadScopes(byte[] original, IReadOnlyDictionary<string, List<string>> replacements)
    {
        var json = JsonNode.Parse(original)!.AsObject();
        foreach (var node in json.Single(property => property.Key.Equals("clients", StringComparison.OrdinalIgnoreCase)).Value!.AsArray())
        {
            var client = node!.AsObject();
            var id = client.Single(property => property.Key.Equals("id", StringComparison.OrdinalIgnoreCase)).Value!.GetValue<string>();
            if (!replacements.TryGetValue(id, out var scopes)) continue;
            var existing = client.Where(property => property.Key.Equals("uploadGrants", StringComparison.OrdinalIgnoreCase))
                .Select(property => property.Key).ToArray();
            foreach (var key in existing) client.Remove(key);
            if (scopes.Count > 0) client["uploadGrants"] = JsonSerializer.SerializeToNode(scopes, JsonFiles.Options);
        }
        return JsonSerializer.SerializeToUtf8Bytes(json, JsonFiles.Options);
    }
}
