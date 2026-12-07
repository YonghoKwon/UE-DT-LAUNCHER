using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using UeDtLauncher.Distribution.Authority;
using UeDtLauncher.Distribution;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class ClientEnrollmentTests
{
    [Fact]
    public async Task InboxCleanupPreservesARequestThatReplacesTheSelectedFile()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "key-a");
        await fixture.AddBundleAsync("pc-b", "key-b");
        var inbox = Path.Combine(fixture.Root, "bundles");
        var selected = Path.Combine(inbox, "pc-a.enroll.json");
        var replacement = Path.Combine(inbox, "pc-b.enroll.json");
        var original = Path.Combine(inbox, "original.json");
        var (_, _, digest, identity, _) = await EnrollmentInputs.ReadBundleAsync(selected, captureIdentity: true);
        var expectedReplacement = await File.ReadAllBytesAsync(replacement);
        var expectedOriginal = await File.ReadAllBytesAsync(selected);
        string? recovery = null;
        try
        {
            EnrollmentArchive.BeforeMove.Value = (_, _) =>
            {
                File.Move(selected, original);
                File.Move(replacement, selected);
            };
            await Assert.ThrowsAsync<IOException>(() => EnrollmentArchive.DeleteAsync(selected,
                MaintenanceStorage.DirectoryIdentity(inbox), identity!, digest, path => recovery = path));
        }
        finally { EnrollmentArchive.BeforeMove.Value = null; }

        Assert.NotNull(recovery);
        Assert.Equal(expectedReplacement, await File.ReadAllBytesAsync(recovery));
        Assert.Equal(expectedOriginal, await File.ReadAllBytesAsync(original));
    }

    [Fact]
    public async Task InboxCleanupRefusesAReplacedQuarantineBeforeMovingTheRequest()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "key-a");
        var inbox = Path.Combine(fixture.Root, "bundles");
        var request = Path.Combine(inbox, "pc-a.enroll.json");
        var expected = await File.ReadAllBytesAsync(request);
        var (_, _, digest, identity, _) = await EnrollmentInputs.ReadBundleAsync(request, captureIdentity: true);
        File.SetUnixFileMode(inbox, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);
        string? substituted = null;
        try
        {
            EnrollmentArchive.BeforeMove.Value = (quarantine, _) =>
            {
                Assert.Equal(fixture.Root, Path.GetDirectoryName(quarantine));
                Directory.Move(quarantine, quarantine + "-original");
                AuthorityDisk.ReserveInitializationDirectory(quarantine, requireNew: true);
                substituted = Path.Combine(quarantine, Path.GetFileName(request));
                File.WriteAllBytes(substituted, expected);
            };
            await Assert.ThrowsAsync<IOException>(() => EnrollmentArchive.DeleteAsync(request,
                MaintenanceStorage.DirectoryIdentity(inbox), identity!, digest, _ => Assert.Fail("The request moved.")));
        }
        finally { EnrollmentArchive.BeforeMove.Value = null; }
        Assert.NotNull(substituted);
        Assert.Equal(expected, await File.ReadAllBytesAsync(request));
        Assert.Equal(expected, await File.ReadAllBytesAsync(substituted));
    }

    [Fact]
    public async Task InboxCleanupCanSelectAndDeleteBeyondTheFirstThousandRequests()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var template = await fixture.AddBundleAsync("pc-0000", "key-a");
        var inbox = fixture.Settings.ConsoleEnrollmentInbox = Path.Combine(fixture.Root, "bundles");
        for (var index = 1; index <= 1000; index++)
        {
            var client = $"pc-{index:D4}";
            await JsonFiles.WriteAsync(Path.Combine(inbox, client + ".enroll.json"), template with { ClientId = client });
        }
        using var input = new StringReader("20\n" + string.Concat(Enumerable.Repeat("n\n", 40)) + "1\ny\n0\n");
        using var output = new StringWriter();
        await new OperationsConsole(fixture.Settings, Path.Combine(fixture.Root, "server.json"), input, output, true).RunAsync();
        Assert.Contains("1001개 · 41/41쪽", output.ToString());
        Assert.Contains("대기 요청 삭제 완료", output.ToString());
        Assert.False(File.Exists(Path.Combine(inbox, "pc-1000.enroll.json")));
        Assert.Equal(1000, Directory.GetFileSystemEntries(inbox).Length);
    }

    [Fact]
    public async Task FtpIntakeAndNewPcEnrollmentUseSeparateConsoleMenus()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "pc-a-key");
        var request = Path.Combine(fixture.Root, "bundles", "pc-a.enroll.json");
        using var input = new StringReader(string.Join("\n", "12", "0", "14", request, "192.0.2.44",
            "demo:prod:stable", "", "y", "0"));
        using var output = new StringWriter();
        await new OperationsConsole(fixture.Settings, Path.Combine(fixture.Root, "server.json"), input, output, true).RunAsync();

        var transcript = output.ToString();
        Assert.Contains("FTP 접수 선택", transcript);
        Assert.Contains("등록 요청 파일 경로", transcript);
        Assert.Contains("위 내용 적용 [y/N] >", transcript);
        Assert.Contains("다운로드·실행 · ue-dt-launcher:prod:stable", transcript);
        Assert.Empty(new IntakeStore(fixture.Settings).List());
        var client = Assert.Single((await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath)).Clients);
        Assert.Equal("pc-a", client.Id);
        Assert.Equal("192.0.2.44", Assert.Single(client.Addresses));
        Assert.Equal("pc-a-key", Assert.Single(fixture.Keys.List()).KeyId);
    }

    [Fact]
    public async Task InboxEnrollmentCanApproveARegeneratedRequestAfterPolicyStagingFails()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "pc-a-key");
        var request = Path.Combine(fixture.Root, "bundles", "pc-a.enroll.json");
        var original = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(request)));
        var options = new EnrollmentOptions("", "", "", ["demo:prod:stable"], true, Request: request,
            Address: "192.0.2.44", DisplayedRequestSha256: original, ArchiveInboxRequest: true);
        var preview = await ClientEnrollment.RunSingleAsync(fixture.Settings, options, TextWriter.Null);
        var state = AuthorityStore.InspectExisting(fixture.Settings.Root);
        await Assert.ThrowsAsync<IOException>(() => ClientEnrollment.RunSingleAsync(fixture.Settings,
            options with { DryRun = false, Confirmation = preview }, TextWriter.Null,
            beforePolicyStage: () => throw new IOException("Cannot create the policy temporary file.")));
        Assert.Empty(fixture.Keys.List());
        Assert.Empty((await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath)).Clients);
        Assert.Equal(state.Generation, AuthorityStore.InspectExisting(fixture.Settings.Root).Generation);

        await fixture.AddBundleAsync("pc-a", "pc-a-key");
        var replacement = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(request)));
        Assert.NotEqual(original, replacement);
        options = options with { DisplayedRequestSha256 = replacement };
        preview = await ClientEnrollment.RunSingleAsync(fixture.Settings, options, TextWriter.Null);
        await ClientEnrollment.RunSingleAsync(fixture.Settings,
            options with { DryRun = false, Confirmation = preview }, TextWriter.Null);

        state = AuthorityStore.InspectExisting(fixture.Settings.Root);
        var audit = state.Store.ReadAudit(state).ToArray();
        var binding = Assert.Single(audit, row => row.Action == "client-enrollment-inbox-bound");
        Assert.EndsWith("/" + replacement, binding.Job);
        Assert.Equal(Assert.Single(audit, row => row.Action == "device-key-added").TxId, binding.TxId);
        Assert.Equal("pc-a", Assert.Single((await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath)).Clients).Id);
    }

    [Fact]
    public async Task InboxEnrollmentCompletesArchivalWhenExistingKeyPolicyWasCommittedBeforeItsDigest()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var bundle = await fixture.AddBundleAsync("pc-a", "pc-a-key");
        fixture.Keys.Add(bundle.ClientId, new(bundle.SchemaVersion, bundle.KeyId, bundle.PublicKeyPem));
        var inbox = Path.Combine(fixture.Root, "bundles");
        var request = Path.Combine(inbox, "pc-a.enroll.json");
        var digest = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(request)));
        var options = new EnrollmentOptions("", "", "", ["demo:prod:stable"], true, Request: request,
            Address: "192.0.2.44", DisplayedRequestSha256: digest, ArchiveInboxRequest: true);
        var preview = await ClientEnrollment.RunSingleAsync(fixture.Settings, options, TextWriter.Null);
        try
        {
            AuthorityDisk.Boundary.Value = point =>
            {
                if (point == AuthorityBoundary.BeforeHeadRename) throw new IOException("Interrupted before recording the request digest.");
            };
            await Assert.ThrowsAnyAsync<IOException>(() => ClientEnrollment.RunSingleAsync(fixture.Settings,
                options with { DryRun = false, Confirmation = preview }, TextWriter.Null));
        }
        finally { AuthorityDisk.Boundary.Value = null; }

        var policyPath = fixture.Settings.PolicyPath;
        var policy = await File.ReadAllBytesAsync(policyPath);
        Assert.Equal("pc-a", Assert.Single((await JsonFiles.ReadAsync<AccessPolicy>(policyPath)).Clients).Id);
        var state = AuthorityStore.InspectExisting(fixture.Settings.Root);
        Assert.DoesNotContain(state.Store.ReadAudit(state), row => row.Action == "client-enrollment-inbox-bound");
        Assert.True(File.Exists(request));

        fixture.Settings.ConsoleEnrollmentInbox = inbox;
        using var input = new StringReader("14\n1\n192.0.2.44\ndemo:prod:stable\n\ny\n0\n");
        using var output = new StringWriter();
        await new OperationsConsole(fixture.Settings, Path.Combine(fixture.Root, "server.json"), input, output, true).RunAsync();

        Assert.Contains("이미 등록됨", output.ToString());
        Assert.Contains("등록 완료 · 요청 파일 보관", output.ToString());
        Assert.Equal(policy, await File.ReadAllBytesAsync(policyPath));
        Assert.False(File.Exists(request));
        var moved = Assert.Single(Directory.GetFiles(Path.Combine(inbox, "done")));
        Assert.Equal(digest, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(moved))));
        state = AuthorityStore.InspectExisting(fixture.Settings.Root);
        var audit = state.Store.ReadAudit(state).ToArray();
        Assert.Single(audit, row => row.Action == "device-key-added");
        Assert.EndsWith("/" + digest, Assert.Single(audit, row => row.Action == "client-enrollment-inbox-bound").Job);
    }

    [Fact]
    public async Task RegisteredPcConsoleConfirmsAddressAndTrackChangesAndPreservesTheOtherClient()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "pc-a-key");
        await fixture.AddBundleAsync("pc-b", "pc-b-key");
        Assert.Equal(0, (await fixture.RunAsync(extra: ["--allow-upload"])).Code);
        var policy = await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath);
        var other = JsonSerializer.Serialize(policy.Clients.Single(row => row.Id == "pc-b"), JsonFiles.Options);
        using var input = new StringReader(string.Join("\n",
            "13", "1", "1", "192.0.2.40", "NO",
            "13", "1", "1", "192.0.2.41/32", "y",
            "13", "id:pc-a", "2", "demo:dev:beta", "y",
            "13", "id:pc-a", "3", "demo:prod:stable", "y", "0"));
        using var output = new StringWriter();
        await new OperationsConsole(fixture.Settings, Path.Combine(fixture.Root, "server.json"), input, output, true).RunAsync();

        var transcript = output.ToString();
        Assert.Contains("확인 입력 불일치 · 변경하지 않았습니다.", transcript);
        Assert.Contains("변경 후 | IP/CIDR 192.0.2.41/32", transcript);
        Assert.Contains("트랙 추가 demo:dev:beta", transcript);
        Assert.Contains("업로드 권한은 별도 승인입니다", transcript);
        Assert.Contains("트랙 제거 demo:prod:stable", transcript);
        Assert.Contains("등록 PC 정책 변경 완료 · pc-a", transcript);
        policy = await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath);
        var updated = policy.Clients.Single(row => row.Id == "pc-a");
        Assert.Equal("192.0.2.41/32", Assert.Single(updated.Addresses));
        Assert.Equal([EnrollmentInputs.LauncherTrack, "demo:dev:beta"], updated.Grants.Select(ClientEnrollment.ClientGrantTrack));
        Assert.Empty(updated.UploadGrants ?? []);
        Assert.Equal(other, JsonSerializer.Serialize(policy.Clients.Single(row => row.Id == "pc-b"), JsonFiles.Options));
        var authority = AuthorityStore.InspectExisting(fixture.Settings.Root);
        var changes = authority.Store.ReadAudit(authority)
            .Where(row => row.Action is "client-address-changed" or "client-track-added" or "client-track-removed").ToArray();
        Assert.Equal(["client-address-changed", "client-track-added", "client-track-removed"], changes.Select(row => row.Action));
        Assert.All(changes, row => Assert.StartsWith("pc-a/", row.Job));
        Assert.EndsWith("/demo:dev:beta", changes[1].Job);
        Assert.EndsWith("/demo:prod:stable", changes[2].Job);
    }

    [Fact]
    public async Task LauncherTrackBatchConfirmsExactPreviewAndSkipsExistingAndRevokedClients()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        foreach (var id in new[] { "pc-old", "pc-present", "pc-revoked", "pc-race" })
            await fixture.AddBundleAsync(id, id + "-key");
        Assert.Equal(0, (await fixture.RunAsync(extra: ["--no-launcher-track"])).Code);
        var existing = new ClientEnrollment.ClientPolicyEdit("pc-present", "add-track", Track: EnrollmentInputs.LauncherTrack);
        var approval = await ClientEnrollment.PreviewClientEditAsync(fixture.Settings, existing);
        await ClientEnrollment.ApplyClientEditAsync(fixture.Settings, existing, approval.Confirmation);
        await ClientEnrollment.ChangeClientAsync(fixture.Settings, "revoke", "pc-revoked", null, false);

        using var output = new StringWriter();
        var before = fixture.Snapshot();
        Assert.Equal(1, await Batch(new StringReader("n\n")));
        Assert.Equal(before, fixture.Snapshot());
        Assert.Contains("pc-old | 추가", output.ToString());
        Assert.Contains("pc-present | 이미 있음", output.ToString());
        Assert.Contains("pc-revoked | 관리자 검토 대상 · 권한 추가 제외", output.ToString());
        await Assert.ThrowsAsync<EnrollmentInputException>(() => Batch(new LauncherTrackRaceInput(() =>
            ClientEnrollment.ChangeClientAsync(fixture.Settings, "revoke", "pc-race", null, false))));
        var clients = await ClientEnrollment.ListClientsAsync(fixture.Settings);
        Assert.DoesNotContain(clients.Single(row => row.ClientId == "pc-old").Grants,
            grant => ClientEnrollment.ClientGrantTrack(grant) == EnrollmentInputs.LauncherTrack);

        using var menuInput = new StringReader("17\ny\n0\n");
        await new OperationsConsole(fixture.Settings, Path.Combine(fixture.Root, "server.json"), menuInput, output, true).RunAsync();
        Assert.Contains("런처 트랙 추가 완료 · 1대", output.ToString());
        clients = await ClientEnrollment.ListClientsAsync(fixture.Settings);
        Assert.Contains(clients.Single(row => row.ClientId == "pc-old").Grants,
            grant => ClientEnrollment.ClientGrantTrack(grant) == EnrollmentInputs.LauncherTrack);
        Assert.All(clients, row => Assert.Empty(row.UploadGrants));
        Assert.All(clients.Where(row => row.ClientRevoked), row => Assert.Empty(row.Grants));
        before = fixture.Snapshot();
        Assert.Equal(0, await Batch(new StringReader("")));
        Assert.Equal(before, fixture.Snapshot());

        Task<int> Batch(TextReader reader) => ClientEnrollment.AddLauncherTrackAsync(fixture.Settings,
            new OperationsConsolePrompt(reader, output), output, default);
    }

    private sealed class LauncherTrackRaceInput(Func<Task> change) : StringReader("y\n")
    {
        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            await change();
            return await base.ReadLineAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task LauncherTrackBatchExcludesExpiredKeysAndTokensAndRejectsExpiryDuringConfirmation()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var store = new IntakeStore(fixture.Settings);
        var clock = new LauncherTrackClock();
        var tokens = new DistributionTokens(store, clock);
        var apps = EnrollmentInputs.ParseGrant("demo:prod:stable");
        var ids = new[] { "due-key", "latched-key", "due-token", "latched-token", "clock-race", "mixed" };
        await JsonFiles.WriteAsync(fixture.Settings.PolicyPath, new AccessPolicy
        {
            Clients = ids.Select(id => new ClientAccess { Id = id, Addresses = ["192.0.2.20"], Grants = [apps] }).ToList()
        });
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        foreach (var id in new[] { "due-key", "latched-key", "clock-race", "mixed" })
            fixture.Keys.Add(id, new(1, id + "-key", key.ExportSubjectPublicKeyInfoPem()),
                id == "clock-race" ? clock.Now.AddSeconds(1) : id == "latched-key" ? clock.Now.AddDays(1) : clock.Now);
        store.Credentials.LatchExpiry(true, "latched-key-key");
        _ = tokens.Issue("due-token", clock.Now);
        _ = tokens.Issue("latched-token", clock.Now.AddDays(1));
        store.Credentials.LatchExpiry(false, tokens.List().Single(row => row.Client == "latched-token").Id);
        _ = tokens.Issue("mixed");

        using var output = new StringWriter();
        var before = fixture.Snapshot();
        await Assert.ThrowsAsync<EnrollmentInputException>(() => Batch(new LauncherTrackRaceInput(() =>
        {
            clock.Now = clock.Now.AddSeconds(1);
            return Task.CompletedTask;
        })));
        Assert.Equal(before, fixture.Snapshot());

        output.GetStringBuilder().Clear();
        Assert.Equal(0, await Batch(new StringReader("y\n")));
        foreach (var id in ids.Where(id => id != "mixed"))
            Assert.Contains($"{id} | 제외(만료)", output.ToString());
        var policy = await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath);
        Assert.Equal("mixed", Assert.Single(policy.Clients, row => row.Grants.Any(
            grant => ClientEnrollment.ClientGrantTrack(grant) == EnrollmentInputs.LauncherTrack)).Id);

        Task<int> Batch(TextReader reader) => ClientEnrollment.AddLauncherTrackAsync(fixture.Settings,
            new OperationsConsolePrompt(reader, output), output, default, clock: clock);
    }

    [Fact]
    public async Task LauncherTrackBatchRecoversPolicyAndRecordsOneAuditPerChangedClient()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        foreach (var id in new[] { "pc-a", "pc-b", "pc-present" })
            await fixture.AddBundleAsync(id, id + "-key");
        Assert.Equal(0, (await fixture.RunAsync(extra: ["--no-launcher-track"])).Code);
        var existing = new ClientEnrollment.ClientPolicyEdit("pc-present", "add-track", Track: EnrollmentInputs.LauncherTrack);
        var approval = await ClientEnrollment.PreviewClientEditAsync(fixture.Settings, existing);
        await ClientEnrollment.ApplyClientEditAsync(fixture.Settings, existing, approval.Confirmation);

        using var output = new StringWriter();
        await Assert.ThrowsAsync<IOException>(() => Batch(() => throw new IOException("Interrupted before audit.")));
        Assert.Equal(["pc-present"], ChangedClients());
        Assert.Equal(503, await ClientEnrollment.PendingClientStatusAsync(fixture.Settings.Root, "pc-a"));
        Assert.Equal(503, await ClientEnrollment.PendingClientStatusAsync(fixture.Settings.Root, "pc-b"));
        Assert.Null(await ClientEnrollment.PendingClientStatusAsync(fixture.Settings.Root, "pc-present"));
        Assert.Equal(0, await Batch());
        Assert.Null(await ClientEnrollment.PendingClientStatusAsync(fixture.Settings.Root, "pc-a"));
        Assert.Equal(["pc-present", "pc-a", "pc-b"], ChangedClients());
        var after = fixture.Snapshot();
        Assert.Equal(0, await Batch());
        Assert.Equal(after, fixture.Snapshot());

        Task<int> Batch(Action? fail = null) => ClientEnrollment.AddLauncherTrackAsync(fixture.Settings,
            new OperationsConsolePrompt(new StringReader("y\n"), output), output, default, afterPolicyReplace: fail);

        string[] ChangedClients()
        {
            var snapshot = AuthorityStore.InspectExisting(fixture.Settings.Root);
            return snapshot.Store.ReadAudit(snapshot).Where(row => row.Action == "client-track-added").Select(row =>
            {
                var parts = row.Job.Split('/');
                Assert.Equal(3, parts.Length);
                Assert.True(Guid.TryParseExact(parts[1], "N", out _));
                Assert.Equal(EnrollmentInputs.LauncherTrack, parts[2]);
                return parts[0];
            }).ToArray();
        }
    }

    private sealed class LauncherTrackClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task RegisteredPcConsoleDistinguishesNumericIdsFromRowNumbers()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("2", "numeric-key");
        await fixture.AddBundleAsync("pc-b", "pc-b-key");
        Assert.Equal(0, (await fixture.RunAsync()).Code);
        using var input = new StringReader(string.Join("\n", "13", "2", "1", "192.0.2.45", "y",
            "13", "id:2", "1", "192.0.2.46", "y", "0"));
        using var output = new StringWriter();
        await new OperationsConsole(fixture.Settings, Path.Combine(fixture.Root, "server.json"), input, output, true).RunAsync();

        Assert.Contains("목록 번호 또는 id:<등록 ID>", output.ToString());
        var clients = (await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath)).Clients;
        Assert.Equal("192.0.2.45", Assert.Single(clients.Single(row => row.Id == "pc-b").Addresses));
        Assert.Equal("192.0.2.46", Assert.Single(clients.Single(row => row.Id == "2").Addresses));
    }

    [Fact]
    public async Task RegisteredPcPreviewRejectsStaleAndDuplicateApprovalsAndPreservesVersionRestrictions()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "pc-a-key");
        Assert.Equal(0, (await fixture.RunAsync()).Code);
        var path = fixture.Settings.PolicyPath;
        var policy = await JsonFiles.ReadAsync<AccessPolicy>(path);
        var existing = Assert.Single(Assert.Single(policy.Clients).Grants, grant => grant.ProjectId == "demo");
        existing.Versions.Add("1.0");
        await JsonFiles.WriteAsync(path, policy);

        var duplicate = new ClientEnrollment.ClientPolicyEdit("pc-a", "add-track", Track: "demo:prod:stable");
        Assert.False((await ClientEnrollment.PreviewClientEditAsync(fixture.Settings, duplicate)).Changed);
        var track = new ClientEnrollment.ClientPolicyEdit("pc-a", "add-track", Track: "demo:dev:beta");
        var address = new ClientEnrollment.ClientPolicyEdit("pc-a", "set-address", Address: "192.0.2.60");
        var before = fixture.Snapshot();
        var stale = await ClientEnrollment.PreviewClientEditAsync(fixture.Settings, track);
        Assert.Equal(before, fixture.Snapshot());
        var addressPreview = await ClientEnrollment.PreviewClientEditAsync(fixture.Settings, address);
        await ClientEnrollment.ApplyClientEditAsync(fixture.Settings, address, addressPreview.Confirmation);
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.ApplyClientEditAsync(fixture.Settings, track, stale.Confirmation));

        var preview = await ClientEnrollment.PreviewClientEditAsync(fixture.Settings, track);
        await ClientEnrollment.ApplyClientEditAsync(fixture.Settings, track, preview.Confirmation);
        var applied = fixture.Snapshot();
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.ApplyClientEditAsync(fixture.Settings, track, preview.Confirmation));
        Assert.Equal(applied, fixture.Snapshot());
        var actual = Assert.Single((await JsonFiles.ReadAsync<AccessPolicy>(path)).Clients);
        Assert.Equal("1.0", Assert.Single(actual.Grants.Single(grant => grant.ProjectId == "demo" && grant.Environment == "prod").Versions));
        Assert.Empty(actual.UploadGrants ?? []);

        await ClientEnrollment.ChangeClientAsync(fixture.Settings, "revoke", "pc-a", null, false);
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.PreviewClientEditAsync(fixture.Settings, track));
    }

    [Fact]
    public async Task RegisteredPcTrackAdditionRejectsAnOrphanedUploadGrant()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "pc-a-key");
        Assert.Equal(0, (await fixture.RunAsync()).Code);
        var policy = await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath);
        Assert.Single(policy.Clients).UploadGrants = ["upload:demo:dev:beta"];
        await JsonFiles.WriteAsync(fixture.Settings.PolicyPath, policy);
        var before = fixture.Snapshot();

        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.PreviewClientEditAsync(fixture.Settings,
            new("pc-a", "add-track", Track: "demo:dev:beta")));
        Assert.Equal(before, fixture.Snapshot());
    }

    [Fact]
    public async Task RegisteredPcCanAddFirstTrackWhenLegacyPolicyOmittedGrants()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "pc-a-key");
        Assert.Equal(0, (await fixture.RunAsync()).Code);
        var path = fixture.Settings.PolicyPath;
        await File.WriteAllTextAsync(path, """
            {"clients":[{"id":"pc-a","addresses":["192.0.2.44"],"operatorNote":"preserve"}]}
            """);

        var edit = new ClientEnrollment.ClientPolicyEdit("pc-a", "add-track", Track: "demo:prod:stable");
        var preview = await ClientEnrollment.PreviewClientEditAsync(fixture.Settings, edit);
        Assert.Empty(preview.Before!.Grants);
        await ClientEnrollment.ApplyClientEditAsync(fixture.Settings, edit, preview.Confirmation);

        using var applied = JsonDocument.Parse(await File.ReadAllTextAsync(path));
        var pc = applied.RootElement.GetProperty("clients")[0];
        Assert.Equal("preserve", pc.GetProperty("operatorNote").GetString());
        Assert.Equal("demo", pc.GetProperty("grants")[0].GetProperty("projectId").GetString());
        Assert.False(pc.TryGetProperty("uploadGrants", out _));
    }

    [Theory]
    [InlineData("before-policy")]
    [InlineData("after-policy")]
    [InlineData("after-audit-head")]
    public async Task RegisteredPcTrackRecoveryResumesOnlyTheApprovedEditAndAuditsOnce(string boundary)
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "pc-a-key");
        Assert.Equal(0, (await fixture.RunAsync()).Code);
        var track = new ClientEnrollment.ClientPolicyEdit("pc-a", "add-track", Track: "demo:dev:beta");
        var preview = await ClientEnrollment.PreviewClientEditAsync(fixture.Settings, track);
        Action fail = () => throw new IOException("injected client policy interruption");
        try
        {
            if (boundary == "after-audit-head")
                AuthorityDisk.Boundary.Value = point => { if (point == AuthorityBoundary.HeadDirectoryFlush) fail(); };
            await Assert.ThrowsAnyAsync<IOException>(() => ClientEnrollment.ApplyClientEditAsync(fixture.Settings, track, preview.Confirmation,
                boundary == "before-policy" ? fail : null, boundary == "after-policy" ? fail : null));
        }
        finally { AuthorityDisk.Boundary.Value = null; }

        Assert.Equal(track, await ClientEnrollment.PendingClientEditAsync(fixture.Settings));
        Assert.Equal(503, await ClientEnrollment.PendingClientStatusAsync(fixture.Settings.Root, "pc-a"));
        Assert.Null(await ClientEnrollment.PendingClientStatusAsync(fixture.Settings.Root, "pc-b"));
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.PreviewClientEditAsync(fixture.Settings,
            track with { Track = "wrong:prod:stable" }));
        var recovery = await ClientEnrollment.PreviewClientEditAsync(fixture.Settings, track);
        Assert.True(recovery.Resumed);
        Assert.NotEqual(preview.Confirmation, recovery.Confirmation);
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.ApplyClientEditAsync(fixture.Settings, track, preview.Confirmation));
        if (boundary == "after-policy")
        {
            using var input = new StringReader("13\n1\nNO\n13\n1\ny\n0\n");
            using var transcript = new StringWriter();
            await new OperationsConsole(fixture.Settings, Path.Combine(fixture.Root, "server.json"), input, transcript, true).RunAsync();
            Assert.Contains("확인 입력 불일치 · 변경하지 않았습니다.", transcript.ToString());
            Assert.Contains("등록 PC 정책 변경 완료 · pc-a", transcript.ToString());
        }
        else await ClientEnrollment.ApplyClientEditAsync(fixture.Settings, track, recovery.Confirmation);
        Assert.Null(await ClientEnrollment.PendingClientEditAsync(fixture.Settings));
        var applied = fixture.Snapshot();
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.ApplyClientEditAsync(fixture.Settings, track, recovery.Confirmation));
        Assert.Equal(applied, fixture.Snapshot());
        var authority = AuthorityStore.InspectExisting(fixture.Settings.Root);
        Assert.Single(authority.Store.ReadAudit(authority), row => row.Action == "client-track-added");
    }

    [Fact]
    public void ObservationDigestUsesPlatformIndependentJson()
    {
        var request = new DeviceEnrollmentBundle(1, "pc-a", "pc-a-key", "test\nkey", "fixture", ["192.0.2.44"],
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        const string expected = "e3c21c6ac284bfee829e0dece478c0bc23aea47cbfb7e31d972c3eb77a2fccf0";
        Assert.Equal(expected, request.ObservationDigest());
        Assert.Equal(expected, (request with { Observation = new("192.0.2.44", 0, "proof") }).ObservationDigest());
    }

    [Fact]
    public async Task SingleRequestPreviewUsesBoundServerObservationAndRejectsStaleConfirmation()
    {
        using var fixture = new Fixture();
        fixture.Settings.AuthenticationMode = "request-signature-v1";
        fixture.Settings.ListenUrl = "http://127.0.0.1:0";
        fixture.Settings.SigningKeyPath = Path.Combine(fixture.Root, "release-key.pem");
        await fixture.InitializeAsync();
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await File.WriteAllTextAsync(fixture.Settings.SigningKeyPath, signer.ExportPkcs8PrivateKeyPem());
        var bundle = await fixture.AddBundleAsync("pc-a", "pc-a-key");
        var path = Path.Combine(fixture.Root, "bundles", "pc-a.enroll.json");
        EnrollmentObservation? receipt;
        await using (var app = DistributionHttp.CreateApplication(new IntakeStore(fixture.Settings)))
        {
            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            var target = "/api/v1/auth/challenge?enrollmentDigest=" + bundle.ObservationDigest();
            using (var noProxy = await http.GetAsync(target)) Assert.Equal(HttpStatusCode.BadRequest, noProxy.StatusCode);
            http.DefaultRequestHeaders.Add("X-Distribution-Client-IP", "192.0.2.33");
            using var response = await http.GetAsync(target);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            receipt = await response.Content.ReadFromJsonAsync<EnrollmentObservation>(JsonFiles.Options);
            using var mixed = await http.GetAsync(target + "&keyId=pc-a-key");
            Assert.Equal(HttpStatusCode.BadRequest, mixed.StatusCode);
            await app.StopAsync();
        }
        Assert.NotNull(receipt);
        Assert.Equal("192.0.2.33", receipt.Address);
        await JsonFiles.WriteAsync(path, bundle with { Observation = receipt });

        var options = new EnrollmentOptions("", "", "", ["demo:dev:beta"], true, true, path, Address: "192.0.2.44");
        using var output = new StringWriter();
        var before = fixture.Snapshot();
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.RunSingleAsync(fixture.Settings,
            options with { Address = null }, TextWriter.Null));
        var fingerprint = await ClientEnrollment.RunSingleAsync(fixture.Settings, options, output);
        Assert.Equal(before, fixture.Snapshot());
        using var preview = JsonDocument.Parse(output.ToString());
        Assert.Equal("198.51.100.3", preview.RootElement.GetProperty("reportedAddresses")[0].GetString());
        Assert.Equal("192.0.2.33", preview.RootElement.GetProperty("serverObservedAddress").GetString());
        Assert.Equal("192.0.2.44", preview.RootElement.GetProperty("grantedAddresses")[0].GetString());
        Assert.DoesNotContain(receipt.Proof, output.ToString());

        var firstDisplay = await EnrollmentInputs.ReadRequestAsync(fixture.Settings, path, null);
        await fixture.AddBundleAsync("pc-a", "pc-a-key");
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.RunSingleAsync(fixture.Settings,
            options with { DisplayedRequestSha256 = firstDisplay.RequestSha256 }, TextWriter.Null));
        await JsonFiles.WriteAsync(path, bundle with { Observation = receipt with { Address = "192.0.2.34" } });
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.RunSingleAsync(fixture.Settings,
            options with { DisplayedRequestSha256 = firstDisplay.RequestSha256 }, TextWriter.Null));
        await JsonFiles.WriteAsync(path, bundle with { HostName = "changed", Observation = receipt });
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.RunSingleAsync(fixture.Settings,
            options with { DryRun = false, Confirmation = fingerprint }, TextWriter.Null));
        await JsonFiles.WriteAsync(path, bundle with { Observation = receipt });
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.RunSingleAsync(fixture.Settings,
            options with { Address = "192.0.2.34", DryRun = false, Confirmation = fingerprint }, TextWriter.Null));
        Assert.Equal(before, fixture.Snapshot());

        await ClientEnrollment.RunSingleAsync(fixture.Settings, options with { DryRun = false, Confirmation = fingerprint }, TextWriter.Null);
        var current = Assert.Single((await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath)).Clients);
        Assert.Equal("192.0.2.44", Assert.Single(current.Addresses));
        Assert.Equal("upload:demo:dev:beta", Assert.Single(current.UploadGrants!));
        var registered = fixture.Snapshot();
        await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.RunSingleAsync(fixture.Settings,
            options with { Address = "192.0.2.34" }, TextWriter.Null));
        Assert.Equal(registered, fixture.Snapshot());
    }

    [Fact]
    public async Task SingleEnrollmentRejectsAConflictingKeyWithABoundSignedResult()
    {
        using var fixture = new Fixture();
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        fixture.Settings.SigningKeyPath = Path.Combine(fixture.Root, "receipt-key.pem");
        await fixture.InitializeAsync();
        await File.WriteAllTextAsync(fixture.Settings.SigningKeyPath, signer.ExportPkcs8PrivateKeyPem());
        var request = await fixture.AddBundleAsync("demo-pc", "demo-pc-key");
        using var existing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        fixture.Keys.Add("demo-pc", new(1, request.KeyId, existing.ExportSubjectPublicKeyInfoPem()));
        var path = Path.Combine(fixture.Root, "bundles", "demo-pc.enroll.json");
        var hash = await EnrollmentInputs.ReadRequestAsync(fixture.Settings, path, null);
        var options = new EnrollmentOptions("", "", "", ["demo:prod:stable"], true, false, path, Address: "192.0.2.44");

        var rejection = await RejectAsync();
        Assert.Equal(EnrollmentRejection.ExistingKey, rejection.Reason);
        Assert.True(rejection.CanReset);

        fixture.Keys.Add("another-pc", new(1, "another-key", request.PublicKeyPem));
        rejection = await RejectAsync();
        Assert.Equal(EnrollmentRejection.ExistingKey, rejection.Reason);
        Assert.False(rejection.CanReset);

        async Task<EnrollmentRejectionResult> RejectAsync()
        {
            using var output = new StringWriter();
            var before = fixture.Snapshot();
            await Assert.ThrowsAsync<EnrollmentInputException>(() => ClientEnrollment.RunSingleAsync(fixture.Settings, options, output));
            Assert.Equal(before, fixture.Snapshot());
            var receipt = Assert.Single(output.ToString().Split(Environment.NewLine),
                line => line.StartsWith(EnrollmentRejection.ReceiptPrefix, StringComparison.Ordinal));
            return EnrollmentRejection.VerifyReceipt(receipt, RequestSignatures.Origin(new Uri(fixture.Settings.PublicUrl)),
                hash.RequestSha256!, fixture.Settings.SigningKeyId, signer.ExportSubjectPublicKeyInfoPem(), DateTimeOffset.UtcNow);
        }
    }

    [Fact]
    public async Task AddressLabelIsOnlyDisplayMetadata()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var bundle = await fixture.AddBundleAsync("pc-a", "key-a");
        var folder = Path.Combine(fixture.Root, "bundles");
        File.Move(Path.Combine(folder, "pc-a.enroll.json"), Path.Combine(folder, "pc-a@192.0.2.7.enroll.json"));
        var before = fixture.Snapshot();
        var output = await fixture.RunAsync(extra: ["--dry-run"]);
        Assert.Equal(0, output.Code);
        Assert.Contains("Display address 192.0.2.7 differs", output.Output);
        Assert.Equal(before, fixture.Snapshot());
        Assert.Equal(0, (await fixture.RunAsync()).Code);
        var policy = await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath);
        Assert.Equal(bundle.Ipv4Addresses, Assert.Single(policy.Clients).Addresses);
        var key = Assert.Single(fixture.Keys.List());
        Assert.Equal("pc-a", key.ClientId);
        Assert.Equal("key-a", key.KeyId);
    }

    [Fact]
    public async Task ClientManagementDryRunAndInterruptedRevokePreserveAuditAndOtherClients()
    {
        using var fixture = new Fixture();
        fixture.Settings.AuthenticationMode = "request-signature-v1";
        fixture.Settings.HttpUploads = new(Enabled: true);
        await fixture.InitializeAsync();
        var bundle = await fixture.AddBundleAsync("pc-a", "key-a");
        await fixture.AddBundleAsync("pc-b", "key-b");
        Assert.Equal(0, (await fixture.RunAsync(extra: ["--allow-upload"])).Code);
        var untouched = fixture.Snapshot();
        await ClientEnrollment.ChangeClientAsync(fixture.Settings, "set-address", "pc-a", "192.0.2.0/24", true);
        await ClientEnrollment.ChangeClientAsync(fixture.Settings, "revoke", "pc-a", null, true);
        Assert.Equal(untouched, fixture.Snapshot());
        await Assert.ThrowsAsync<InvalidDataException>(() => ClientEnrollment.ChangeClientAsync(fixture.Settings, "revoke", "missing", null, false));
        Assert.Equal(untouched, fixture.Snapshot());

        await ClientEnrollment.ChangeClientAsync(fixture.Settings, "set-address", "pc-a", "192.0.2.0/24", false);
        var beforeNoOp = fixture.Snapshot();
        await ClientEnrollment.ChangeClientAsync(fixture.Settings, "set-address", "pc-a", "192.0.2.0/24", false);
        Assert.Equal(beforeNoOp, fixture.Snapshot());
        var listed = (await ClientEnrollment.ListClientsAsync(fixture.Settings)).Single(row => row.ClientId == "pc-a");
        Assert.True(listed.HasUploadPermission);
        Assert.NotNull(listed.RegisteredAtUtc);
        Assert.Equal("192.0.2.0/24", Assert.Single(listed.Addresses));

        await Assert.ThrowsAsync<IOException>(() => ClientEnrollment.ChangeClientAsync(fixture.Settings, "revoke", "pc-a", null, false,
            () => throw new IOException("interrupted before policy rename")));
        Assert.True(fixture.Keys.List().Single(key => key.KeyId == "key-a").Revoked);
        Assert.Equal(1, (await fixture.RunAsync(extra: ["--allow-upload"])).Code);
        await ClientEnrollment.ChangeClientAsync(fixture.Settings, "revoke", "pc-a", null, false);
        var rows = await ClientEnrollment.ListClientsAsync(fixture.Settings);
        var disabled = rows.Single(row => row.ClientId == "pc-a");
        Assert.True(disabled.ClientRevoked);
        Assert.Empty(disabled.Addresses);
        Assert.Empty(disabled.Grants);
        Assert.Empty(disabled.UploadGrants);
        var policy = await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath);
        var persisted = policy.Clients.Single(row => row.Id == "pc-a");
        Assert.Empty(persisted.Addresses);
        Assert.Empty(persisted.Grants);
        Assert.Empty(persisted.UploadGrants!);
        Assert.True(rows.Single(row => row.ClientId == "pc-b").HasUploadPermission);
        Assert.Throws<InvalidDataException>(() => fixture.Keys.Add("pc-a", new(1, "new-key", bundle.PublicKeyPem)));
        Assert.Equal(1, (await fixture.RunAsync()).Code);
        var store = new IntakeStore(fixture.Settings);
        var audit = store.Authority.ReadAudit(store.Authority.ReadSnapshot()).ToArray();
        Assert.Single(audit, row => row.Action == "client-address-changed" && row.Job.StartsWith("pc-a/", StringComparison.Ordinal));
        Assert.Single(audit, row => row.Action == "client-revoked" && row.Job.StartsWith("pc-a/", StringComparison.Ordinal));
    }
    [Fact]
    public async Task BatchRevokeRequiresExactIdsAndResumesAfterAnAuthorityCommit()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        foreach (var id in new[] { "pc-a", "pc-b", "pc-c" }) await fixture.AddBundleAsync(id, id + "-key");
        Assert.Equal(0, (await fixture.RunAsync()).Code);
        new ClientContacts(fixture.Settings.Root).Record("pc-a", "UE-DT-Launcher/1.1.5");
        using var output = new StringWriter();
        var before = fixture.Snapshot();
        Assert.Equal(0, await Revoke("pc-b,pc-a", "", dryRun: true));
        Assert.Contains("최근 7일", output.ToString());
        Assert.Contains("1.1.5", output.ToString());
        Assert.Equal(1, await Revoke("pc-b,pc-a", "y"));
        await Assert.ThrowsAsync<EnrollmentInputException>(() => Revoke("pc-a,missing", "pc-a,missing"));
        Assert.Equal(before, fixture.Snapshot());
        await Assert.ThrowsAsync<IOException>(() => Revoke("pc-b,pc-a", "pc-a,pc-b",
            stop: () => throw new IOException("interrupted after authority commit")));
        Assert.Equal(401, await ClientEnrollment.PendingClientStatusAsync(fixture.Settings.Root, "pc-a"));
        Assert.Equal(401, await ClientEnrollment.PendingClientStatusAsync(fixture.Settings.Root, "pc-b"));
        Assert.Null(await ClientEnrollment.PendingClientStatusAsync(fixture.Settings.Root, "pc-c"));
        Assert.All(fixture.Keys.List().Where(key => key.ClientId != "pc-c"), key => Assert.True(key.Revoked));
        await Assert.ThrowsAsync<ClientPolicyPendingException>(() => Revoke("pc-c", "pc-c"));
        Assert.Equal(0, await Revoke("pc-b,pc-a", "pc-a,pc-b"));
        Assert.Equal(0, await Revoke("pc-b,pc-a", ""));
        var policy = await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath);
        Assert.All(policy.Clients.Where(row => row.Id != "pc-c"), row =>
        {
            Assert.Empty(row.Grants);
            Assert.Empty(row.Addresses);
        });
        Assert.NotEmpty(policy.Clients.Single(row => row.Id == "pc-c").Grants);
        var store = new IntakeStore(fixture.Settings);
        Assert.Equal(2, store.Authority.ReadAudit(store.Authority.ReadSnapshot()).Count(row => row.Action == "client-revoked"));

        async Task<int> Revoke(string ids, string answer, bool dryRun = false, Action? stop = null)
        {
            using var input = new StringReader(answer + "\n");
            return await ClientEnrollment.RevokeClientsAsync(fixture.Settings, ids, new OperationsConsolePrompt(input, output),
                output, dryRun, true, default, stop);
        }
    }

    [Fact]
    public async Task AllowUploadEnrollmentUsesExistingPolicyAndDoesNotBroadenReadGrants()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "key-a");
        await fixture.AddBundleAsync("pc-b", "key-b");
        await File.WriteAllTextAsync(fixture.Settings.PolicyPath, """
            {"clients":[{"id":"pc-a","addresses":["198.51.100.3"],"grants":[
              {"projectId":"existing","environment":"prod","channel":"stable","versions":["1.0.0"]}]}]}
            """);
        var before = fixture.Snapshot();
        Assert.Equal(0, (await fixture.RunAsync(extra: ["--dry-run", "--allow-upload"])).Code);
        Assert.Equal(before, fixture.Snapshot());
        Assert.Equal(0, (await fixture.RunAsync(extra: ["--allow-upload"])).Code);
        var policy = await JsonFiles.ReadAsync<AccessPolicy>(fixture.Settings.PolicyPath);
        var existing = policy.Clients.Single(row => row.Id == "pc-a");
        Assert.Equal("upload:existing:prod:stable", Assert.Single(existing.UploadGrants!));
        Assert.Equal("1.0.0", Assert.Single(Assert.Single(existing.Grants).Versions));
        var added = policy.Clients.Single(row => row.Id == "pc-b");
        Assert.Equal("upload:demo:prod:stable", Assert.Single(added.UploadGrants!));
    }

    [Theory]
    [InlineData("invalid-ip", "Invalid observed IPv4")]
    [InlineData("duplicate-key", "duplicate key ID")]
    [InlineData("different-pem", "different client or public key")]
    [InlineData("different-client", "different client or public key")]
    [InlineData("invalid-grant", "Grant 1")]
    [InlineData("private-pem", "invalid schema")]
    [InlineData("invalid-policy", "Access policy failed validation")]
    public async Task InvalidBatchKeepsStoreAndPolicy(string failure, string message)
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var first = await fixture.AddBundleAsync("pc-a", "key-a");
        await fixture.AddBundleAsync("pc-b", failure == "duplicate-key" ? "key-a" : "key-b");
        await fixture.AddBundleAsync("pc-c", "key-c", invalidAddress: failure == "invalid-ip", privatePem: failure == "private-pem");
        if (failure == "different-pem")
        {
            using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            fixture.Keys.Add(first.ClientId, new(1, first.KeyId, other.ExportSubjectPublicKeyInfoPem()));
        }
        if (failure == "different-client") fixture.Keys.Add("other-pc", new(1, first.KeyId, first.PublicKeyPem));
        if (failure == "invalid-policy") await File.WriteAllTextAsync(fixture.Settings.PolicyPath, "{\"clients\":null}");

        var before = fixture.Snapshot();
        var run = await fixture.RunAsync(grant: failure == "invalid-grant" ? "demo:prod" : "demo:prod:stable");
        Assert.Equal(1, run.Code);
        Assert.Contains(message, run.Error);
        Assert.DoesNotContain("PRIVATE KEY", run.Error + run.Output);
        Assert.Equal(before, fixture.Snapshot());
    }

    [Fact]
    public async Task DryRunAndReplayLeaveTreeUnchangedAndRetainExistingPolicy()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "key-a");
        await fixture.AddBundleAsync("pc-b", "key-b");
        var oldPolicy = """
            {"note":"keep", "Clients":[{"id":"pc-a","addresses":["127.0.0.1"],"grants":[],"note":23}]}
            """;
        await File.WriteAllTextAsync(fixture.Settings.PolicyPath, oldPolicy);
        var before = fixture.Snapshot();
        var dry = await fixture.RunAsync(extra: ["--dry-run"]);
        Assert.Equal(0, dry.Code);
        Assert.Equal(before, fixture.Snapshot());

        var applied = await fixture.RunAsync();
        Assert.Equal(0, applied.Code);
        using var plan = JsonDocument.Parse(applied.Output);
        Assert.Equal("기존 항목 유지", plan.RootElement.GetProperty("clients")[0].GetProperty("policy").GetString());
        Assert.Equal(2, fixture.Keys.List().Count);
        using var merged = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Settings.PolicyPath));
        using var original = JsonDocument.Parse(oldPolicy);
        Assert.Equal("keep", merged.RootElement.GetProperty("note").GetString());
        var clients = merged.RootElement.GetProperty("Clients");
        Assert.Equal(JsonSerializer.Serialize(original.RootElement.GetProperty("Clients")[0]), JsonSerializer.Serialize(clients[0]));
        Assert.Equal("pc-b", clients[1].GetProperty("id").GetString());

        var after = fixture.Snapshot();
        var replay = await fixture.RunAsync();
        Assert.Equal(0, replay.Code);
        Assert.Equal(after, fixture.Snapshot());
    }

    [Theory]
    [InlineData("127.1")]
    [InlineData("0177.0.0.1")]
    [InlineData("127.0.0.0/024")]
    [InlineData("010.1.2.0/24")]
    public async Task NoncanonicalCsvRowRejectsWholeTree(string address)
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "key-a");
        await fixture.AddBundleAsync("pc-b", "key-b");
        await fixture.AddBundleAsync("pc-c", "key-c");
        var csv = Path.Combine(fixture.Root, "addresses.csv");
        await File.WriteAllTextAsync(csv, $"clientId,address\npc-a,127.0.0.1\npc-b,{address}\npc-c,127.0.0.0/24\n");
        var marker = Path.Combine(fixture.Settings.Root, ".hidden");
        await File.WriteAllTextAsync(marker, "keep");
        if (OperatingSystem.IsWindows()) File.SetAttributes(marker, FileAttributes.Hidden);
        Directory.CreateDirectory(Path.Combine(fixture.Settings.Root, ".empty"));
        var before = fixture.Snapshot();

        var run = await fixture.RunAsync(extra: ["--address-source", "file:" + csv]);

        Assert.Equal(1, run.Code);
        Assert.Contains("Address CSV row 3", run.Error);
        Assert.Empty(fixture.Keys.List());
        Assert.Equal(before, fixture.Snapshot());
    }

    [Fact]
    public async Task SingleKeyWriterWinningBeforeEnrollmentPreventsPartialBatch()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "key-a");
        var last = await fixture.AddBundleAsync("pc-z", "key-z");
        string[]? winnerSnapshot = null;

        var run = await fixture.RunAsync(beforeWriter: () =>
        {
            fixture.Keys.Add("other-pc", new(1, last.KeyId, last.PublicKeyPem));
            winnerSnapshot = fixture.Snapshot();
        });

        Assert.Equal(1, run.Code);
        Assert.Contains("already registered", run.Error);
        Assert.Equal("other-pc", Assert.Single(fixture.Keys.List()).ClientId);
        Assert.Equal(winnerSnapshot, fixture.Snapshot());
    }

    [Fact]
    public async Task EnrollmentHoldsSingleKeyWriterOutUntilPolicyPublication()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "key-a");
        await fixture.AddBundleAsync("pc-z", "key-z");
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var outsider = new DevicePublicKey(1, "outside", key.ExportSubjectPublicKeyInfoPem());
        using var started = new ManualResetEventSlim();
        Task? writer = null;
        bool completedBeforePublication = false;

        var run = await fixture.RunAsync(beforeReplace: () =>
        {
            writer = Task.Factory.StartNew(() =>
            {
                started.Set();
                fixture.Keys.Add("outside", outsider);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
            completedBeforePublication = writer.Wait(TimeSpan.FromMilliseconds(250));
        });

        await Assert.IsAssignableFrom<Task>(writer).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(0, run.Code);
        Assert.False(completedBeforePublication);
        Assert.Equal(3, fixture.Keys.List().Count);
        Assert.Equal(2, (await new FileAccessPolicyProvider(fixture.Settings.PolicyPath).LoadAsync(default)).Clients.Count);
    }

    [Fact]
    public async Task InterruptedAfterKeyRegistrationReplaysPolicyOnly()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "key-a");
        await fixture.AddBundleAsync("pc-b", "key-b");
        await fixture.AddBundleAsync("pc-c", "key-c");
        var before = File.ReadAllBytes(fixture.Settings.PolicyPath);
        var run = await fixture.RunAsync(beforeReplace: () => throw new IOException("Test interruption."));
        Assert.Equal(1, run.Code);
        Assert.Equal(3, fixture.Keys.List().Count);
        Assert.Equal(before, File.ReadAllBytes(fixture.Settings.PolicyPath));
        var authority = AuthorityStore.InspectExisting(fixture.Settings.Root);
        var auth = File.ReadAllBytes(authority.Store.DataPath("HEAD"));
        Assert.Equal(1, authority.Generation);
        Assert.Equal(3, authority.Store.ReadAudit(authority).Count(entry => entry.Action == "device-key-added"));
        var recovery = await fixture.RunAsync();
        Assert.Equal(0, recovery.Code);
        using var result = JsonDocument.Parse(recovery.Output);
        Assert.Equal(0, result.RootElement.GetProperty("keysToAdd").GetInt32());
        Assert.Equal(3, result.RootElement.GetProperty("policiesToAdd").GetInt32());
        Assert.Equal(auth, File.ReadAllBytes(authority.Store.DataPath("HEAD")));
        Assert.Empty(Directory.EnumerateFiles(fixture.Settings.Root, "*.db*", SearchOption.AllDirectories));
        Assert.Equal(3, (await new FileAccessPolicyProvider(fixture.Settings.PolicyPath).LoadAsync(default)).Clients.Count);
        Assert.Empty(Directory.EnumerateFiles(fixture.Root, "*.tmp"));
    }

    [Fact]
    public async Task ReadOnlyValidationNeverLatchesAnExpiredRegistration()
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        var existing = await fixture.AddBundleAsync("pc-a", "key-a");
        fixture.Keys.Add(existing.ClientId, new(1, existing.KeyId, existing.PublicKeyPem), DateTimeOffset.UtcNow.AddDays(-1));
        var before = fixture.Snapshot();
        var dry = await fixture.RunAsync(extra: ["--dry-run"]);
        Assert.Equal(0, dry.Code);
        Assert.False(Assert.Single(fixture.Keys.List()).Expired);
        Assert.Equal(before, fixture.Snapshot());
    }

    [Fact]
    public async Task LinuxPolicyPreservesExtendedAclOrRejectsBeforeAddingKeys()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        await fixture.InitializeAsync();
        await fixture.AddBundleAsync("pc-a", "key-a");
        var policy = fixture.Settings.PolicyPath;
        var acl = Convert.FromHexString("0200000001000600FFFFFFFF02000400FEFF000004000000FFFFFFFF10000400FFFFFFFF20000000FFFFFFFF");
        if (setxattr(policy, "system.posix_acl_access", acl, (nuint)acl.Length, 0) != 0)
        {
            Assert.Equal(95, Marshal.GetLastPInvokeError()); // EOPNOTSUPP
            var before = fixture.Snapshot();
            Assert.Equal(1, (await fixture.RunAsync()).Code);
            Assert.Empty(fixture.Keys.List());
            Assert.Equal(before, fixture.Snapshot());
            return;
        }
        using var source = LinuxFileAccess.OpenRegularRead(policy);
        var original = LinuxFileAccess.ReadMetadata(source.SafeFileHandle);
        Assert.Equal(acl, original.PosixAcl);

        Assert.Equal(0, (await fixture.RunAsync()).Code);

        using var replacement = LinuxFileAccess.OpenRegularRead(policy);
        var current = LinuxFileAccess.ReadMetadata(replacement.SafeFileHandle);
        Assert.NotEqual(original.File.Inode, current.File.Inode);
        Assert.True(original.HasSameAccess(current));
        Assert.Single(fixture.Keys.List());
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int setxattr(string path, string name, byte[] value, nuint length, int flags);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingStoreNeverInitializes(bool dryRun)
    {
        using var fixture = new Fixture();
        await fixture.InitializeAsync(createStore: false);
        await fixture.AddBundleAsync("pc-a", "key-a");
        var before = fixture.Snapshot();
        var run = await fixture.RunAsync(extra: dryRun ? ["--dry-run"] : []);
        Assert.Equal(1, run.Code);
        Assert.Equal(before, fixture.Snapshot());
        Assert.False(Directory.Exists(fixture.Settings.Root));
    }

    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "uedt-enroll-" + Guid.NewGuid().ToString("N"));
        internal DistributionSettings Settings { get; }
        internal DistributionDeviceKeys Keys { get; private set; } = null!;
        private string Config => Path.Combine(Root, "server.json");
        private string Bundles => Path.Combine(Root, "bundles");

        internal Fixture() => Settings = new() { Root = Path.Combine(Root, "store"), PolicyPath = Path.Combine(Root, "policy.json") };

        internal async Task InitializeAsync(bool createStore = true)
        {
            Directory.CreateDirectory(Bundles);
            await JsonFiles.WriteAsync(Config, Settings);
            await JsonFiles.WriteAsync(Settings.PolicyPath, new AccessPolicy());
            if (createStore)
            {
                Directory.CreateDirectory(Settings.Root);
                Keys = new(new IntakeStore(Settings));
            }
        }

        internal async Task<DeviceEnrollmentBundle> AddBundleAsync(string client, string id, bool invalidAddress = false, bool privatePem = false)
        {
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var bundle = new DeviceEnrollmentBundle(1, client, id, privatePem ? key.ExportPkcs8PrivateKeyPem() : key.ExportSubjectPublicKeyInfoPem(),
                "test-host", [invalidAddress ? "invalid" : "198.51.100.3"], DateTimeOffset.UtcNow);
            await JsonFiles.WriteAsync(Path.Combine(Bundles, client + ".enroll.json"), bundle);
            return bundle;
        }

        internal async Task<(int Code, string Output, string Error)> RunAsync(string grant = "demo:prod:stable", string[]? extra = null,
            Action? beforeReplace = null, Action? beforeWriter = null)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = await ClientEnrollment.RunAsync(["--from", Bundles, "--grant", grant, "--config", Config, .. extra ?? []], output, error, beforeReplace, beforeWriter);
            return (code, output.ToString(), error.ToString());
        }

        internal string[] Snapshot() => Directory.EnumerateFileSystemEntries(Root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(path => Directory.Exists(path) ? "directory:" + path :
                path + ":" + File.GetAttributes(path) + ":" + Convert.ToHexString(SHA256.HashData(ReadBytes(path)))).ToArray();

        internal static byte[] ReadBytes(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return bytes.ToArray();
        }

        public void Dispose()
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}
