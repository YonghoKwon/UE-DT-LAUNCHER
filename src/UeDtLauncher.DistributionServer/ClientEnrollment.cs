using System.Text.Encodings.Web;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Unicode;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static partial class ClientEnrollment
{
    private static readonly JsonSerializerOptions PlanJson = new(JsonFiles.Options)
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.HangulSyllables)
    };

    internal static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error,
        Action? beforePolicyReplace = null, Action? beforeWriterLease = null)
    {
        try
        {
            var options = EnrollmentOptions.Parse(args);
            var settings = await JsonFiles.ReadAsync<DistributionSettings>(options.Config);
            if (options.Request is not null)
            {
                await RunSingleAsync(settings, options, output, beforeWriterLease, beforePolicyReplace);
                return 0;
            }
            var inputs = await EnrollmentInputs.ReadAsync(options);
            var store = IntakeStore.OpenForEnrollmentValidation(settings);
            RequireNoClientPolicyChange(store.Root);
            var keys = new DistributionDeviceKeys(store);
            var policyPath = Path.GetFullPath(settings.PolicyPath);
            var plan = await BuildPlanAsync(policyPath, keys, inputs);
            if (options.DryRun || !plan.HasChanges)
            {
                await WritePlanAsync(output, plan, options.DryRun);
                return 0;
            }

            beforeWriterLease?.Invoke();
            using (var writer = store.LockWriter())
            {
                RequireNoClientPolicyChange(store.Root);
                // Validate against the current keys while holding the same writer lease as client-key add.
                plan = await BuildPlanAsync(policyPath, keys, inputs);
                if (plan.HasChanges)
                    await ApplyAsync(plan, policyPath, store.Credentials, writer, beforePolicyReplace);
            }
            await WritePlanAsync(output, plan, dryRun: false);
            return 0;
        }
        catch (EnrollmentInputException invalid)
        {
            await error.WriteLineAsync("Enrollment rejected:");
            foreach (var issue in invalid.Issues) await error.WriteLineAsync("- " + issue);
            return 1;
        }
        catch (ClientPolicyPendingException pending)
        {
            await error.WriteLineAsync(pending.Message);
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or System.Data.Common.DbException or PlatformNotSupportedException)
        {
            await error.WriteLineAsync("Enrollment could not finish. Check the initialized server store, access policy and permissions. If apply was interrupted, repeat the same command to finish.");
            return 1;
        }
    }

    internal static async Task<string> RunSingleAsync(DistributionSettings settings, EnrollmentOptions options, TextWriter output,
        Action? beforeWriterLease = null, Action? beforePolicyReplace = null, Action? beforePolicyStage = null,
        Action<ClientPolicyState, string>? displayPreview = null, bool writeJson = true)
    {
        var store = IntakeStore.OpenForEnrollmentValidation(settings);
        var keys = new DistributionDeviceKeys(store);
        var policyPath = Path.GetFullPath(settings.PolicyPath);
        async Task<(EnrollmentPlan Plan, EnrollmentInputs Inputs, string Fingerprint)> PreviewAsync()
        {
            RequireNoClientPolicyChange(store.Root);
            var inputs = await EnrollmentInputs.ReadSingleAsync(settings, options);
            (string Reason, bool CanReset)? rejection = null;
            EnrollmentPlan plan;
            try
            {
                plan = await BuildPlanAsync(policyPath, keys, inputs, strictNewClient: true,
                    reportRejection: (reason, canReset) => rejection = (reason, canReset));
            }
            catch (EnrollmentInputException) when (rejection is not null)
            {
                var (reason, canReset) = rejection.Value;
                var digest = inputs.Candidates[0].RequestSha256!;
                var receipt = new EnrollmentRejectionResult(RequestSignatures.Origin(new Uri(settings.PublicUrl)), digest,
                    reason, canReset, DateTimeOffset.UtcNow.AddMinutes(10));
                string? encoded = null;
                try { encoded = EnrollmentRejection.EncodeReceipt(receipt, new ApprovedPublisher(store).Sign); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
                { await output.WriteLineAsync("거절 결과에 서명할 수 없습니다. 배포 서버의 서명 키를 확인하세요."); }
                if (encoded is not null)
                {
                    await output.WriteLineAsync("아래 등록 거절 결과 한 줄을 요청을 보낸 PC 사용자에게 전달하세요.");
                    await output.WriteLineAsync(encoded);
                }
                throw;
            }
            var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                store.Root, settings.PublicUrl, settings.SigningKeyId,
                PolicyPath = policyPath, Policy = Convert.ToHexString(SHA256.HashData(plan.OriginalPolicy)),
                inputs.Candidates, inputs.Grants, inputs.AllowUpload, inputs.LauncherTrackIsImplicit,
                plan.Rows[0].AddKey, plan.Rows[0].KeepPolicy
            }, PlanJson))).ToLowerInvariant();
            return (plan, inputs, fingerprint);
        }

        (EnrollmentPlan Plan, EnrollmentInputs Inputs, string Fingerprint) preview;
        if (options.DryRun) preview = await PreviewAsync();
        else
        {
            beforeWriterLease?.Invoke();
            using var writer = store.LockWriter();
            preview = await PreviewAsync();
            if (options.Confirmation != preview.Fingerprint)
                throw new EnrollmentInputException(["등록 미리보기가 바뀌었습니다. 요청을 다시 미리 본 뒤 적용하세요."]);
            var binding = options.ArchiveInboxRequest
                ? PrepareInboxBinding(store, preview.Inputs.Candidates[0]) : null;
            var addsKey = preview.Plan.Rows[0].AddKey;
            if (preview.Plan.HasChanges)
                await ApplyAsync(preview.Plan, policyPath, store.Credentials, writer, beforePolicyReplace,
                    addsKey ? binding : null, beforePolicyStage);
            if (!addsKey && binding is not null)
                store.Authority.CommitUnderHeldLock(writer, _ => CommitPlan.Audit(binding));
        }

        var row = preview.Plan.Rows[0];
        if (options.ArchiveInboxRequest && !options.DryRun && !preview.Plan.HasChanges)
            await output.WriteLineAsync("이미 등록됨 · 요청 파일 보관을 진행합니다.");
        using var publicKey = ECDsa.Create();
        publicKey.ImportFromPem(row.Candidate.Bundle.PublicKeyPem);
        var keyDigest = Convert.ToHexString(SHA256.HashData(publicKey.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
        displayPreview?.Invoke(new(row.Candidate.Addresses, preview.Inputs.Grants, row.UploadGrants ?? []), keyDigest);
        if (!writeJson) return preview.Fingerprint;
        await output.WriteLineAsync(JsonSerializer.Serialize(new
        {
            options.DryRun, preview.Fingerprint, Changed = preview.Plan.HasChanges,
            row.Candidate.Bundle.ClientId, row.Candidate.Bundle.KeyId,
            KeySha256 = keyDigest,
            ReportedAddresses = row.Candidate.Bundle.Ipv4Addresses, row.Candidate.ServerObservedAddress,
            GrantedAddresses = row.Candidate.Addresses, preview.Inputs.Grants, UploadGrants = row.UploadGrants ?? []
        }, PlanJson));
        return preview.Fingerprint;
    }

    private static AuthorityEvent? PrepareInboxBinding(IntakeStore store, EnrollmentCandidate candidate)
    {
        var prefix = $"{candidate.Bundle.ClientId}/{candidate.Bundle.KeyId}/";
        var digest = candidate.RequestSha256 ?? throw new InvalidDataException("Missing enrollment request digest.");
        var reference = prefix + digest;
        const string action = "client-enrollment-inbox-bound";
        var previous = store.Authority.ReadAudit(store.Authority.ReadSnapshot()).LastOrDefault(row =>
            row.Action == action && row.Job.StartsWith(prefix, StringComparison.Ordinal));
        if (previous is not null)
        {
            if (previous.Job != reference)
                throw new EnrollmentInputException(["이미 확인한 등록 요청의 내용과 다릅니다. 기존 등록과 요청 파일을 확인하세요."]);
            return null;
        }
        return new AuthorityEvent(DateTimeOffset.UtcNow, action, reference);
    }

    private static async Task<EnrollmentPlan> BuildPlanAsync(string policyPath, DistributionDeviceKeys keys, EnrollmentInputs inputs,
        bool strictNewClient = false, Action<string, bool>? reportRejection = null)
    {
        var errors = new List<string>(inputs.Errors);
        var original = await ReadPolicyAsync(policyPath);
        AccessPolicy existingPolicy;
        try { existingPolicy = ParsePolicy(original); }
        catch (EnrollmentInputException invalid)
        {
            errors.AddRange(invalid.Issues);
            throw new EnrollmentInputException(errors);
        }
        var clientIds = existingPolicy.Clients.Select(client => client.Id).ToHashSet(StringComparer.Ordinal);
        // Find can latch expiration and write audit state. List inspects metadata without mutating it.
        var registered = keys.List().ToDictionary(key => key.KeyId, StringComparer.Ordinal);
        var revoked = keys.RevokedClients();
        var rows = new List<EnrollmentRow>();
        var clientsToAdd = new List<ClientAccess>();
        var uploadChanges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        List<string> AllowedUploads(IEnumerable<ReleaseGrant> grants) => UploadScopes(inputs.LauncherTrackIsImplicit
            ? grants.Where(grant => ClientGrantTrack(grant) != EnrollmentInputs.LauncherTrack)
            : grants);
        var newUploads = inputs.AllowUpload ? AllowedUploads(inputs.Grants) : null;
        foreach (var candidate in inputs.Candidates)
        {
            var bundle = candidate.Bundle;
            void Reject(string reason, bool permanentlyBlocked = false)
            {
                errors.Add(reason);
                if (reportRejection is null) return;
                var key = EnrollmentRejection.PublicKeyIdentity(bundle.PublicKeyPem);
                reportRejection(reason, permanentlyBlocked && !registered.Values.Any(registeredKey =>
                    key.AsSpan().SequenceEqual(EnrollmentRejection.PublicKeyIdentity(registeredKey.PublicKeyPem))));
            }
            if (revoked.Contains(bundle.ClientId) || strictNewClient && revoked.Any(id => id.Equals(bundle.ClientId, StringComparison.OrdinalIgnoreCase)))
            {
                Reject(strictNewClient ? EnrollmentRejection.RevokedName
                    : $"Bundle {candidate.Number}: the client is permanently revoked.", revoked.Contains(bundle.ClientId));
                continue;
            }
            var old = registered.GetValueOrDefault(bundle.KeyId);
            if (old is not null && (old.ClientId != bundle.ClientId || old.PublicKeyPem != bundle.PublicKeyPem))
            {
                Reject(strictNewClient ? EnrollmentRejection.ExistingKey
                    : $"Bundle {candidate.Number}: key ID is already registered to a different client or public key.", permanentlyBlocked: true);
                continue;
            }
            var keepPolicy = clientIds.Contains(bundle.ClientId);
            var current = existingPolicy.Clients.SingleOrDefault(client => client.Id == bundle.ClientId);
            if (strictNewClient)
            {
                if (old is not null && !DistributionDeviceKeys.IsActive(old, DateTimeOffset.UtcNow))
                { errors.Add("키가 폐기되었거나 만료되었습니다. client list로 등록 상태를 확인하세요."); continue; }
                if (current is not null && (old is null ||
                    !current.Addresses.ToHashSet(StringComparer.Ordinal).SetEquals(candidate.Addresses) ||
                    current.Grants.Any(grant => grant.Versions.Count > 0) ||
                    !UploadScopes(current.Grants).SequenceEqual(UploadScopes(inputs.Grants), StringComparer.Ordinal) ||
                    !(current.UploadGrants ?? []).ToHashSet(StringComparer.Ordinal).SetEquals(newUploads ?? [])))
                { Reject(EnrollmentRejection.DifferentRegistration); continue; }
                if (old is null && registered.Values.Any(key => key.ClientId.Equals(bundle.ClientId, StringComparison.OrdinalIgnoreCase)) ||
                    !keepPolicy && clientIds.Any(id => id.Equals(bundle.ClientId, StringComparison.OrdinalIgnoreCase)))
                { Reject(EnrollmentRejection.ExistingName); continue; }
            }
            if (!keepPolicy)
                clientsToAdd.Add(new ClientAccess
                {
                    Id = bundle.ClientId, Addresses = candidate.Addresses, Grants = inputs.Grants,
                    UploadGrants = newUploads
                });
            var scopes = current is null ? newUploads : current.UploadGrants;
            if (current is not null && inputs.AllowUpload)
            {
                var proposed = (scopes ?? []).Concat(AllowedUploads(current.Grants)).Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal).ToList();
                if (!(scopes ?? []).SequenceEqual(proposed, StringComparer.Ordinal)) uploadChanges.Add(current.Id, proposed);
                scopes = proposed;
            }
            rows.Add(new(candidate, old is null, keepPolicy, current?.Grants ?? inputs.Grants, scopes));
        }
        if (errors.Count != 0) throw new EnrollmentInputException(errors);
        if (clientsToAdd.Count == 0 && uploadChanges.Count == 0) return new(rows, original, null);

        var merged = clientsToAdd.Count == 0 ? original : AppendClients(original, clientsToAdd);
        if (uploadChanges.Count > 0) merged = ReplaceUploadScopes(merged, uploadChanges);
        _ = ParsePolicy(merged);
        return new(rows, original, merged);
    }

    private static byte[] AppendClients(byte[] original, List<ClientAccess> additions)
    {
        // Carry forward original properties and client objects, including administrator metadata.
        using var document = JsonDocument.Parse(original);
        using var buffer = new MemoryStream();
        using var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        var appended = false;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!property.Name.Equals("clients", StringComparison.OrdinalIgnoreCase)) property.WriteTo(writer);
            else
            {
                WriteClients(property.Name, property.Value.EnumerateArray());
                appended = true;
            }
        }
        if (!appended) WriteClients("clients", []);
        writer.WriteEndObject();
        writer.Flush();
        return buffer.ToArray();

        void WriteClients(string name, IEnumerable<JsonElement> existing)
        {
            writer.WriteStartArray(name);
            foreach (var client in existing) client.WriteTo(writer);
            foreach (var client in additions) JsonSerializer.Serialize(writer, client, JsonFiles.Options);
            writer.WriteEndArray();
        }
    }

    private static AccessPolicy ParsePolicy(byte[] bytes)
    {
        if (bytes.Length > FileAccessPolicyProvider.MaxPolicyBytes)
            throw new EnrollmentInputException(["Access policy exceeds the allowed size."]);
        try
        {
            FileAccessPolicyProvider.ValidateUploadGrantFields(bytes);
            using var document = JsonDocument.Parse(bytes);
            if (document.RootElement.ValueKind != JsonValueKind.Object || document.RootElement.EnumerateObject()
                    .Count(property => property.Name.Equals("clients", StringComparison.OrdinalIgnoreCase)) > 1)
                throw new InvalidDataException("Invalid policy root.");
            var policy = document.Deserialize<AccessPolicy>(JsonFiles.Options) ?? throw new InvalidDataException("Missing policy.");
            // Same DTO and compiler as FileAccessPolicyProvider, without creating a file for dry-run.
            _ = CompiledAccessPolicy.Create(policy);
            return policy;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or FormatException)
        {
            throw new EnrollmentInputException(["Access policy failed validation."]);
        }
    }

    private static async Task<byte[]> ReadPolicyAsync(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            await using var stream = LinuxFileAccess.OpenRegularRead(path);
            return await EnrollmentInputs.ReadBoundedAsync(stream, FileAccessPolicyProvider.MaxPolicyBytes);
        }
        var file = new FileInfo(path);
        if (file.LinkTarget is not null || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Policy must be a regular file.");
        return await EnrollmentInputs.ReadBoundedAsync(path, FileAccessPolicyProvider.MaxPolicyBytes);
    }

    private static async Task ApplyAsync(EnrollmentPlan plan, string policyPath, CredentialAuthority credentials,
        AuthorityStore.WriterLease writer, Action? beforePolicyReplace, AuthorityEvent? inboxBinding = null,
        Action? beforePolicyStage = null)
    {
        string? temporary = null;
        LinuxFileAccess.Metadata? originalAccess = null;
        try
        {
            if (plan.MergedPolicy is not null)
            {
                beforePolicyStage?.Invoke();
                if (OperatingSystem.IsLinux()) originalAccess = ReadLinuxPolicyAccess(policyPath);
                temporary = Path.Combine(Path.GetDirectoryName(policyPath)!, $".client-enrollment-{Guid.NewGuid():N}.tmp");
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.WriteThrough };
                if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using (var stream = new FileStream(temporary, options))
                {
                    await stream.WriteAsync(plan.MergedPolicy);
                    if (OperatingSystem.IsLinux()) PreserveLinuxPolicyAccess(stream, originalAccess!);
                    stream.Flush(flushToDisk: true);
                }
                _ = await new FileAccessPolicyProvider(temporary).LoadAsync(CancellationToken.None);
                await VerifyPolicyReplacementAsync(plan, policyPath, temporary, originalAccess);
            }

            var registrations = plan.Rows.Where(row => row.AddKey).Select(row =>
            {
                var bundle = row.Candidate.Bundle;
                return (bundle.ClientId, new DevicePublicKey(bundle.SchemaVersion, bundle.KeyId, bundle.PublicKeyPem), (DateTimeOffset?)null);
            });
            credentials.AddDeviceKeys(registrations, writer, inboxBinding);
            if (temporary is null) return;
            beforePolicyReplace?.Invoke();
            await VerifyPolicyReplacementAsync(plan, policyPath, temporary, originalAccess);
            if (OperatingSystem.IsWindows()) File.Replace(temporary, policyPath, destinationBackupFileName: null);
            else File.Move(temporary, policyPath, overwrite: true);
        }
        finally
        {
            if (temporary is not null) File.Delete(temporary);
        }
    }

    private static async Task VerifyPolicyReplacementAsync(EnrollmentPlan plan, string policyPath, string temporary, LinuxFileAccess.Metadata? originalAccess)
    {
        if (!(await ReadPolicyAsync(policyPath)).AsSpan().SequenceEqual(plan.OriginalPolicy))
            throw new IOException("The policy changed during enrollment.");
        if (OperatingSystem.IsLinux())
        {
            var source = ReadLinuxPolicyAccess(policyPath);
            if (source.File != originalAccess!.File || !originalAccess.HasSameAccess(source) ||
                !originalAccess.HasSameAccess(ReadLinuxPolicyAccess(temporary)))
                throw new IOException("The policy ownership or permissions changed during enrollment.");
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static LinuxFileAccess.Metadata ReadLinuxPolicyAccess(string path)
    {
        try
        {
            using var stream = LinuxFileAccess.OpenRegularRead(path);
            return LinuxFileAccess.ReadMetadata(stream.SafeFileHandle);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new EnrollmentInputException(["Could not verify Linux policy ownership, group, mode or ACL."]); }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static void PreserveLinuxPolicyAccess(FileStream staged, LinuxFileAccess.Metadata original)
    {
        try { LinuxFileAccess.PreserveAccess(staged.SafeFileHandle, original); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new EnrollmentInputException(["Could not preserve Linux policy ownership, group, mode or ACL."]); }
    }

    private static Task WritePlanAsync(TextWriter output, EnrollmentPlan plan, bool dryRun) => output.WriteLineAsync(
        JsonSerializer.Serialize(new
        {
            DryRun = dryRun,
            KeysToAdd = plan.Rows.Count(row => row.AddKey),
            PoliciesToAdd = plan.Rows.Count(row => !row.KeepPolicy),
            Clients = plan.Rows.Select(row => new
            {
                row.Candidate.Bundle.ClientId,
                row.Candidate.Bundle.KeyId,
                Key = row.AddKey ? "add" : "existing key retained",
                Policy = row.KeepPolicy ? "기존 항목 유지" : "add",
                row.Grants,
                row.UploadGrants,
                AddressLabels = row.Candidate.AddressLabels ?? [],
                AddressLabelWarnings = (row.Candidate.AddressLabels ?? []).Where(label => !row.Candidate.Addresses.Any(address =>
                    AccessPolicyEvaluator.ParseNetwork(address).Contains(System.Net.IPAddress.Parse(label))))
                    .Select(label => $"Display address {label} differs from the selected address source.")
            })
        }, PlanJson));

    private sealed record EnrollmentRow(EnrollmentCandidate Candidate, bool AddKey, bool KeepPolicy, List<ReleaseGrant> Grants,
        List<string>? UploadGrants);
    private sealed record EnrollmentPlan(List<EnrollmentRow> Rows, byte[] OriginalPolicy, byte[]? MergedPolicy)
    {
        internal bool HasChanges => MergedPolicy is not null || Rows.Any(row => row.AddKey);
    }
}
