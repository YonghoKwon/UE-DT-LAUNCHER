using System.Text.Json;
using System.Text.Json.Serialization;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal sealed class CredentialAuthority(AuthorityStore store)
{
    internal static readonly AsyncLocal<AuthoritySnapshot?> RequestSnapshot = new();

    internal CredentialMetadata? FindToken(string hash) =>
        Read().Tokens.Find(token => token.Hash == hash)?.Metadata;

    internal RegisteredDeviceKey? FindDeviceKey(string keyId) =>
        Read().DeviceKeys.Find(key => key.KeyId == keyId)?.Registration;

    internal IReadOnlyList<CredentialMetadata> ListTokens() => Read().Tokens.Select(token => token.Metadata).ToArray();

    internal IReadOnlyList<RegisteredDeviceKey> ListDeviceKeys() => Read().DeviceKeys
        .OrderBy(key => key.KeyId, StringComparer.Ordinal).Select(key => key.Registration).ToArray();

    internal HashSet<string> RevokedClients() => RevokedClients(store.ReadSnapshot());

    internal static (RegisteredDeviceKey[] Keys, CredentialMetadata[] Tokens, HashSet<string> Revoked) ClientInventory(
        AuthoritySnapshot snapshot, IReadOnlyList<StoredAuthorityEvent>? audit = null)
    {
        var document = Read(snapshot);
        return (document.DeviceKeys.Select(key => key.Registration).ToArray(),
            document.Tokens.Select(token => token.Metadata).ToArray(), audit is null ? RevokedClients(snapshot) : RevokedClients(audit));
    }

    private static HashSet<string> RevokedClients(AuthoritySnapshot snapshot) => RevokedClients(snapshot.Store.ReadAudit(snapshot));

    private static HashSet<string> RevokedClients(IEnumerable<StoredAuthorityEvent> events) => events.Where(row => row.Action == "client-revoked")
        .Select(row => row.Job.Split('/', 2)[0]).ToHashSet(StringComparer.Ordinal);

    internal void CompleteClientChange(string client, string action, Guid operationId, AuthorityStore.WriterLease writer, string? track = null) =>
        CompleteClientChanges([client], action, operationId, writer, track);

    internal void CompleteLauncherTrackBatch(string[] clients, Guid operationId, AuthorityStore.WriterLease writer) =>
        CompleteClientChanges(clients, "add-track", operationId, writer, EnrollmentInputs.LauncherTrack);

    internal void CompleteRevocationBatch(string[] clients, Guid operationId, AuthorityStore.WriterLease writer) =>
        CompleteClientChanges(clients, "revoke", operationId, writer, null);

    private void CompleteClientChanges(string[] clients, string action, Guid operationId, AuthorityStore.WriterLease writer, string? track)
    {
        store.CommitUnderHeldLock(writer, snapshot =>
        {
            var document = Read(snapshot);
            var eventAction = action switch
            {
                "revoke" => "client-revoked",
                "set-address" => "client-address-changed",
                "add-track" => "client-track-added",
                "remove-track" => "client-track-removed",
                _ => throw new ArgumentException("Invalid client policy audit action.")
            };
            var audit = snapshot.Store.ReadAudit(snapshot).ToArray();
            var alreadyRecorded = audit.Where(row => row.Action == eventAction).Select(row => row.Job).ToHashSet(StringComparer.Ordinal);
            var revokedClients = RevokedClients(audit);
            var events = new List<AuthorityEvent>();
            foreach (var id in clients)
            {
                var eventId = $"{id}/{operationId:N}" + (track is null ? "" : "/" + track);
                if (alreadyRecorded.Contains(eventId)) continue;
                RejectRevoked(revokedClients, id);
                events.Add(Event(eventAction, eventId));
            }
            if (action != "revoke" || events.Count == 0) return CommitPlan.Audit(events.ToArray());
            var affected = clients.ToHashSet(StringComparer.Ordinal);
            for (var i = 0; i < document.DeviceKeys.Count; i++)
                if (affected.Contains(document.DeviceKeys[i].ClientId)) document.DeviceKeys[i] = document.DeviceKeys[i] with { Revoked = true };
            for (var i = 0; i < document.Tokens.Count; i++)
                if (affected.Contains(document.Tokens[i].Client)) document.Tokens[i] = document.Tokens[i] with { Revoked = true };
            return new(new Dictionary<AuthorityArea, JsonElement>
            {
                [AuthorityArea.Auth] = JsonSerializer.SerializeToElement(document, AuthorityDocuments.Json)
            }, events);
        });
    }

    private static void RejectRevoked(HashSet<string> revoked, string client)
    {
        if (revoked.Contains(client))
            throw new InvalidDataException("The client is permanently revoked.");
    }

    internal void IssueToken(string hash, string client, string? expiry, IDisposable? heldWriter = null)
    {
        var id = Guid.NewGuid().ToString("N");
        Change(document =>
        {
            RejectRevoked(RevokedClients(), client);
            if (document.Tokens.Exists(token => token.Hash == hash || token.Id == id))
                throw new InvalidDataException("Token identity already exists.");
            document.Tokens.Add(new(hash, id, client, false, expiry, false));
            return [Event("token-issued", id)];
        }, (AuthorityStore.WriterLease?)heldWriter);
    }

    internal void RevokeClientTokens(string client) => Change(document =>
    {
        for (var index = 0; index < document.Tokens.Count; index++)
        {
            var token = document.Tokens[index];
            if (token.Client == client) document.Tokens[index] = token with { Revoked = true };
        }
        return [Event("tokens-revoked", client)];
    });

    internal void RevokeToken(string id) => Change(document =>
    {
        var index = document.Tokens.FindIndex(token => token.Id == id);
        if (index < 0) throw new InvalidDataException("Unknown token management ID.");
        document.Tokens[index] = document.Tokens[index] with { Revoked = true };
        return [Event("token-revoked", id)];
    });

    internal void AddDeviceKey(string client, DevicePublicKey key, string? expiry) => Change(document =>
    {
        RejectRevoked(RevokedClients(), client);
        if (document.DeviceKeys.Exists(existing => existing.KeyId == key.KeyId))
            throw new InvalidDataException("Device key already exists.");
        document.DeviceKeys.Add(new(key.KeyId, client, key.PublicKeyPem, false, expiry, false));
        return [Event("device-key-added", key.KeyId)];
    });

    internal void AddDeviceKeys(IEnumerable<(string Client, DevicePublicKey Key, DateTimeOffset? Expiry)> registrations,
        AuthorityStore.WriterLease? writer = null, AuthorityEvent? inboxBinding = null)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        var candidates = new List<DeviceEntry>();
        foreach (var (client, key, expiry) in registrations)
        {
            ReleaseSidecar.Segment(client);
            ArgumentNullException.ThrowIfNull(key);
            DeviceCredentials.ValidatePublic(key);
            candidates.Add(new(key.KeyId, client, key.PublicKeyPem, false, CredentialLifecycle.Expiry(expiry), false));
        }
        if (candidates.Count == 0) return;

        Change(document =>
        {
            var keys = document.DeviceKeys.ToDictionary(key => key.KeyId, StringComparer.Ordinal);
            var events = new List<AuthorityEvent>();
            var revoked = RevokedClients();
            foreach (var candidate in candidates)
            {
                RejectRevoked(revoked, candidate.ClientId);
                if (keys.TryGetValue(candidate.KeyId, out var existing))
                {
                    if (existing.ClientId != candidate.ClientId || existing.PublicKeyPem != candidate.PublicKeyPem)
                        throw new InvalidDataException("Device key registration conflicts with an existing key.");
                    continue;
                }
                keys.Add(candidate.KeyId, candidate);
                document.DeviceKeys.Add(candidate);
                events.Add(Event("device-key-added", candidate.KeyId));
            }
            // The request digest survives only if this transaction adds the key.
            if (inboxBinding is not null && events.Count > 0) events.Add(inboxBinding);
            return events;
        }, writer);
    }

    internal void RevokeDeviceKey(string keyId) => Change(document =>
    {
        var index = document.DeviceKeys.FindIndex(key => key.KeyId == keyId);
        if (index < 0) throw new InvalidDataException("Unknown device key.");
        document.DeviceKeys[index] = document.DeviceKeys[index] with { Revoked = true };
        return [Event("device-key-revoked", keyId)];
    });

    internal void LatchExpiry(bool deviceKey, string id, AuthorityStore.WriterLease? writer = null) => Change(document =>
    {
        if (deviceKey)
        {
            var index = document.DeviceKeys.FindIndex(key => key.KeyId == id && !key.Expired);
            if (index < 0) return [];
            document.DeviceKeys[index] = document.DeviceKeys[index] with { Expired = true };
        }
        else
        {
            var index = document.Tokens.FindIndex(token => token.Id == id && !token.Expired);
            if (index < 0) return [];
            document.Tokens[index] = document.Tokens[index] with { Expired = true };
        }
        return [Event("credential-expired", id)];
    }, writer);

    private static AuthorityEvent Event(string action, string id) => new(DateTimeOffset.UtcNow, action, id);

    private void Change(Func<AuthDocument, IReadOnlyList<AuthorityEvent>> update, AuthorityStore.WriterLease? writer = null)
    {
        CommitPlan Plan(AuthoritySnapshot snapshot)
        {
            var document = Read(snapshot);
            var events = update(document);
            return events.Count == 0 ? CommitPlan.Audit() : new(
                new Dictionary<AuthorityArea, JsonElement>
                {
                    [AuthorityArea.Auth] = JsonSerializer.SerializeToElement(document, AuthorityDocuments.Json)
                },
                events);
        }

        if (writer is null) store.Commit(Plan);
        else store.CommitUnderHeldLock(writer, Plan);
    }

    private AuthDocument Read() =>
        Read(RequestSnapshot.Value is { } snapshot && snapshot.Store == store ? snapshot : store.ReadSnapshot());

    internal static void Validate(AuthoritySnapshot snapshot) => _ = Read(snapshot);

    private static AuthDocument Read(AuthoritySnapshot snapshot)
    {
        try
        {
            var json = snapshot.Get(AuthorityArea.Auth);
            CheckRows(json.GetProperty("tokens"));
            CheckRows(json.GetProperty("deviceKeys"));
            var document = json.Deserialize<AuthDocument>(AuthorityDocuments.Json) ?? throw new JsonException();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var hashes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var token in document.Tokens)
            {
                if (token is null || string.IsNullOrEmpty(token.Client) || string.IsNullOrEmpty(token.Id) ||
                    token.Hash is not { Length: 64 } || !token.Hash.All(Uri.IsHexDigit) ||
                    !ids.Add(token.Id) || !hashes.Add(token.Hash))
                    throw new JsonException();
                _ = CredentialLifecycle.Due(token.ExpiresAtUtc, DateTimeOffset.MinValue);
            }
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in document.DeviceKeys)
            {
                if (key is null || string.IsNullOrEmpty(key.ClientId) || string.IsNullOrEmpty(key.KeyId) ||
                    string.IsNullOrEmpty(key.PublicKeyPem) || !keys.Add(key.KeyId))
                    throw new JsonException();
                _ = CredentialLifecycle.Due(key.ExpiresAtUtc, DateTimeOffset.MinValue);
            }
            return document;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or InvalidDataException or NullReferenceException)
        {
            throw new AuthorityStoreException("Invalid credential authority document.", error);
        }
    }

    private static void CheckRows(JsonElement rows)
    {
        foreach (var row in rows.EnumerateArray())
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in row.EnumerateObject())
                if (!fields.Add(property.Name)) throw new JsonException();
        }
    }

    private sealed record AuthDocument(
        [property: JsonRequired] int SchemaVersion,
        [property: JsonRequired] List<TokenEntry> Tokens,
        [property: JsonRequired] List<DeviceEntry> DeviceKeys);

    private sealed record TokenEntry(
        [property: JsonRequired] string Hash,
        [property: JsonRequired] string Id,
        [property: JsonRequired] string Client,
        [property: JsonRequired] bool Revoked,
        [property: JsonRequired] string? ExpiresAtUtc,
        [property: JsonRequired] bool Expired)
    {
        [JsonIgnore]
        internal CredentialMetadata Metadata => new(Id, Client, Revoked, ExpiresAtUtc, Expired);
    }

    private sealed record DeviceEntry(
        [property: JsonRequired] string KeyId,
        [property: JsonRequired] string ClientId,
        [property: JsonRequired] string PublicKeyPem,
        [property: JsonRequired] bool Revoked,
        [property: JsonRequired] string? ExpiresAtUtc,
        [property: JsonRequired] bool Expired)
    {
        [JsonIgnore]
        internal RegisteredDeviceKey Registration => new(KeyId, ClientId, PublicKeyPem, Revoked, ExpiresAtUtc, Expired);
    }
}
