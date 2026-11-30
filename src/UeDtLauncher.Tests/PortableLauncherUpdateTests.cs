using System.Net;
using System.ComponentModel;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class PortableLauncherUpdateTests
{
    private const string Origin = "https://localhost";
    private const string Platform = "windows-x64";
    private const string Version = "2.0.0";

    [Theory]
    [InlineData("catalog-signature")]
    [InlineData("manifest-signature")]
    [InlineData("file-hash")]
    [InlineData("cancelled-download")]
    [InlineData("catalog-expired")]
    public async Task StageRejectsUnverifiedOrIncompletePayload(string failure)
    {
        using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        using var client = fixture.Client(failure, cancel);
        if (failure == "cancelled-download")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Update.StageAsync(fixture.Config, "1.0.0", cancel.Token, client));
        else if (failure == "catalog-expired")
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                fixture.Update.StageAsync(fixture.Config, "1.0.0", cancel.Token, client));
            Assert.True(LauncherUpdateStartup.Expected(error));
        }
        else
            await Assert.ThrowsAnyAsync<CryptographicException>(() => fixture.Update.StageAsync(fixture.Config, "1.0.0", cancel.Token, client));

        Assert.Null(fixture.Update.ReadState().Pending);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, PortableLauncherUpdate.VersionsDirectory)));
    }

    [Fact]
    public async Task InterruptedCommitPreservesPreviousAndRejectsCandidateExactlyOnce()
    {
        using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        using var client = fixture.Client(null, cancel);
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", cancel.Token, client);
        var staged = fixture.Update.ReadState();
        var candidate = Assert.IsType<LauncherUpdateSlot>(staged.Pending);
        var previous = candidate with { Version = "1.0.0", ManifestHash = new string('7', 64) };
        fixture.Update.Save(staged with { Active = previous, Trial = candidate });
        var attempt = Guid.NewGuid().ToString("N");
        fixture.Update.WriteHealth(attempt, candidate);
        Assert.True(fixture.Update.HasHealth(attempt, candidate, Environment.ProcessId));
        Assert.False(fixture.Update.HasHealth(attempt, previous, Environment.ProcessId));
        Assert.False(fixture.Update.HasHealth(attempt, candidate, Environment.ProcessId + 1));
        Assert.False(fixture.Update.IsCommitted(attempt, candidate));

        RuntimeStatePersistence.Boundary.Value = (_, boundary) =>
        {
            if (boundary == "replace") throw new IOException("Simulated interruption before pointer commit");
        };
        try { Assert.Throws<IOException>(() => fixture.Update.Save(staged with { Active = candidate, Previous = previous, Pending = null })); }
        finally { RuntimeStatePersistence.Boundary.Value = null; }

        var recovered = fixture.Update.ReadState();
        Assert.Equal(previous, recovered.Active);
        Assert.Equal(candidate, recovered.Trial);
        fixture.Update.Reject(recovered, candidate, "interrupted-trial");
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", cancel.Token, client);
        recovered = fixture.Update.ReadState();
        Assert.Equal(previous, recovered.Active);
        Assert.Null(recovered.Trial);
        Assert.Null(recovered.Pending);
        Assert.Equal(candidate, Assert.Single(recovered.Failures!).Slot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ParentCannotCommitBeforeCandidatePreparesAndTakesSession(bool candidateTakesSession)
    {
        using var fixture = new Fixture();
        using var time = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var client = fixture.Client(null, time);
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", time.Token, client);
        var staged = fixture.Update.ReadState();
        var slot = Assert.IsType<LauncherUpdateSlot>(staged.Pending);
        var attempt = Guid.NewGuid().ToString("N");
        fixture.Update.Save(staged with { Trial = slot });
        using var parent = new NamedPipeServerStream(attempt, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var child = new NamedPipeClientStream(".", attempt, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(parent.WaitForConnectionAsync(time.Token), child.ConnectAsync(time.Token));
        var released = false;
        var accept = LauncherUpdateStartup.CompleteTrialAsync(parent, () => released = true, () => { },
            () => fixture.Update.Commit(staged, slot, attempt), time.Token);
        Assert.False(released);
        await child.WriteAsync(new byte[] { 1 }, time.Token);
        await LauncherUpdateStartup.ReadPhaseAsync(child, 2, time.Token);
        Assert.True(released);
        Assert.False(fixture.Update.IsCommitted(attempt, slot));
        if (!candidateTakesSession)
        {
            child.Dispose();
            await Assert.ThrowsAnyAsync<Exception>(() => accept);
            Assert.Equal(slot, fixture.Update.ReadState().Trial);
            return;
        }
        await child.WriteAsync(new byte[] { 3 }, time.Token);
        await LauncherUpdateStartup.ReadPhaseAsync(child, 4, time.Token);
        Assert.False(fixture.Update.IsCommitted(attempt, slot));
        await child.WriteAsync(new byte[] { 5 }, time.Token);
        await accept;
        Assert.True(fixture.Update.IsCommitted(attempt, slot));
        Assert.False(fixture.Update.IsCommitted(Guid.NewGuid().ToString("N"), slot));
    }

    [Theory]
    [InlineData("cancel-before-ack")]
    [InlineData("disconnect-before-ack")]
    [InlineData("exit-after-ack")]
    [InlineData("cancel-during-publication")]
    public async Task FinalAcknowledgementDeterminesCommitAcrossPipeAndProcessRaces(string outcome)
    {
        using var fixture = new Fixture();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var controller = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var previous = new LauncherUpdateSlot("1.0.0", new string('a', 64), Origin);
        var candidate = previous with { Version = "2.0.0" };
        var initial = new LauncherUpdateState(Active: previous, Pending: candidate, Trial: candidate);
        fixture.Update.Save(initial);
        var attempt = Guid.NewGuid().ToString("N");
        using var parent = new NamedPipeServerStream(attempt, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var child = new NamedPipeClientStream(".", attempt, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(parent.WaitForConnectionAsync(limit.Token), child.ConnectAsync(limit.Token));
        var operation = LauncherUpdateStartup.CompleteTrialAsync(parent, () => { }, () => { }, () =>
        {
            if (outcome == "exit-after-ack") throw new InvalidDataException("Owned candidate already exited.");
            fixture.Update.Commit(initial, candidate, attempt);
            controller.Cancel(); // The old implementation lost the final byte at this boundary.
        }, controller.Token);
        await child.WriteAsync(new byte[] { 1 }, limit.Token);
        await LauncherUpdateStartup.ReadPhaseAsync(child, 2, limit.Token);
        await child.WriteAsync(new byte[] { 3 }, limit.Token);
        await LauncherUpdateStartup.ReadPhaseAsync(child, 4, limit.Token);
        if (outcome == "cancel-during-publication")
        {
            await child.WriteAsync(new byte[] { 5 }, limit.Token);
            var decision = LauncherUpdateStartup.WaitForCommitAsync(child,
                () => fixture.Update.IsCommitted(attempt, candidate), controllerRequired: true);
            await operation.WaitAsync(limit.Token);
            Assert.True(await decision.WaitAsync(limit.Token));
            Assert.Equal(candidate, fixture.Update.ReadState().Active);
            Assert.True(fixture.Update.RejectCommitted(initial, candidate, attempt, "candidate-exited"));
            Assert.False(fixture.Update.RejectCommitted(initial, candidate, attempt, "candidate-exited"));
            Assert.Equal(previous, fixture.Update.ReadState().Active);
            return;
        }
        if (outcome == "cancel-before-ack") controller.Cancel();
        else if (outcome == "disconnect-before-ack") child.Dispose();
        else await child.WriteAsync(new byte[] { 5 }, limit.Token);
        var rejection = await Record.ExceptionAsync(() => operation.WaitAsync(limit.Token));
        Assert.True(rejection is InvalidDataException or IOException or OperationCanceledException);
        Assert.Equal(previous, fixture.Update.ReadState().Active);
        Assert.False(fixture.Update.IsCommitted(attempt, candidate));
    }

    [Fact]
    public async Task SchemaThreeManifestRejectsLegacySigningKeyEvenWhenConfigured()
    {
        using var fixture = new Fixture();
        using var legacy = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPath = Path.Combine(fixture.Root, "legacy.pem");
        File.WriteAllText(publicPath, legacy.ExportSubjectPublicKeyInfoPem());
        fixture.Config.ManifestPublicKeyPath = publicPath;
        const string payload = """{"appId":"ue-dt-launcher"}""";
        var legacySignature = Convert.ToBase64String(legacy.SignData(Encoding.UTF8.GetBytes(payload), HashAlgorithmName.SHA256));
        Assert.True(await PortableLauncherUpdate.VerifyManifestSignatureAsync(fixture.Config, payload, legacySignature, default));
        fixture.Config.SchemaVersion = 3;
        Assert.False(await PortableLauncherUpdate.VerifyManifestSignatureAsync(fixture.Config, payload, legacySignature, default));
        Assert.True(await PortableLauncherUpdate.VerifyManifestSignatureAsync(fixture.Config, payload, fixture.Sign(payload), default));
        var badSignature = JsonSerializer.Serialize(new DetachedSignatureEnvelope { KeyId = "fixture", Signature = "!" }, JsonFiles.Options);
        var invalid = await Assert.ThrowsAsync<FormatException>(() =>
            PortableLauncherUpdate.VerifyManifestSignatureAsync(fixture.Config, payload, badSignature, default));
        Assert.True(LauncherUpdateStartup.Expected(invalid));
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("execution denied")]
    [InlineData("timeout")]
    public void KnownSlotSelectionTriesPreviousAfterInvalidOrUnstartableActive(string failure)
    {
        var active = new LauncherUpdateSlot("3.0.0", new string('a', 64), Origin);
        var previous = active with { Version = "2.0.0" };
        var state = new LauncherUpdateState(Active: active, Previous: previous);
        var tokens = new List<CancellationToken>();
        var selected = LauncherUpdateStartup.UseKnownSlot(state, (slot, token) =>
        {
            tokens.Add(token);
            if (slot == previous) return slot;
            throw failure switch
            {
                "invalid" => new InvalidDataException("invalid state"),
                "execution denied" => new Win32Exception(5),
                _ => new OperationCanceledException(token)
            };
        });
        Assert.Equal(previous, selected);
        Assert.Equal(2, tokens.Distinct().Count());
    }

    [Fact]
    public async Task UnixSlotWithoutExecutePermissionIsNotOfferedForStart()
    {
        if (OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        using var time = new CancellationTokenSource();
        using var client = fixture.Client(null, time);
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", time.Token, client);
        var slot = Assert.IsType<LauncherUpdateSlot>(fixture.Update.ReadState().Pending);
        File.SetUnixFileMode(fixture.Update.Executable(slot), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        await Assert.ThrowsAsync<InvalidDataException>(() => fixture.Update.VerifySlotAsync(fixture.Config, slot, default));
    }

    [Fact]
    public void PlatformManagedRootCannotBecomePortableWithAnOverride()
    {
        using var fixture = new Fixture();
        var installed = ManagedLauncherPathLayout.SystemDefault().InstallRoot;
        var overridden = Path.Combine(fixture.Root, "test-agent");
        Assert.True(LauncherUpdateStartup.IsManagedRoot(Path.Combine(installed, "bin"), overridden));
        Assert.True(LauncherUpdateStartup.IsManagedRoot(overridden, overridden));
        Assert.False(LauncherUpdateStartup.IsManagedRoot(fixture.Root, overridden));
    }

    [Fact]
    public void StoreBudgetPreservesSlotsAndRecoversAbandonedDownloads()
    {
        using var fixture = new Fixture();
        var staging = Path.Combine(fixture.Root, "staging", "launcher", "2.0.0", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        var part = Path.Combine(staging, fixture.Update.ExecutableName);
        File.WriteAllText(part, "partial payload");
        var slots = Path.Combine(fixture.Root, PortableLauncherUpdate.VersionsDirectory);
        Directory.CreateDirectory(slots);
        var active = Path.Combine(slots, "active-slot");
        File.WriteAllText(active, "preserve");
        Assert.Throws<LauncherUpdateStorageLimitException>(() =>
            fixture.Update.CheckStoreBudget(PortableLauncherUpdate.MaxUpdateStoreBytes - 1));
        if (OperatingSystem.IsWindows())
        {
            using var locked = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read);
            fixture.Update.RecoverInterruptedDownloads();
            Assert.True(File.Exists(part));
        }
        fixture.Update.RecoverInterruptedDownloads();
        Assert.False(Directory.Exists(staging));
        Assert.Equal("preserve", File.ReadAllText(active));
        fixture.Update.CheckStoreBudget(PortableLauncherUpdate.MaxUpdateStoreBytes - 8);
    }

    [Theory]
    [InlineData("null-algorithm")]
    [InlineData("null-collection")]
    [InlineData("null-entry")]
    [InlineData("missing-field")]
    public async Task MalformedLauncherSignatureValuesAreRejectedAsData(string defect)
    {
        using var fixture = new Fixture();
        fixture.Config.SchemaVersion = 3;
        var json = System.Text.Json.Nodes.JsonNode.Parse(fixture.Sign("{}"))!.AsObject();
        switch (defect)
        {
            case "null-algorithm": json["algorithm"] = null; break;
            case "null-collection": json["acceptedSignatures"] = null; break;
            case "null-entry": json["acceptedSignatures"] = System.Text.Json.Nodes.JsonNode.Parse("[null]"); break;
            default: json.Remove("keyId"); break;
        }
        var error = await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await PortableLauncherUpdate.VerifyManifestSignatureAsync(fixture.Config, "{}", json.ToJsonString(), default));
        Assert.True(LauncherUpdateStartup.Expected(error));
    }

    [Fact]
    public void WindowsTrialReservesRealReceiverBeforeItCanSendReady()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var prefs = Path.Combine(fixture.Root, "ui-preferences.json");
        var (pipe, lockPath) = Gui.LauncherGuiInstance.Endpoint(prefs, LauncherEdition.General);
        using (var existing = Gui.LauncherGuiInstance.TryReserve(prefs, LauncherEdition.General))
        {
            Assert.NotNull(existing);
            Assert.Null(Gui.LauncherGuiInstance.TryReserve(prefs, LauncherEdition.General));
        }
        using (var external = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1,
                   PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            Assert.ThrowsAny<IOException>(() => Gui.LauncherGuiInstance.TryReserve(prefs, LauncherEdition.General));
            using var reopened = SingleInstanceLock.Acquire(lockPath);
        }
        using var valid = Gui.LauncherGuiInstance.TryReserve(prefs, LauncherEdition.General);
        Assert.NotNull(valid);
    }

    [Fact]
    public async Task WindowsCandidateHoldingTrialReceiverCannotBlockOperationalRollback()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var prefs = Path.Combine(fixture.Root, "ui-preferences.json");
        var attempt = Guid.NewGuid().ToString("N");
        using var trial = Gui.LauncherGuiInstance.TryReserve(prefs, LauncherEdition.General, attempt);
        Assert.NotNull(trial);
        trial.SetActivationHandler(_ => Task.FromResult(true));
        using (var controller = Gui.LauncherGuiInstance.TryReserve(prefs, LauncherEdition.General))
        {
            Assert.NotNull(controller);
            controller.SetActivationHandler(token => Gui.LauncherGuiInstance.ActivateTrialAsync(
                prefs, LauncherEdition.General, attempt, token));
            Assert.True(Gui.LauncherGuiInstance.ActivateExisting(prefs, LauncherEdition.General));
        }
        using var previous = Gui.LauncherGuiInstance.TryReserve(prefs, LauncherEdition.General);
        Assert.NotNull(previous);
        previous.SetActivationHandler(_ => Task.FromResult(true));
        Assert.True(Gui.LauncherGuiInstance.ActivateExisting(prefs, LauncherEdition.General));
        Assert.True(await Gui.LauncherGuiInstance.ActivateTrialAsync(prefs, LauncherEdition.General, attempt, default));
    }

    [Fact]
    public async Task StorageNoticeClearsWhenAuthenticatedRecommendationReturnsToCurrentVersion()
    {
        using var fixture = new Fixture();
        using var time = new CancellationTokenSource();
        using var client = fixture.Client(null, time);
        const string blocked = "3.0.0";
        fixture.Update.Save(new(StorageLimited: true, StorageLimitedVersion: blocked));
        Assert.Contains("4 GiB", fixture.Update.Notice);
        await fixture.Update.StageAsync(fixture.Config, Version, time.Token, client);
        Assert.False(fixture.Update.ReadState().StorageLimited);
        Assert.Null(fixture.Update.Notice);
        Assert.Null(fixture.Update.ReadState().Pending);
    }

    [Fact]
    public void WindowsSessionLockDistinguishesSharingConflictFromAccessDenied()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        Assert.True(fixture.Update.TrySession(out var first));
        using (first) Assert.False(fixture.Update.TrySession(out _));
        var lockFile = Path.Combine(fixture.Root, "launcher-update-state", "general.session.lock");
        File.SetAttributes(lockFile, FileAttributes.ReadOnly);
        try
        {
            var error = Assert.Throws<UnauthorizedAccessException>(() => fixture.Update.TrySession(out _));
            Assert.True(LauncherUpdateStartup.Expected(error));
        }
        finally { File.SetAttributes(lockFile, FileAttributes.Normal); }
        Assert.True(fixture.Update.TryLock(out var updateLease));
        updateLease!.Dispose();
        lockFile = Path.Combine(fixture.Root, "launcher-update-state", "general.lock");
        File.SetAttributes(lockFile, FileAttributes.ReadOnly);
        try { Assert.Throws<UnauthorizedAccessException>(() => fixture.Update.TryLock(out _)); }
        finally { File.SetAttributes(lockFile, FileAttributes.Normal); }
    }

    [Theory]
    [InlineData("candidate-exited", "시작 중 종료")]
    [InlineData("startup-timeout", "시작 시간 초과")]
    [InlineData("interrupted-trial", "교체가 중단")]
    [InlineData("untrusted failure display", "검증할 수 없음")]
    public void RollbackNoticeUsesVersionAndAllowlistedReason(string code, string expected)
    {
        var message = PortableLauncherUpdate.FailureNotice(new(new(Version, new string('7', 64), Origin), code));
        Assert.Contains(Version, message);
        Assert.Contains(expected, message);
        Assert.DoesNotContain(code, message);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public string Root { get; } = Directory.CreateTempSubdirectory("self-update-").FullName;
        public LauncherConfig Config { get; }
        public PortableLauncherUpdate Update { get; }

        public Fixture()
        {
            if (OperatingSystem.IsWindows())
            {
                using var identity = WindowsIdentity.GetCurrent();
                var acl = new DirectorySecurity();
                acl.SetAccessRuleProtection(true, false);
                acl.SetOwner(identity.User!);
                acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                new DirectoryInfo(Root).SetAccessControl(acl);
            }
            var publicKey = Path.Combine(Root, "key.pem");
            File.WriteAllText(publicKey, _key.ExportSubjectPublicKeyInfoPem());
            Config = new LauncherConfig
            {
                SchemaVersion = 2, RequireSignedManifests = true, DistributionServerUrl = Origin,
                CatalogUrl = Origin + "/api/v1/catalog", InstallDir = Path.Combine(Root, "app"),
                StateRootDir = Path.Combine(Root, "state"), LogDir = Path.Combine(Root, "logs"),
                Security = new LauncherSecurityConfig
                {
                    CredentialName = "fixture", TrustedSigningKeys = [new() { KeyId = "fixture", PublicKeyPath = publicKey }]
                }
            };
            Update = new PortableLauncherUpdate(Root, Platform, "general");
        }

        public HttpClient Client(string? failure, CancellationTokenSource cancel)
        {
            const string releasePath = "/releases/ue-dt-launcher/prod/stable/2.0.0/windows-x64/";
            const string entry = "UeDtLauncher.exe";
            const string developer = "UeDtLauncher.Developer.exe";
            const string descriptor = "launcher-build.json";
            var commit = new string('a', 40);
            var info = Version + "+" + commit;
            var files = new Dictionary<string, byte[]>
            {
                [entry] = [1], [developer] = [2],
                [descriptor] = JsonSerializer.SerializeToUtf8Bytes(new LauncherPayloadBuild(Version, commit, info, info), JsonFiles.Options)
            };
            var manifest = Json(new LauncherManifest
            {
                AppId = PortableLauncherUpdate.Project, Platform = Platform, Version = Version, EntryPoint = entry,
                BaseUrl = Origin + releasePath + "files",
                Files = files.Select(file => new ManifestFile
                {
                    Path = file.Key, Size = file.Value.Length, Sha256 = Convert.ToHexString(SHA256.HashData(file.Value))
                }).ToList()
            });
            var catalog = Json(new DistributionCatalog
            {
                SchemaVersion = 2, IssuedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O"),
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(failure == "catalog-expired" ? -1 : 1).ToString("O"),
                SelectionPolicy = CatalogRecommendation.ExplicitPolicy, Sequence = 2,
                Projects = [new DistributionProject
                {
                    ProjectId = PortableLauncherUpdate.Project,
                    Releases = [new DistributionRelease
                    {
                        Version = Version, Environment = "prod", Channel = "stable", Platform = Platform, IsLatest = true,
                        AllowedClientProfiles = ["general"], ManifestUrl = Origin + releasePath + "manifest.json",
                        ManifestSignatureUrl = Origin + releasePath + "manifest.json.sig"
                    }]
                }]
            });
            var envelope = new DistributionEnvelope(Convert.ToBase64String(Encoding.UTF8.GetBytes(catalog)),
                Sign(failure == "catalog-signature" ? "wrong catalog" : catalog));
            return new HttpClient(new MemoryHttp(path =>
            {
                if (path == "/api/v1/catalog") return new StringContent(Json(envelope));
                if (path == releasePath + "manifest.json") return new StringContent(manifest);
                if (path == releasePath + "manifest.json.sig") return new StringContent(Sign(failure == "manifest-signature" ? "wrong manifest" : manifest));
                var name = path[(path.LastIndexOf('/') + 1)..];
                if (name == entry && failure == "cancelled-download")
                {
                    cancel.Cancel();
                    cancel.Token.ThrowIfCancellationRequested();
                }
                return new ByteArrayContent(name == entry && failure == "file-hash" ? [7] : files[name]);
            }));
        }

        internal string Sign(string value) => Json(new DetachedSignatureEnvelope
        {
            KeyId = "fixture", Signature = Convert.ToBase64String(_key.SignData(Encoding.UTF8.GetBytes(value), HashAlgorithmName.SHA256))
        });
        private static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonFiles.Options);

        public void Dispose()
        {
            _key.Dispose();
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class MemoryHttp(Func<string, HttpContent> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = send(request.RequestUri!.AbsolutePath) });
    }
}
