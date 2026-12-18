using System.Net;
using System.Net.Http.Headers;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class PortableLauncherUpdateTests
{
    private const string Origin = "https://localhost";
    private const string Platform = "windows-x64";
    private const string Version = "2.0.0";

    [Theory]
    [InlineData("linux-x64")]
    [InlineData("windows-x64")]
    public async Task ActiveLauncherPathKeepsBaseForSignedPendingSlot(string platform)
    {
        using var fixture = new Fixture(platform);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline, "1.2.4");
        Assert.Equal(LauncherUpdateReason.Ready,
            await fixture.Update.StageAsync(fixture.Config, "1.2.3", deadline.Token, client));
        var before = fixture.Update.ReadState();
        Assert.Null(before.Active);
        Assert.NotNull(before.Pending);
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(8, await LauncherUpdateStartup.WriteActiveLauncherPathAsync(
            fixture.Update, fixture.Config, output, error, deadline.Token));
        Assert.Equal("", output.ToString());
        Assert.Equal("launcher-slot-absent", error.ToString().TrimEnd());
        Assert.Equal(before, fixture.Update.ReadState());
        if (platform == LauncherBuildInfo.Platform)
            await AssertDoctorPendingAsync(fixture, expected: true);
    }

    [Theory]
    [InlineData("linux-x64")]
    [InlineData("windows-x64")]
    public async Task ActiveLauncherPathKeepsConfirmedSlotUntilPendingTrialCommits(string platform)
    {
        using var fixture = new Fixture(platform);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var update = fixture.Update;
        using (var client = fixture.Client(null, deadline, "1.2.3"))
            Assert.Equal(LauncherUpdateReason.Ready, await update.StageAsync(fixture.Config, "1.2.2", deadline.Token, client));
        var staged = update.ReadState();
        var active = Assert.IsType<LauncherUpdateSlot>(staged.Pending);
        var attempt = Guid.NewGuid().ToString("N");
        update.Save(staged with { Trial = active, TrialAttempt = attempt });
        fixture.WriteCandidateProof(active, attempt);
        fixture.ConfirmAndCommit(active, attempt);
        using (var client = fixture.Client(null, deadline, "1.2.4"))
            Assert.Equal(LauncherUpdateReason.Ready, await update.StageAsync(fixture.Config, "1.2.3", deadline.Token, client));

        var pending = update.ReadState();
        Assert.Equal("1.2.4", pending.Pending?.Version);
        await AssertCurrentPath();
        if (platform == LauncherBuildInfo.Platform)
            await AssertDoctorPendingAsync(fixture, expected: false);
        update.Save(pending with { Trial = pending.Pending, TrialAttempt = Guid.NewGuid().ToString("N") });
        await AssertCurrentPath();
        update.Reject(update.ReadState(), pending.Pending!, "candidate-exited");
        await AssertCurrentPath();
        File.Delete(Path.Combine(fixture.Root, "launcher-update-state", attempt + ".confirmed"));
        await Assert.ThrowsAsync<InvalidDataException>(AssertCurrentPath);

        async Task AssertCurrentPath()
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(0, await LauncherUpdateStartup.WriteActiveLauncherPathAsync(
                update, fixture.Config, output, error, deadline.Token));
            Assert.Equal(update.Executable(active), output.ToString().TrimEnd());
            Assert.Equal("", error.ToString());
        }
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("payload")]
    [InlineData("missing-file")]
    [InlineData("origin")]
    [InlineData("lost-state")]
    [InlineData("rejected-windows")]
    [InlineData("rejected-tampered")]
    [InlineData("trial")]
    [InlineData("confirmation-without-active")]
    public async Task ActiveLauncherPathRejectsUnverifiedFirstUpdate(string scenario)
    {
        using var fixture = new Fixture(scenario switch
        {
            "rejected-windows" => "windows-x64",
            "rejected-tampered" => "linux-x64",
            _ => LauncherBuildInfo.Platform
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline);
        var update = fixture.Update;
        Assert.Equal(LauncherUpdateReason.Ready, await update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        var state = update.ReadState();
        var pending = Assert.IsType<LauncherUpdateSlot>(state.Pending);
        var binary = update.Executable(pending);
        switch (scenario)
        {
            case "signature": File.WriteAllText(Path.Combine(Path.GetDirectoryName(binary)!, "manifest.sig"), "invalid"); break;
            case "payload": File.WriteAllBytes(binary, [42]); break;
            case "missing-file": File.Delete(binary); break;
            case "origin": fixture.Config.DistributionServerUrl = "https://127.0.0.1"; break;
            case "lost-state": File.Delete(Path.Combine(fixture.Root, "launcher-update-state", "general.json")); break;
            case "rejected-windows": update.Reject(state, pending, "candidate-exited"); break;
            case "rejected-tampered":
                update.Reject(state, pending, "candidate-exited");
                File.WriteAllBytes(binary, [42]);
                break;
            case "trial": update.Save(state with { Trial = pending, TrialAttempt = Guid.NewGuid().ToString("N") }); break;
            case "confirmation-without-active":
                var attempt = Guid.NewGuid().ToString("N");
                update.Save(state with { Trial = pending, TrialAttempt = attempt });
                fixture.WriteCandidateProof(pending, attempt);
                update.ConfirmCandidate(pending, attempt, Environment.ProcessId);
                update.Save(state);
                break;
        }

        using var output = new StringWriter();
        using var error = new StringWriter();
        Task Query() => LauncherUpdateStartup.WriteActiveLauncherPathAsync(update, fixture.Config, output, error, deadline.Token);
        if (scenario is "signature" or "payload" or "rejected-tampered")
            await Assert.ThrowsAsync<CryptographicException>(Query);
        else if (scenario == "missing-file")
            await Assert.ThrowsAsync<LauncherUpdateSlotInventoryException>(Query);
        else
            await Assert.ThrowsAsync<InvalidDataException>(Query);
        Assert.Equal("", output.ToString());
        Assert.Equal("", error.ToString());
        await AssertDoctorPendingAsync(fixture, expected: false);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unexplained-folder")]
    [InlineData("confirmed")]
    [InlineData("trial")]
    public async Task LinuxActivePathChecksHistoryAfterVerifiedFirstCandidateExits(string? additionalHistory)
    {
        using var fixture = new Fixture("linux-x64");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline);
        var update = fixture.Update;
        Assert.Equal(LauncherUpdateReason.Ready, await update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        var state = update.ReadState();
        var slot = Assert.IsType<LauncherUpdateSlot>(state.Pending);
        var rejected = update.Reject(state, slot, "candidate-exited");
        switch (additionalHistory)
        {
            case "unexplained-folder":
                Directory.CreateDirectory(Path.Combine(fixture.Root, "launcher-versions", "2.0.1-" + new string('a', 64)));
                break;
            case "confirmed":
                var attempt = Guid.NewGuid().ToString("N");
                update.Save(state with { Trial = slot, TrialAttempt = attempt });
                fixture.WriteCandidateProof(slot, attempt);
                update.ConfirmCandidate(slot, attempt, Environment.ProcessId);
                update.Save(rejected);
                break;
            case "trial":
                update.Save(rejected with { Pending = slot, Trial = slot, TrialAttempt = Guid.NewGuid().ToString("N") });
                break;
        }
        using var output = new StringWriter();
        using var error = new StringWriter();

        Task<int> Query() => LauncherUpdateStartup.WriteActiveLauncherPathAsync(
            update, fixture.Config, output, error, deadline.Token);
        if (additionalHistory is null)
        {
            Assert.Equal(8, await Query());
            Assert.Equal("launcher-slot-absent", error.ToString().TrimEnd());
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(Query);
            Assert.Equal("", error.ToString());
        }
        Assert.Equal("", output.ToString());
        Assert.Equal(rejected.Failures, update.ReadState().Failures);
        await AssertDoctorPendingAsync(fixture, expected: false);
    }

    private static async Task AssertDoctorPendingAsync(Fixture fixture, bool expected)
    {
        fixture.Config.TargetPlatform = LauncherBuildInfo.Platform;
        fixture.Config.Security.EnforceCatalogFreshness = true;
        var configPath = Path.Combine(fixture.Root, "launcher.config.json");
        await JsonFiles.WriteAsync(configPath, fixture.Config);
        var statePath = Path.Combine(fixture.Root, "launcher-update-state", "general.json");
        var before = File.Exists(statePath) ? File.ReadAllText(statePath) : null;
        var original = await LauncherUpdateDiagnostics.ReadForDoctorAsync(fixture.Root, configPath);
        var (check, verified) = await LauncherUpdateDiagnostics.ReadForDoctorAsync(fixture.Root, configPath, verifyFirstPending: true);
        Assert.Equal(expected, verified);
        Assert.Equal(original, check);
        Assert.Equal(before, File.Exists(statePath) ? File.ReadAllText(statePath) : null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("no-recommendation")]
    [InlineData("version-not-published")]
    [InlineData("empty-catalog")]
    [InlineData("commit-mismatch")]
    [InlineData("descriptor-mismatch")]
    [InlineData("manifest-signature")]
    public async Task FirstLaunchReadsOnlySignedMetadataForItsExactPublishedVersion(string? scenario)
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        byte[] expectedExecutable = [1, 2, 3];
        var requests = new List<string>();
        using var client = fixture.Client(scenario, deadline, generalPayload: expectedExecutable, fileResponse: (request, name) =>
        {
            requests.Add(name);
            Assert.Equal("launcher-build.json", name);
            return scenario == "descriptor-mismatch"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([42]), RequestMessage = request }
                : null;
        });
        Task<ManifestFile> Read() => fixture.Update.ReadPublishedExecutableAsync(fixture.Config,
            scenario == "version-not-published" ? "1.0.0" : Version,
            new string(scenario == "commit-mismatch" ? 'b' : 'a', 40), deadline.Token, client);

        if (scenario == "version-not-published")
            await Assert.ThrowsAsync<LauncherVersionNotListedException>(Read);
        else if (scenario == "empty-catalog")
            await Assert.ThrowsAsync<InvalidDataException>(Read);
        else if (scenario is "commit-mismatch" or "descriptor-mismatch" or "manifest-signature")
            await Assert.ThrowsAsync<CryptographicException>(Read);
        else
        {
            var executable = await Read();
            Assert.Equal("UeDtLauncher.exe", executable.Path);
            Assert.Equal(expectedExecutable.Length, executable.Size);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(expectedExecutable)), executable.Sha256);
        }
        Assert.Equal(scenario is "version-not-published" or "empty-catalog" or "manifest-signature" ? 0 : 1, requests.Count);
        Assert.True(fixture.Update.HasNoSlotHistory());
    }

    [Theory]
    [InlineData("1.1.0", "1.1.0", false)]
    [InlineData("1.1.0+0123456789abcdef", "1.1.0", false)]
    [InlineData("1.1.0", "1.1.1", true)]
    [InlineData("1.1.0+0123456789abcdef", "1.1.1", true)]
    [InlineData("1.1.0-unsigned-dev+0123456789abcdef", "1.1.1", false)]
    [InlineData("1.2.3", "1.2.2", false)]
    [InlineData("1.2.3+0123456789abcdef", "1.2.2", false)]
    public async Task StageComparesOfficialBuildVersionIgnoringBuildMetadata(string running, string offered, bool stage)
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline, offered);

        var reason = await fixture.Update.StageAsync(fixture.Config, running, deadline.Token, client);
        Assert.Equal(stage ? LauncherUpdateReason.Ready : running.Contains("-unsigned-dev")
            ? LauncherUpdateReason.InvalidVersion : LauncherUpdateReason.UpToDate, reason);

        Assert.Equal(stage ? offered : null, fixture.Update.ReadState().Pending?.Version);
    }

    [Theory]
    [InlineData("catalog-signature", "catalog-authentication")]
    [InlineData("manifest-signature", "manifest-verification")]
    [InlineData("file-hash", "payload-verification")]
    [InlineData("cancelled-download", "download")]
    [InlineData("catalog-expired", "catalog-freshness")]
    public async Task StageRejectsUnverifiedOrIncompletePayload(string failure, string reason)
    {
        using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        using var client = fixture.Client(failure, cancel);
        var phase = LauncherUpdateReason.Configuration;
        Task Stage() => fixture.Update.StageAsync(fixture.Config, "1.0.0", cancel.Token, client, value => phase = value);
        if (failure == "cancelled-download")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(Stage);
        else if (failure == "catalog-expired")
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(Stage);
            Assert.True(LauncherUpdateStartup.Expected(error));
        }
        else
            await Assert.ThrowsAnyAsync<CryptographicException>(Stage);

        Assert.Equal(reason, LauncherUpdateDiagnostics.Result(phase).Reason);
        Assert.Null(fixture.Update.ReadState().Pending);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, PortableLauncherUpdate.VersionsDirectory)));
    }

    [Fact]
    public async Task StalledPayloadTimesOutAndReleasesStorageLease()
    {
        using var fixture = new Fixture();
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var pipe = new System.IO.Pipelines.Pipe();
        using var client = fixture.Client(null, watchdog, stalledPayload: pipe.Reader.AsStream());
        var config = fixture.Config;
        config.HttpTimeoutSeconds = 10;
        try
        {
            var error = await Assert.ThrowsAsync<TimeoutException>(() =>
                fixture.Update.StageAsync(config, "1.0.0", watchdog.Token, client));
            Assert.Equal(LauncherUpdateReason.Timeout,
                LauncherUpdateStartup.FailureReason(LauncherUpdateReason.Download, error, watchdog.Token));
            Assert.Null(fixture.Update.ReadState().Pending);
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, PortableLauncherUpdate.VersionsDirectory)));
            using var lease = SingleInstanceLock.Acquire(Path.Combine(fixture.Root, "launcher-update-state", "storage.lock"));
        }
        finally { await pipe.Writer.CompleteAsync(); }
    }

    [Theory]
    [InlineData("no-recommendation", "no-recommendation", null)]
    [InlineData("catalog-policy", "catalog-policy", null)]
    [InlineData("catalog-denied", "catalog-authentication", 403)]
    [InlineData("manifest-url", "manifest-url", null)]
    [InlineData("manifest-missing", "manifest-request", 404)]
    [InlineData("download-error", "download", 503)]
    public async Task CheckDistinguishesCatalogAndTransferFailures(string scenario, string reason, int? status)
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(scenario, deadline);
        var phase = LauncherUpdateReason.Configuration;
        var failure = await Record.ExceptionAsync(async () => phase = await fixture.Update.StageAsync(
            fixture.Config, "1.0.0", deadline.Token, client, value => phase = value));
        Assert.Equal(scenario != "no-recommendation", failure is not null);
        var result = LauncherUpdateDiagnostics.Result(phase, failure);
        Assert.Equal("failed", result.Result);
        Assert.Equal(reason, result.Reason);
        Assert.Equal(status, result.HttpStatus);
        Assert.Null(fixture.Update.ReadState().Pending);
    }

    [Fact]
    public async Task CheckDistinguishesIneligibilityProtectedPathsAndContention()
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline);
        var config = fixture.Config;
        var phase = LauncherUpdateReason.Configuration;
        Task<LauncherUpdateReason> Stage() => fixture.Update.StageAsync(config, "1.0.0", deadline.Token,
            client, value => phase = value);
        config.RequireSignedManifests = false;
        Assert.Equal(LauncherUpdateReason.Ineligible, await Stage());
        config.RequireSignedManifests = true;
        var logDir = config.LogDir;
        config.LogDir = Path.Combine(fixture.Root, "launcher-update-state");
        var overlap = await Assert.ThrowsAsync<LauncherUpdatePathException>(Stage);
        Assert.IsType<InvalidDataException>(overlap.InnerException);
        Assert.Equal("logDir", overlap.Item);
        Assert.Equal("launcher-update-state", overlap.UpdateDirectory);
        Assert.Equal(LauncherUpdateReason.ProtectedPath, phase);
        config.LogDir = logDir;
        Assert.True(fixture.Update.TryLock(out var updateLease));
        using (updateLease) Assert.Equal(LauncherUpdateReason.UpdateBusy, await Stage());
        using var storageLease = SingleInstanceLock.Acquire(Path.Combine(fixture.Root, "launcher-update-state", "storage.lock"));
        Assert.Equal(LauncherUpdateReason.StorageBusy, await Stage());
    }

    [Fact]
    public void ProtectedPathCheckIgnoresBlankOptionalPathsButProtectsUnsetDirectories()
    {
        using var fixture = new Fixture();
        var configPath = Path.Combine(fixture.Root, "launcher.config.json");
        var config = fixture.Config;
        config.CatalogPublicKeyPath = "";
        config.ManifestPublicKeyPath = " ";
        config.Security.CustomCaCertificatePath = "\t";
        fixture.Update.CheckProtectedPaths(config, configPath);

        config.CatalogPublicKeyPath = Path.Combine(fixture.Root, "launcher-versions", "catalog.pem");
        Assert.False(File.Exists(config.CatalogPublicKeyPath));
        var collision = Assert.Throws<LauncherUpdatePathException>(() => fixture.Update.CheckProtectedPaths(config, configPath));
        Assert.Equal("catalogPublicKeyPath", collision.Item);
        Assert.IsType<InvalidDataException>(collision.InnerException);

        config.CatalogPublicKeyPath = null;
        config.LogDir = Path.GetPathRoot(fixture.Root)!;
        collision = Assert.Throws<LauncherUpdatePathException>(() => fixture.Update.CheckProtectedPaths(config, configPath));
        Assert.Equal("logDir", collision.Item);
        Assert.IsType<InvalidDataException>(collision.InnerException);
    }

    [Fact]
    public async Task StateAndDownloadProgressDistinguishPreparedPayloadAndBlockedCandidate()
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline);
        var progress = new List<int>();
        Assert.Equal(LauncherUpdateReason.Ready, await fixture.Update.StageAsync(fixture.Config,
            "1.0.0", deadline.Token, client, onProgress: progress.Add));
        Assert.Equal(0, progress.First());
        Assert.Equal(100, progress.Last());
        Assert.Equal(progress.Distinct().Order(), progress);
        var state = fixture.Update.ReadState();
        fixture.Update.Save(state with { Trial = state.Pending });
        Assert.Equal(LauncherUpdateReason.TrialInProgress,
            await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        fixture.Update.Reject(state, state.Pending!, "candidate-exited");
        Assert.Equal(LauncherUpdateReason.CandidateRejected,
            await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
    }

    [Fact]
    public async Task OneStartupVerificationFailureDoesNotPermanentlyBlockSameCandidate()
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        var update = fixture.Update;
        var configPath = Path.Combine(fixture.Root, "launcher.json");
        var previous = await Stage("1.2.3", "1.2.2");
        Accept(previous);
        var active = await Stage("1.2.4", previous.Version);
        Accept(active);
        var next = await Stage("1.2.5", active.Version);
        var before = update.ReadState();
        var activeBytes = File.ReadAllBytes(update.Executable(active));
        var previousBytes = File.ReadAllBytes(update.Executable(previous));
        var otherOrigin = new LauncherUpdateFailure(next with { Origin = "https://other.example" }, "manifest-verification");
        var otherVersion = new LauncherUpdateFailure(next with { Version = "1.2.2" }, "payload-verification");
        var other = update.OtherProfile();
        other.Save(new(Failures: [otherOrigin]));
        var firstAttempt = Guid.NewGuid().ToString("N");
        fixture.WriteCandidateProof(next, firstAttempt);
        var rejected = update.Reject(before with { Failures = [otherOrigin, otherVersion] }, next,
            "startup-verification-failed", firstAttempt);
        using var client = fixture.Client(null, deadline, next.Version);
        Assert.Equal(LauncherUpdateReason.CandidateRejected, await update.StageAsync(fixture.Config, active.Version, token, client));

        var failure = Assert.IsType<LauncherUpdateFailure>(update.LatestRecoveryFailure(fixture.Config, rejected, active.Version));
        Assert.True(update.CanRollBackFailure(rejected, failure));
        await update.VerifySlotAsync(fixture.Config, next, token);
        Assert.True(update.TryLock(out var lease));
        using (lease)
        {
            var path = Path.Combine(fixture.Root, "launcher-update-state", "general.json");
            var rejectedBytes = File.ReadAllBytes(path);
            RuntimeStatePersistence.Boundary.Value = (file, step) =>
            {
                if (file == path && step == "replace") throw new IOException("Interrupted before publication.");
            };
            try { Assert.Throws<IOException>(() => update.RollBackFailure(failure, configPath, token)); }
            finally { RuntimeStatePersistence.Boundary.Value = null; }
            Assert.Equal(rejectedBytes, File.ReadAllBytes(path));
            Assert.True(update.HasHealth(firstAttempt, next, Environment.ProcessId));
            update.RollBackFailure(failure, configPath, token);
        }
        var rolledBack = update.ReadState();
        Assert.Equal(before.Active, rolledBack.Active);
        Assert.Equal(before.Previous, rolledBack.Previous);
        Assert.Equal(before.AcceptedAttempt, rolledBack.AcceptedAttempt);
        Assert.Equal(before.PreviousAcceptedAttempt, rolledBack.PreviousAcceptedAttempt);
        Assert.Equal([otherOrigin, otherVersion, new LauncherUpdateFailure(next, PortableLauncherUpdate.ManualRecoveryHold)], rolledBack.Failures!);
        Assert.Equal(otherOrigin, Assert.Single(other.ReadState().Failures!));
        Assert.Equal(activeBytes, File.ReadAllBytes(update.Executable(active)));
        Assert.Equal(previousBytes, File.ReadAllBytes(update.Executable(previous)));
        if (OperatingSystem.IsWindows())
            Assert.False(File.Exists(Path.Combine(fixture.Root, "launcher-update-state", firstAttempt + ".health")));
        var receipt = Assert.IsType<LauncherUpdateRecovery>(rolledBack.Recovery);
        Assert.False(update.CanQueueRecovery(rolledBack, receipt, configPath + ".other"));
        Assert.Equal(LauncherUpdateReason.CandidateRejected, await update.StageAsync(fixture.Config, active.Version, token, client));
        await update.VerifySlotAsync(fixture.Config, next, token);
        Assert.True(update.TryLock(out lease));
        using (lease)
        {
            var nextAttempt = Guid.NewGuid().ToString("N");
            var queued = update.QueueRecovery(receipt, configPath, nextAttempt, token);
            Assert.Equal(next, queued.Pending);
            Assert.Equal(next, queued.Trial);
            Assert.Equal(nextAttempt, queued.TrialAttempt);
            Assert.False(update.CanQueueRecovery(queued, receipt, configPath));
            fixture.WriteCandidateProof(next, nextAttempt);
            fixture.ConfirmAndCommit(next, nextAttempt);
        }
        Assert.Equal(next, update.ReadState().Active);
        Assert.Equal(active, update.ReadState().Previous);
        Assert.Equal(activeBytes, File.ReadAllBytes(update.Executable(active)));
        Assert.Equal(previousBytes, File.ReadAllBytes(update.Executable(previous)));

        async Task<LauncherUpdateSlot> Stage(string version, string running)
        {
            using var distribution = fixture.Client(null, deadline, version);
            Assert.Equal(LauncherUpdateReason.Ready, await update.StageAsync(fixture.Config, running, token, distribution));
            return update.ReadState().Pending!;
        }

        void Accept(LauncherUpdateSlot slot)
        {
            var attempt = Guid.NewGuid().ToString("N");
            update.Save(update.ReadState() with { Trial = slot });
            fixture.WriteCandidateProof(slot, attempt);
            fixture.ConfirmAndCommit(slot, attempt);
        }
    }

    [Theory]
    [InlineData("startup-timeout", true)]
    [InlineData("candidate-exited", true)]
    [InlineData("interrupted-trial", true)]
    [InlineData("startup-verification-failed", true)]
    [InlineData("manifest-verification", false)]
    [InlineData("payload-verification", false)]
    [InlineData("shortcut-activation-incompatible", false)]
    [InlineData("startup-acknowledgement-failed", false)]
    public void OnlyIdentifiedStartupFailuresWithoutAnotherBlockAreRecoverable(string reason, bool expected)
    {
        using var fixture = new Fixture();
        var slot = new LauncherUpdateSlot("1.2.5", new string('a', 64), Origin);
        var failure = new LauncherUpdateFailure(slot, reason);
        var state = new LauncherUpdateState(Failures: [failure]);
        Assert.Equal(expected, fixture.Update.CanRollBackFailure(state, failure));
        var another = slot with { ManifestHash = new string('b', 64) };
        Assert.False(fixture.Update.CanRollBackFailure(state with { Failures = [failure, new(another, "payload-verification")] }, failure));
        Assert.False(fixture.Update.CanRollBackFailure(state with { Pending = another }, failure));
        Assert.False(fixture.Update.CanRollBackFailure(state with { Active = slot }, failure));
        Assert.False(fixture.Update.CanRollBackFailure(state with { Previous = slot }, failure));
    }

    [Fact]
    public void InterruptedExplicitReapplyReturnsToFailureWithoutQueuingAnotherTrial()
    {
        using var fixture = new Fixture();
        var slot = new LauncherUpdateSlot("1.2.5", new string('a', 64), Origin);
        var attempt = Guid.NewGuid().ToString("N");
        var path = Path.Combine(fixture.Root, "launcher.json");
        var receipt = PortableLauncherUpdate.RecoveryFor(slot, path);
        fixture.Update.Save(new(Recovery: receipt));
        Assert.True(fixture.Update.TryLock(out var lease));
        using (lease)
        {
            fixture.Update.QueueRecovery(receipt, path, attempt, CancellationToken.None);
            var recovered = fixture.Update.RecoverStartupState();
            Assert.Equal(new LauncherUpdateFailure(slot, "interrupted-trial", attempt), Assert.Single(recovered.Failures!));
            Assert.Null(recovered.Pending);
            Assert.Null(recovered.Trial);
            Assert.Null(recovered.Recovery);
        }
    }

    [Theory]
    [InlineData("startup-verification-failed", true)]
    [InlineData("manifest-verification", false)]
    public async Task NewFailureTakesPriorityOverRolledBackCandidate(string reason, bool recoverable)
    {
        using var fixture = new Fixture();
        var old = new LauncherUpdateSlot("1.2.5", new string('a', 64), Origin);
        var newer = new LauncherUpdateSlot("1.2.6", new string('b', 64), Origin);
        var path = Path.Combine(fixture.Root, "launcher.config.json");
        var receipt = PortableLauncherUpdate.RecoveryFor(old, path);
        var failure = new LauncherUpdateFailure(newer, reason);
        var state = new LauncherUpdateState(Recovery: receipt, Failures: [failure]);
        Assert.Equal(recoverable, fixture.Update.CanRollBackFailure(state, failure));
        Assert.False(fixture.Update.CanQueueRecovery(state, receipt, path));
        if (!recoverable) return;
        fixture.Update.Save(state);
        fixture.Update.RollBackFailure(failure, path, CancellationToken.None);
        var newerReceipt = fixture.Update.ReadState().Recovery;
        Assert.Equal(newer, newerReceipt?.Slot);
        // A 1.2.3 writer preserves the failure array and omits the new receipt field.
        fixture.Update.Save(fixture.Update.ReadState() with { Recovery = null });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var distribution = fixture.Client(null, timeout, old.Version);
        Assert.Equal(LauncherUpdateReason.CandidateRejected, await fixture.Update.StageAsync(fixture.Config, "1.2.4", timeout.Token, distribution));
        Assert.Null(fixture.Update.ReadState().Pending);
    }

    [Fact]
    public async Task RestartMustRecheckRecommendationForTheExactRolledBackCandidate()
    {
        using var fixture = new Fixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var oldCatalog = fixture.Client(null, timeout, "1.2.5");
        Assert.Equal(LauncherUpdateReason.Ready, await fixture.Update.StageAsync(fixture.Config, "1.2.4", timeout.Token, oldCatalog));
        var staged = fixture.Update.ReadState();
        var candidate = staged.Pending!;
        var rejection = fixture.Update.Reject(staged, candidate, "startup-verification-failed");
        var path = Path.Combine(fixture.Root, "launcher.config.json");
        fixture.Update.RollBackFailure(Assert.Single(rejection.Failures!), path, timeout.Token);
        var before = fixture.Update.ReadState();
        var receipt = Assert.IsType<LauncherUpdateRecovery>(before.Recovery);
        Assert.True(await fixture.Update.AuthorizeAsync(fixture.Config, candidate, timeout.Token, oldCatalog));
        using var newCatalog = fixture.Client(null, timeout, "1.2.6");
        Assert.False(await fixture.Update.AuthorizeAsync(fixture.Config, candidate, timeout.Token, newCatalog));
        var afterRestart = new PortableLauncherUpdate(fixture.Root, fixture.PlatformId, "general").ReadState();
        Assert.Equal(receipt, afterRestart.Recovery);
        Assert.Null(afterRestart.Pending);
        Assert.Null(afterRestart.Trial);
        Assert.Equal(before.Failures, afterRestart.Failures);
    }

    [Fact]
    public void ReconnectedRecoveryShowsPreviousVersionAndFailureBeforeOfferingReapply()
    {
        using var fixture = new Fixture();
        var target = new LauncherUpdateSlot("1.2.5", new string('a', 64), Origin);
        var active = new LauncherUpdateSlot("1.2.4", new string('b', 64), Origin);
        var attempt = Guid.NewGuid().ToString("N");
        var receipt = PortableLauncherUpdate.RecoveryFor(target, Path.Combine(fixture.Root, "launcher.config.json"));
        var before = new LauncherUpdateState(Active: active, Recovery: receipt);
        fixture.Update.Save(before);
        fixture.Update.RecordFailedReapply(before, receipt, attempt, LauncherReapplyFailure.RecommendationUnavailable);

        var reopened = fixture.Update.ReadRecoveryState();
        var status = LauncherUpdateStartup.CheckedRecoveryStatus(reopened.Active!.Version, reopened.Recovery!);

        Assert.Contains("다시 적용하지 못해 이전 버전(1.2.4)을 계속 사용합니다", status.Message);
        Assert.Contains("Linux 패키징 배포 서버에서 권장 버전을 확인하지 못했습니다", status.Message);
        Assert.Contains("1.2.5를 다시 적용", status.Message);
        Assert.Equal(attempt, status.SupportId);
        Assert.Equal(reopened.Recovery, status.Receipt);
        Assert.Equal(active, reopened.Active);
        Assert.Null(reopened.Pending);
        Assert.Null(reopened.Trial);

        var unavailable = LauncherUpdateStartup.CheckedRecoveryStatus(active.Version, reopened.Recovery!,
            LauncherReapplyFailure.RecommendationUnavailable);
        Assert.Contains("이전 버전(1.2.4)", unavailable.Message);
        Assert.Equal(attempt, unavailable.SupportId);
        Assert.Null(unavailable.Receipt);
        Assert.True(unavailable.Recheck);
    }

    [Theory]
    [InlineData("manifest.sig")]
    [InlineData("UeDtLauncher.exe")]
    [InlineData("locked")]
    [SupportedOSPlatform("windows")]
    public async Task WindowsRecoveryRefusesTamperedOrInaccessibleSlots(string change)
    {
        if (!OperatingSystem.IsWindows()) return;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        using var fixture = new Fixture("windows-x64", Path.Combine(local, "ue-dt-recovery-" + Guid.NewGuid().ToString("N")));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline);
        var update = fixture.Update;
        Assert.Equal(LauncherUpdateReason.Ready, await update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        var prepared = update.ReadState();
        var slot = prepared.Pending!;
        update.Reject(prepared, slot, "startup-verification-failed");
        var state = Path.Combine(fixture.Root, "launcher-update-state", "general.json");
        var before = File.ReadAllBytes(state);
        var executable = update.Executable(slot);
        if (change == "locked")
        {
            using var hold = File.Open(executable, FileMode.Open, FileAccess.Read, FileShare.None);
            await Assert.ThrowsAnyAsync<IOException>(() =>
                LauncherUpdateStartup.VerifyRecoverySlotAsync(update, fixture.Config, slot, deadline.Token));
        }
        else
        {
            var target = Path.Combine(Path.GetDirectoryName(executable)!, change);
            if (change == "manifest.sig") File.WriteAllText(target, fixture.Sign("{}"));
            else File.WriteAllBytes(target, [0]);
            await Assert.ThrowsAsync<CryptographicException>(() =>
                LauncherUpdateStartup.VerifyRecoverySlotAsync(update, fixture.Config, slot, deadline.Token));
        }
        Assert.Equal(before, File.ReadAllBytes(state));
    }

    [Theory]
    [InlineData("206")]
    [InlineData("200")]
    [InlineData("416")]
    [InlineData("wrong-range")]
    [InlineData("wrong-length")]
    [InlineData("validator-changed")]
    [InlineData("signed-206")]
    [InlineData("signed-validator-changed")]
    public async Task InterruptedTransferResumesOrRestartsWithoutPublishingPartialBytes(string scenario)
    {
        using var fixture = new Fixture();
        using var requestKey = scenario.StartsWith("signed-", StringComparison.Ordinal)
            ? ECDsa.Create(ECCurve.NamedCurves.nistP256) : null;
        if (requestKey is not null)
        {
            scenario = scenario["signed-".Length..];
            fixture.Config.SchemaVersion = 3;
            fixture.Config.Security.AuthenticationMode = "request-signature-v1";
        }
        using var cancel = new CancellationTokenSource();
        byte[] payload = [1, 2, 3, 4, 5];
        using var interrupted = fixture.Client(null, cancel, generalPayload: payload, requestKey: requestKey, fileResponse: (_, _) =>
            TransferResponse(HttpStatusCode.OK, new StreamContent(new InterruptAfterPrefix(payload[..2], cancel)), payload.Length));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fixture.Update.StageAsync(fixture.Config, "1.0.0", cancel.Token, interrupted));
        Assert.Null(fixture.Update.ReadState().Pending);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, PortableLauncherUpdate.VersionsDirectory)));

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var offsets = new List<long?>();
        using var resumed = fixture.Client(null, deadline, generalPayload: payload, requestKey: requestKey, fileResponse: (request, name) =>
        {
            if (name != fixture.Update.ExecutableName) return null;
            var offset = request.Headers.Range?.Ranges.Single().From;
            offsets.Add(offset);
            if (offset is null || scenario == "200")
                return TransferResponse(HttpStatusCode.OK, new ByteArrayContent(payload), payload.Length);
            Assert.Null(request.Headers.IfRange);
            if (scenario == "416") return new(HttpStatusCode.RequestedRangeNotSatisfiable);
            var response = TransferResponse(HttpStatusCode.PartialContent, new ByteArrayContent(payload[2..]),
                scenario == "wrong-length" ? 2 : 3, scenario == "validator-changed" ? "\"changed\"" : "\"release\"");
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(2, scenario == "wrong-range" ? 3 : 4, 5);
            return response;
        });
        Assert.Equal(LauncherUpdateReason.Ready,
            await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, resumed));
        Assert.Equal(scenario is "206" or "200" ? [2L] : new long?[] { 2, null }, offsets);
        Assert.Equal(payload, File.ReadAllBytes(fixture.Update.Executable(fixture.Update.ReadState().Pending!)));
    }

    [Fact]
    public async Task RateLimitAndBodyFailureShareTheSameAttemptBudget()
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        byte[] payload = [1, 2, 3, 4, 5];
        var requests = 0;
        using var client = fixture.Client(null, deadline, generalPayload: payload, fileResponse: (_, _) =>
        {
            if (++requests == 3)
                return TransferResponse(HttpStatusCode.OK, new StreamContent(new MemoryStream(payload[..2])), payload.Length);
            return new(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.FromSeconds(1)) } };
        });
        var failure = await Assert.ThrowsAsync<HttpStatusFailureException>(() =>
            fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        Assert.Equal(HttpStatusCode.TooManyRequests, failure.StatusCode);
        Assert.Equal(DistributionReadRetry.MaxAttempts, requests);
        Assert.Null(fixture.Update.ReadState().Pending);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TransferFailureDoesNotRetryDeniedOrUnverifiedBytes(bool denied)
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var requests = 0;
        using var client = fixture.Client(null, deadline, fileResponse: (_, _) =>
        {
            requests++;
            return denied ? new(HttpStatusCode.Forbidden) : TransferResponse(HttpStatusCode.OK, new ByteArrayContent([7]), 1);
        });
        var error = await Record.ExceptionAsync(() => fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        Assert.Equal(1, requests);
        if (denied) Assert.Equal(HttpStatusCode.Forbidden, Assert.IsType<HttpRequestException>(error).StatusCode);
        else
        {
            Assert.IsType<CryptographicException>(error);
            Assert.Equal(LauncherUpdateReason.CandidateRejected,
                await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
            Assert.Single(fixture.Update.ReadState().Failures!);
        }
        Assert.Null(fixture.Update.ReadState().Pending);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(null)]
    public async Task UnavailableTransferSpaceLeavesUserInstallationUntouched(long? available)
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Directory.CreateDirectory(fixture.Config.InstallDir);
        var userFile = Path.Combine(fixture.Config.InstallDir, "user-data");
        File.WriteAllText(userFile, "preserved");
        using var client = fixture.Client(null, deadline, fileResponse: (_, _) => throw new InvalidOperationException("Payload was requested."));
        var reason = await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client, availableBytes: path =>
        {
            Assert.True(SafePath.IsInside(Path.Combine(fixture.Root, "staging"), path, SafePath.FileSystemComparison));
            return available;
        });
        Assert.Equal(available is null ? LauncherUpdateReason.DiskSpaceUnknown : LauncherUpdateReason.DiskFull, reason);
        Assert.Equal("preserved", File.ReadAllText(userFile));
        Assert.Null(fixture.Update.ReadState().Pending);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LauncherRestartClaimsAValidatedPendingCandidateOnlyOnce(bool openWindow)
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var client = fixture.Client(null, deadline);
        Assert.Equal(LauncherUpdateReason.Ready,
            await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        var state = fixture.Update.ReadState();
        var pending = Assert.IsType<LauncherUpdateSlot>(fixture.Update.AutoApplyPending(state));
        Assert.Null(fixture.Update.AutoApplyPending(state with { Trial = pending }));
        Assert.Null(fixture.Update.AutoApplyPending(state with { Failures = [new(pending, "candidate-exited")] }));

        var receipt = new PortableLauncherUpdate.AutoApplyReceipt("profile.json", "DT Launcher.lnk", 7, "1234",
            RestartId: "user-restart", OpenWindow: openWindow);
        fixture.Update.RecordAutoApply(pending, receipt);
        var reopened = new PortableLauncherUpdate(fixture.Root, Platform, "general");
        Assert.Null(reopened.AutoApplyPending(reopened.ReadState()));
        Assert.Equal(receipt, reopened.ReadAutoApply(pending));
        Assert.ThrowsAny<IOException>(() => reopened.RecordAutoApply(pending, receipt with { OpenWindow = !openWindow }));
        var current = RuntimeIdentities.Current();
        var dispatcher = new RuntimePayloadStart(current.Pid, current.CreationId);
        Assert.True(reopened.TryDispatchAutoApply(pending, receipt, dispatcher));
        Assert.False(reopened.TryDispatchAutoApply(pending, receipt));
        Assert.Null(reopened.AutoApplyPending(reopened.ReadState(), receipt.ConfigPath));
        Assert.ThrowsAny<IOException>(() => reopened.RecordAutoApply(pending, receipt with { OpenWindow = true }));
        Assert.Equal(receipt with { Dispatched = true, Dispatcher = dispatcher }, reopened.ReadAutoApply(pending));
        Assert.Equal(pending, reopened.ReadState().Pending);
    }

    [Fact]
    public async Task RestartButtonRetriesTheSameCandidateAfterAnOfflineStartupWithoutAutoDispatch()
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var update = fixture.Update;
        using var previousRelease = fixture.Client(null, deadline, "1.3.1");
        Assert.Equal(LauncherUpdateReason.Ready,
            await update.StageAsync(fixture.Config, "1.3.0", deadline.Token, previousRelease));
        var previousState = update.ReadState();
        var active = Assert.IsType<LauncherUpdateSlot>(previousState.Pending);
        var attempt = Guid.NewGuid().ToString("N");
        update.Save(previousState with { Trial = active, TrialAttempt = attempt });
        fixture.WriteCandidateProof(active, attempt);
        fixture.ConfirmAndCommit(active, attempt);

        var configPath = Path.Combine(fixture.Root, "profile.json");
        using var restored = fixture.Client(null, deadline, "1.3.2");
        Assert.Equal(LauncherUpdateReason.Ready,
            await update.StageAsync(fixture.Config, "1.3.1", deadline.Token, restored));
        var pending = Assert.IsType<LauncherUpdateSlot>(update.ReadState().Pending);
        var receipt = new PortableLauncherUpdate.AutoApplyReceipt(configPath, "DT Launcher.lnk",
            int.MaxValue, "previous-parent", RestartId: "first-request", OpenWindow: true);
        update.RecordAutoApply(pending, receipt);
        Assert.Null(update.AutoApplyPending(update.ReadState(), configPath));
        Assert.True(update.TryDispatchAutoApply(pending, receipt, new(int.MaxValue - 4, "previous-dispatcher")));
        using var offline = new HttpClient(new ResponseHttp(_ => throw new HttpRequestException("Offline fixture.")));
        await Assert.ThrowsAsync<HttpRequestException>(() => update.AuthorizeAsync(fixture.Config, pending, deadline.Token, offline));
        Assert.Equal(active, update.RecoverStartupState().Active);

        Assert.Equal(LauncherUpdateReason.Ready,
            await update.StageAsync(fixture.Config, "1.3.1", deadline.Token, restored));
        var readyAgain = update.ReadState();
        Assert.Equal(pending, readyAgain.Pending);
        Assert.Null(update.AutoApplyPending(readyAgain));
        Assert.Null(update.AutoApplyPending(readyAgain, Path.Combine(fixture.Root, "other.json")));
        Assert.Equal(pending, update.AutoApplyPending(readyAgain, configPath));
        var retry = receipt with { Pid = Environment.ProcessId, RestartId = "manual-retry" };
        update.RecordAutoApply(pending, retry);
        Assert.ThrowsAny<IOException>(() => update.RecordAutoApply(pending, retry with { RestartId = "double-click" }));
        Assert.Null(update.AutoApplyPending(readyAgain));
        Assert.False(update.TryDispatchAutoApply(pending, receipt));
        Assert.True(update.TryDispatchAutoApply(pending, retry));
        Assert.False(update.TryDispatchAutoApply(pending, retry));
        Assert.True(await update.AuthorizeAsync(fixture.Config, pending, deadline.Token, restored));

        attempt = Guid.NewGuid().ToString("N");
        update.Save(update.ReadState() with { Trial = pending, TrialAttempt = attempt });
        fixture.WriteCandidateProof(pending, attempt);
        fixture.ConfirmAndCommit(pending, attempt);
        Assert.Equal(pending, update.ReadState().Active);
    }

    [Fact]
    public async Task CancelledAutoApplyVerificationPreservesPendingForTheNextStart()
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var client = fixture.Client(null, deadline);
        Assert.Equal(LauncherUpdateReason.Ready,
            await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        var before = fixture.Update.ReadState();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LauncherUpdateStartup.VerifyAutoApplyCandidateAsync(fixture.Update, fixture.Config, before, before.Pending!, new(true)));
        Assert.Equal(before, fixture.Update.ReadState());
    }

    [Theory]
    [InlineData("hash", true)]
    [InlineData("missing", true)]
    [InlineData("extra", true)]
    [InlineData("hash", false)]
    public async Task StageRejectsCorruptPublishedCandidateAndKeepsTheActiveSlot(string damage, bool pendingRecorded)
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var old = fixture.Client(null, deadline, "1.1.6");
        Assert.Equal(LauncherUpdateReason.Ready, await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, old));
        var active = fixture.Update.ReadState().Pending!;
        var attempt = Guid.NewGuid().ToString("N");
        fixture.Update.Save(fixture.Update.ReadState() with { Trial = active });
        fixture.WriteCandidateProof(active, attempt);
        fixture.ConfirmAndCommit(active, attempt);
        using var candidate = fixture.Client(null, deadline, "1.1.7");
        Task<LauncherUpdateReason> Stage() => fixture.Update.StageAsync(fixture.Config, "1.1.6", deadline.Token, candidate);
        Assert.Equal(LauncherUpdateReason.Ready, await Stage());
        var ready = fixture.Update.ReadState();
        var pending = ready.Pending!;
        if (!pendingRecorded) fixture.Update.Save(ready with { Pending = null });
        var executable = fixture.Update.Executable(pending);
        switch (damage)
        {
            case "hash": File.WriteAllBytes(executable, [9]); break;
            case "missing": File.Delete(executable); break;
            case "extra": File.WriteAllText(Path.Combine(Path.GetDirectoryName(executable)!, "unexpected"), "extra"); break;
        }
        Assert.NotNull(await Record.ExceptionAsync(Stage));
        var rejected = fixture.Update.ReadState();
        Assert.Null(rejected.Pending);
        Assert.Equal(active, rejected.Active);
        Assert.Equal(pending, Assert.Single(rejected.Failures!).Slot);
        Assert.Equal(LauncherUpdateReason.CandidateRejected, await Stage());
        Assert.True(File.Exists(fixture.Update.Executable(active)));
    }

    [Fact]
    public async Task FailedTlsAuthenticationStopsThatCandidateButKeepsCheckingNewRecommendations()
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var requests = 0;
        using var denied = fixture.Client(null, deadline, fileResponse: (_, _) =>
        {
            requests++;
            throw new HttpRequestException(HttpRequestError.SecureConnectionError, "fixture TLS failure",
                new System.Security.Authentication.AuthenticationException());
        });
        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, denied));
        Assert.Equal(LauncherUpdateReason.CandidateAuthentication,
            await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, denied));
        Assert.Equal(1, requests);
        using var healthy = fixture.Client(null, deadline, "2.0.1");
        Assert.Equal(LauncherUpdateReason.Ready, await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, healthy));
        Assert.Equal("2.0.1", fixture.Update.ReadState().Pending?.Version);
    }

    [Fact]
    public async Task ManifestSignatureRejectionDoesNotBlockTheNextRecommendedVersion()
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var rejected = fixture.Client("manifest-signature", deadline);
        await Assert.ThrowsAnyAsync<CryptographicException>(() =>
            fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, rejected));
        Assert.Equal(LauncherUpdateReason.CandidateRejected,
            await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, rejected));
        Assert.Equal("manifest-verification", Assert.Single(fixture.Update.ReadState().Failures!).Reason);
        using var healthy = fixture.Client(null, deadline, "2.0.1");
        Assert.Equal(LauncherUpdateReason.Ready, await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, healthy));
    }

    [Theory]
    [InlineData("manifest-sha")]
    [InlineData("manifest-duplicate")]
    public async Task SignedMalformedManifestRejectsTheCandidateBeforeDownloading(string problem)
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var client = fixture.Client(problem, deadline,
            fileResponse: (_, _) => throw new InvalidOperationException("Unexpected payload request."));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        Assert.Equal(LauncherUpdateReason.CandidateRejected,
            await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        Assert.Equal("manifest-verification", Assert.Single(fixture.Update.ReadState().Failures!).Reason);
    }

    [Theory]
    [InlineData(3, true, false, false)]
    [InlineData(3, false, false, false)]
    [InlineData(3, true, true, false)]
    [InlineData(2, false, false, false)]
    [InlineData(2, true, true, false)]
    [InlineData(2, true, true, true)]
    public async Task UnavailableLocalManifestKeyLeavesTheCandidateEligibleAfterRestoringTheKey(
        int schema, bool alreadyPending, bool malformed, bool legacySignature)
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        fixture.Config.SchemaVersion = schema;
        var catalogKey = fixture.Config.Security.TrustedSigningKeys[0];
        var manifestKey = new TrustedSigningKey { KeyId = "manifest", PublicKeyPath = Path.Combine(fixture.Root, "manifest.pem") };
        fixture.Config.Security.TrustedSigningKeys.Add(manifestKey);
        if (legacySignature) fixture.Config.ManifestPublicKeyPath = manifestKey.PublicKeyPath;
        using var client = fixture.Client(null, deadline, signingKeyId: manifestKey.KeyId, legacySignature: legacySignature);
        Task<LauncherUpdateReason> Stage(bool manual = false) =>
            fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client, retryAuthentication: manual);
        if (alreadyPending)
        {
            File.Copy(catalogKey.PublicKeyPath, manifestKey.PublicKeyPath);
            Assert.Equal(LauncherUpdateReason.Ready, await Stage());
            File.Delete(manifestKey.PublicKeyPath);
        }
        if (malformed) File.WriteAllText(manifestKey.PublicKeyPath, "-----BEGIN PUBLIC KEY-----\nAQIDBA==\n-----END PUBLIC KEY-----\n");
        var state = fixture.Update.ReadState();
        var unavailable = await Assert.ThrowsAsync<SigningKeyMismatchException>(() => Stage());
        Assert.True(unavailable.LocalKeyUnavailable);
        if (state.Pending is { } pending)
        {
            unavailable = await Assert.ThrowsAsync<SigningKeyMismatchException>(() =>
                LauncherUpdateStartup.VerifyAutoApplyCandidateAsync(fixture.Update, fixture.Config, state, pending, deadline.Token));
            Assert.True(unavailable.LocalKeyUnavailable);
        }
        Assert.Equal(state, fixture.Update.ReadState());
        File.Copy(catalogKey.PublicKeyPath, manifestKey.PublicKeyPath, overwrite: true);
        Assert.Equal(LauncherUpdateReason.Ready, await Stage(manual: true));
        var ready = fixture.Update.ReadState();
        var restored = Assert.IsType<LauncherUpdateSlot>(ready.Pending);
        if (state.Pending is not null) Assert.Equal(state.Pending, restored);
        Assert.NotNull(LauncherUpdateStartup.VerifyPendingCandidate(fixture.Update, fixture.Config, ready, restored,
            configBoundShortcut: false, deadline.Token));
        var attempt = Guid.NewGuid().ToString("N");
        fixture.Update.Save(ready with { Trial = restored });
        fixture.WriteCandidateProof(restored, attempt);
        fixture.ConfirmAndCommit(restored, attempt);
        Assert.Equal(restored, fixture.Update.ReadState().Active);
    }

    [Fact]
    public async Task ExclusiveLockDuringPublishedExeShortcutProbeDefersTheSameCandidate()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var source = Environment.GetEnvironmentVariable("UE_DT_TEST_PUBLISHED_SHORTCUT_LAUNCHER") ?? ConsoleStreamsTests.Launcher;
        var payload = await File.ReadAllBytesAsync(source, deadline.Token);
        using var client = fixture.Client(null, deadline, generalPayload: payload);
        Assert.Equal(LauncherUpdateReason.Ready,
            await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        var before = fixture.Update.ReadState();
        var pending = Assert.IsType<LauncherUpdateSlot>(before.Pending);
        var executable = fixture.Update.Executable(pending);
        Assert.True(WindowsIntegration.SupportsConfigBoundShortcuts(executable));
        FileStream? exclusive = null;
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(() => LauncherUpdateStartup.VerifyAutoApplyCandidateAsync(
                fixture.Update, fixture.Config, before, pending, deadline.Token,
                () => exclusive = File.Open(executable, FileMode.Open, FileAccess.Read, FileShare.None)));
            Assert.NotNull(exclusive);
            Assert.Equal(before, fixture.Update.ReadState());
            Assert.Null(LauncherUpdateStartup.VerifyPendingCandidate(fixture.Update, fixture.Config, before, pending,
                configBoundShortcut: true, deadline.Token));
            Assert.Equal(before, fixture.Update.ReadState());
        }
        finally { exclusive?.Dispose(); }
        Assert.True(await LauncherUpdateStartup.VerifyAutoApplyCandidateAsync(fixture.Update, fixture.Config,
            before, pending, deadline.Token));
        Assert.NotNull(LauncherUpdateStartup.VerifyPendingCandidate(fixture.Update, fixture.Config, before, pending,
            configBoundShortcut: true, deadline.Token));
        var attempt = Guid.NewGuid().ToString("N");
        fixture.Update.Save(before with { Trial = pending });
        fixture.WriteCandidateProof(pending, attempt);
        fixture.ConfirmAndCommit(pending, attempt);
        Assert.Equal(pending, fixture.Update.ReadState().Active);
    }

    [Fact]
    public async Task AutoApplyRejectsASignedCandidateThatCannotUseTheRegisteredShortcut()
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var client = fixture.Client(null, deadline, generalPayload: [1, 2, 3]);
        Assert.Equal(LauncherUpdateReason.Ready,
            await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        var state = fixture.Update.ReadState();
        Assert.False(await LauncherUpdateStartup.VerifyAutoApplyCandidateAsync(fixture.Update, fixture.Config,
            state, state.Pending!, deadline.Token));
        var rejected = fixture.Update.ReadState();
        Assert.Null(rejected.Pending);
        Assert.Null(fixture.Update.AutoApplyPending(rejected));
        Assert.Equal(PortableLauncherUpdate.ShortcutIncompatibleReason, Assert.Single(rejected.Failures!).Reason);
    }

    [Theory]
    [InlineData(RuntimeState.LaunchPending, false)]
    [InlineData(RuntimeState.Running, false)]
    [InlineData(RuntimeState.Unknown, false)]
    [InlineData(RuntimeState.Quiescent, true)]
    public void AutomaticRestartObservesOtherReleaseRuntime(RuntimeState state, bool allowed)
    {
        using var fixture = new Fixture();
        var config = fixture.Config;
        config.InstallStatePath = Path.Combine(config.StateRootDir, "install-state.json");
        var directory = Path.Combine(config.StateRootDir, "other-app", "prod", "stable", "1.0.0", Platform);
        Directory.CreateDirectory(directory);
        var identity = RuntimeIdentities.Current();
        var installation = RuntimeStore.InstallationId(config);
        var runtime = state == RuntimeState.Quiescent
            ? new RuntimeRecord { InstallationId = installation, State = state, Origin = "new-install" }
            : new RuntimeRecord
            {
                InstallationId = installation, State = state, Origin = "supervised", AttemptId = Guid.NewGuid().ToString("N"),
                TokenHash = new string('a', 64), ManifestHash = new string('b', 64),
                Requester = identity, Host = state == RuntimeState.Running ? identity : null, EntryPoint = identity.Executable
            };
        var path = Path.Combine(directory, "runtime-state.json");
        RuntimeStatePersistence.WriteSnapshot(path, runtime);
        Assert.Equal(allowed, LauncherUpdateStartup.CanRestartWithLocalRuntime(config));
    }

    private static HttpResponseMessage TransferResponse(HttpStatusCode status, HttpContent content, long length, string tag = "\"release\"")
    {
        content.Headers.ContentLength = length;
        return new(status) { Content = content, Headers = { ETag = new(tag) } };
    }

    private sealed class InterruptAfterPrefix(byte[] prefix, CancellationTokenSource cancel) : MemoryStream(prefix)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position < Length) return base.ReadAsync(buffer, cancellationToken);
            cancel.Cancel();
            return ValueTask.FromCanceled<int>(cancel.Token);
        }
    }

    [Fact]
    public async Task RecommendingTheRetainedVersionAfterRejectionDoesNotReportLatest()
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var rejected = fixture.Client(null, deadline);
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, rejected);
        var state = fixture.Update.ReadState();
        fixture.Update.Reject(state, state.Pending!, "candidate-exited");
        using var retained = fixture.Client(null, deadline, "1.0.0");
        var reason = await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, retained);
        var check = LauncherUpdateDiagnostics.Result(reason);
        Assert.Equal("fallback", check.Result);
        Assert.Contains("이전 버전 사용 중", LauncherUpdateStartup.CheckNotice(check));
        Assert.True(LauncherUpdateStartup.NeedsStartupNotice(check));
    }

    [Fact]
    public async Task CorruptOrFullHistoryAndSnapshotWriteFailureHaveDifferentReasons()
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline);
        var phase = LauncherUpdateReason.Configuration;
        Task<LauncherUpdateReason> Stage() => fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token,
            client, value => phase = value);
        var record = Path.Combine(fixture.Root, "launcher-update-state", "general.json");
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.WriteAllText(record, "broken JSON");
        await Assert.ThrowsAsync<JsonException>(Stage);
        Assert.Equal(LauncherUpdateReason.StateRead, phase);

        var slot = new LauncherUpdateSlot(Version, new string('a', 64), Origin);
        fixture.Update.Save(new(Failures: Enumerable.Repeat(new LauncherUpdateFailure(slot, "failed"), 1024).ToArray()));
        Assert.Equal(LauncherUpdateReason.FailureHistoryFull, await Stage());
        fixture.Update.Save(new());
        RuntimeStatePersistence.Boundary.Value = (path, step) =>
        {
            if (path == record && step == "replace") throw new IOException("Fixture could not replace snapshot.");
        };
        try { await Assert.ThrowsAsync<IOException>(Stage); }
        finally { RuntimeStatePersistence.Boundary.Value = null; }
        Assert.Equal(LauncherUpdateReason.StateWrite, phase);
        Assert.Null(fixture.Update.ReadState().Pending);
    }

    [Fact]
    public void DiagnosticLogIsScopedToTheBootstrapAndConfiguration()
    {
        using var fixture = new Fixture();
        var prefs = Path.Combine(fixture.Root, "prefs");
        var config = Path.Combine(fixture.Root, "launcher.config.json");
        var prior = Environment.GetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride);
        Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, prefs);
        try
        {
            Assert.Equal("not-checked", LauncherUpdateDiagnostics.Read(fixture.Root, config).Result);
            Assert.False(Directory.Exists(prefs));
            const LauncherUpdateReason phase = LauncherUpdateReason.ManifestRequest;
            var keyPath = Path.Combine(fixture.Root, "private-trust", "release-signing.pem");
            var error = new HttpRequestException("token=fixture-secret", new IOException($"Cannot read key {keyPath}"),
                HttpStatusCode.Forbidden);
            var report = LauncherUpdateDiagnostics.Result(phase, error);
            LauncherUpdateDiagnostics.Write(fixture.Root, config, report, phase, error);
            Assert.Equal(report, LauncherUpdateDiagnostics.Read(fixture.Root, config));
            var log = Assert.Single(Directory.GetFiles(Path.Combine(prefs, "launcher-update-diagnostics")));
            var contents = File.ReadAllText(log);
            Assert.DoesNotContain("fixture-secret", contents);
            Assert.DoesNotContain("private-trust", contents);
            Assert.Contains(nameof(IOException), contents);
            Assert.Equal("not-checked", LauncherUpdateDiagnostics.Read(fixture.Root, config + ".other").Result);
            Assert.Equal("not-checked", LauncherUpdateDiagnostics.Read(Path.Combine(fixture.Root, "other"), config).Result);
            File.WriteAllText(log, """{"check":{"checkedUtc":"2026-12-03T00:00:00Z","result":"failed","reason":"unexpected"}}""");
            Assert.Equal("unavailable", LauncherUpdateDiagnostics.Read(fixture.Root, config).Result);
        }
        finally { Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, prior); }
    }

    [Fact]
    public async Task WindowsUpdateRejectsAJunctionSubstitutedAtPublication()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline);
        var unrelated = Directory.CreateDirectory(Path.Combine(fixture.Root, "unrelated")).FullName;
        var marker = Path.Combine(unrelated, "preserved.txt");
        await File.WriteAllTextAsync(marker, "preserve this folder");
        string? link = null;
        var detached = Path.Combine(fixture.Root, "original-attempt");
        var inserted = false;
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(() => fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token,
                client, beforeDirectoryPublish: attempt =>
                {
                    link = attempt;
                    Directory.Move(attempt, detached);
                    using var process = Process.Start(new ProcessStartInfo("cmd.exe",
                        $"/d /c mklink /J \"{attempt}\" \"{unrelated}\"") { UseShellExecute = false, CreateNoWindow = true })!;
                    Assert.True(process.WaitForExit(5000));
                    Assert.Equal(0, process.ExitCode);
                    inserted = true;
                }));
            Assert.True(inserted);
            Assert.True(Directory.Exists(detached));
            Assert.Equal("preserve this folder", await File.ReadAllTextAsync(marker));
            Assert.True(SafePath.IsReparsePoint(link!));
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(fixture.Root, PortableLauncherUpdate.VersionsDirectory)));
            Assert.Null(fixture.Update.ReadState().Pending);
        }
        finally
        {
            if (link is not null && SafePath.IsReparsePoint(link)) Directory.Delete(link);
        }
    }

    [Fact]
    public async Task WindowsUpdatePinsValidatedFoldersBeforeOpeningTheUpdateLock()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline);
        var versions = Directory.CreateDirectory(Path.Combine(fixture.Root, PortableLauncherUpdate.VersionsDirectory)).FullName;
        var displaced = versions + ".displaced";
        var checkedBeforeWrite = false;
        var reason = await fixture.Update.StageAsync(fixture.Config, Version, deadline.Token, client, phase =>
        {
            if (phase != LauncherUpdateReason.UpdateLock) return;
            var error = Record.Exception(() => Directory.Move(versions, displaced));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
            Assert.False(Directory.Exists(displaced));
            checkedBeforeWrite = true;
        });
        Assert.True(checkedBeforeWrite);
        Assert.Equal(LauncherUpdateReason.UpToDate, reason);
        Directory.Move(versions, displaced);
        Assert.True(Directory.Exists(displaced));
    }

    [Theory]
    [InlineData("S-1-1-0", false)]
    [InlineData("S-1-5-11", true)]
    public void WindowsUpdatePermissionFailureNamesTheBlockingWriterAndItsInheritance(string sid, bool inherited)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var staging = Directory.CreateDirectory(Path.Combine(fixture.Root, "staging"));
        var directory = staging.CreateSubdirectory("launcher");
        using var identity = WindowsIdentity.GetCurrent();
        var writer = new SecurityIdentifier(sid);
        var writerName = writer.Translate(typeof(NTAccount)).Value;
        var changed = inherited ? staging : directory;
        var original = changed.GetAccessControl();
        var unsafeAcl = changed.GetAccessControl();
        unsafeAcl.AddAccessRule(new FileSystemAccessRule(writer, FileSystemRights.Write,
            inherited ? InheritanceFlags.ContainerInherit : InheritanceFlags.None,
            inherited ? PropagationFlags.InheritOnly : PropagationFlags.None, AccessControlType.Allow));
        var prior = Environment.GetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride);
        var updater = new PortableLauncherUpdate(directory.FullName, "windows-x64", "general");
        updater.CheckProtectedPaths(fixture.Config);
        try
        {
            Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, Path.Combine(fixture.Root, "prefs"));
            changed.SetAccessControl(unsafeAcl);
            var error = Assert.Throws<LauncherUpdatePathException>(() => updater.CheckProtectedPaths(fixture.Config));
            const LauncherUpdateReason phase = LauncherUpdateReason.ProtectedPath;
            var report = LauncherUpdateDiagnostics.Result(phase, error);
            var access = Assert.IsType<LauncherUpdateDirectoryAccess>(report.PathFailure?.DirectoryAccess);
            Assert.Equal(directory.FullName, access.Directory);
            Assert.Equal(identity.Name, access.Account, ignoreCase: true);
            Assert.Equal(directory.GetAccessControl().GetOwner(typeof(NTAccount))!.Value, access.Owner, ignoreCase: true);
            Assert.Equal(writerName, access.BlockingWriter);
            Assert.Equal(sid, access.BlockingWriterSid);
            Assert.Equal(inherited, access.BlockingWriterInherited);
            var folder = Assert.Single(report.PathFailure!.UpdateFolders!);
            Assert.Equal(directory.FullName, folder.Folder);
            var grant = Assert.Single(folder.Grants);
            Assert.Equal(writerName, grant.Account);
            Assert.Equal(sid, grant.Sid);
            Assert.Equal(inherited, grant.Inherited);
            Assert.False(grant.InheritOnly);
            Assert.Equal((int)FileSystemRights.Write, grant.Mask & (int)FileSystemRights.Write);
            var config = Path.Combine(fixture.Root, "launcher.config.json");
            LauncherUpdateDiagnostics.Write(fixture.Root, config, report, phase, error, fixture.Config);
            var saved = LauncherUpdateDiagnostics.Read(fixture.Root, config);
            Assert.Equal(access, saved.PathFailure?.DirectoryAccess);
            Assert.Equal(report.FormatPathFailure(), saved.FormatPathFailure());
            Assert.Contains(writerName, saved.FormatPathFailure());
            Assert.Empty(directory.EnumerateFileSystemInfos());
        }
        finally
        {
            changed.SetAccessControl(original);
            Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, prior);
        }
    }

    [Fact]
    public void WindowsFolderRepairGuidancePointsToTheVerifiedReleaseScript()
    {
        var instructions = WindowsUpdateFolderInstructions.Format(@"D:\Lab Folder\Launcher", @"LAB\runner");
        var copy = WindowsUpdateFolderInstructions.Command(@"D:\Lab Folder\Launcher", @"LAB\runner");
        Assert.Contains("Release에서 받은 ZIP의 SHA-256을 먼저 확인", instructions);
        Assert.Contains("관리자 Windows PowerShell", instructions);
        Assert.StartsWith("& {", copy);
        Assert.Contains("ZIP 경로를 아직 지정하지 않았습니다", copy);
        Assert.Contains("$zip = @'\n<ZIP 전체 경로>\n'@", copy);
        Assert.Contains("$expected = '<Release의 SHA-256 값>'", copy);
        Assert.Contains(@"$folder = 'D:\Lab Folder\Launcher'", copy);
        Assert.Contains(@"$account = 'LAB\runner'", copy);
        Assert.Contains("'O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)'", copy);
        Assert.Contains("$actual.GetSecurityDescriptorSddlForm('Owner,Access') -cne $acl.GetSecurityDescriptorSddlForm('Owner,Access')", copy);
        Assert.Contains("Copy-Item -LiteralPath $zip -Destination $copy", copy);
        Assert.Contains("(Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -ne $expected", copy);
        Assert.Contains("Expand-Archive -LiteralPath $copy -DestinationPath $expanded", copy);
        Assert.Contains("$prepare = Join-Path $expanded 'prepare-launcher-folder.ps1'", copy);
        Assert.Contains("-File $prepare -LauncherFolder $folder -RunAsAccount $account", copy);
        Assert.Contains("Write-Warning ('보호 작업 폴더 정리 실패 · ' + $work) -WarningAction Continue", copy);
        Assert.Contains("if ($workCreated) { ' · 보호 작업 폴더 ' + $work }", copy);
        Assert.True(copy.IndexOf("Copy-Item", StringComparison.Ordinal) <
            copy.IndexOf("Get-FileHash", StringComparison.Ordinal));
        Assert.True(copy.IndexOf("Get-FileHash", StringComparison.Ordinal) <
            copy.IndexOf("Expand-Archive", StringComparison.Ordinal));
        Assert.True(copy.IndexOf("Expand-Archive", StringComparison.Ordinal) <
            copy.IndexOf("-File $prepare", StringComparison.Ordinal));
        Assert.True(copy.IndexOf("Pop-Location", StringComparison.Ordinal) <
            copy.IndexOf("[IO.Directory]::Delete($cleanup.FullName, $true)", StringComparison.Ordinal));
        Assert.Contains(copy, instructions);
        Assert.Equal(".txt", Path.GetExtension(WindowsUpdateFolderInstructions.FileName));
    }

    [Theory]
    [InlineData("D:\\Lab\r\nRelease.zip")]
    [InlineData("D:\\Lab\r\n'@\r\nRelease.zip")]
    [InlineData("D:\\Lab\0Release.zip")]
    [InlineData("D:\\Lab\tRelease.zip")]
    [InlineData("D:\\Lab\u2028Release.zip")]
    [InlineData("D:\\Lab\u2029Release.zip")]
    public void WindowsFolderRepairBlockOmitsZipPathsWithUnsafeCharacters(string zipPath)
    {
        var block = WindowsUpdateFolderInstructions.Command(@"D:\Launcher", @"LAB\runner", zipPath);
        Assert.Contains("선택한 경로에 줄바꿈 또는 제어 문자가 있습니다", block);
        Assert.Contains("$zip = @'\n<ZIP 전체 경로>\n'@", block);
        Assert.DoesNotContain(zipPath, block);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(@"D:\릴리스 폴더\파일 ' ’ ‘ ‚ ‛ $ ; , 묶음.zip", false)]
    [InlineData(@"D:\릴리스 폴더\파일 ' ’ ‘ ‚ ‛ $ ; , 묶음.zip", true)]
    [InlineData(@"D:\릴리스 폴더\'@ 시작.zip", false)]
    [InlineData(@"D:\릴리스 폴더\'@ 시작.zip", true)]
    public async Task WindowsFolderRepairBlockParsesAsOneInteractiveCommandInWindowsPowerShell51(string? zipPath, bool fillPlaceholder)
    {
        if (!OperatingSystem.IsWindows()) return;
        var block = WindowsUpdateFolderInstructions.Command(@"D:\Lab '‘’\Launcher", @"LAB\runner", fillPlaceholder ? null : zipPath);
        var usesHereString = fillPlaceholder || zipPath is null;
        if (fillPlaceholder)
            block = block.Replace("\n<ZIP 전체 경로>\n", $"\n{zipPath}\n", StringComparison.Ordinal);
        var lines = block.ReplaceLineEndings("\n").Split('\n');
        if (usesHereString) Assert.Contains("'@", lines);
        else Assert.DoesNotContain("'@", lines);
        var encodedBlock = Convert.ToBase64String(Encoding.UTF8.GetBytes(block));
        var encodedZip = Convert.ToBase64String(Encoding.UTF8.GetBytes(zipPath ?? "<ZIP 전체 경로>"));
        var expectedType = usesHereString ? "SingleQuotedHereString" : "SingleQuoted";
        var parser = $$"""
            $ErrorActionPreference = 'Stop'
            if ($PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1) { exit 2 }
            $text = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{encodedBlock}}'))
            $tokens = $null; $errors = $null
            $script = [System.Management.Automation.Language.Parser]::ParseInput($text, [ref]$tokens, [ref]$errors)
            if ($errors.Count -ne 0) { $errors | Out-String | Write-Error }
            if ($script.EndBlock.Statements.Count -ne 1) { exit 3 }
            $zipAssignment = $script.Find({
                param($node)
                $node -is [System.Management.Automation.Language.AssignmentStatementAst] -and $node.Left.Extent.Text -eq '$zip'
            }, $true)
            $originalZip = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{encodedZip}}'))
            if ($zipAssignment.Right -isnot [System.Management.Automation.Language.CommandExpressionAst] -or
                $zipAssignment.Right.Expression -isnot [System.Management.Automation.Language.StringConstantExpressionAst] -or
                $zipAssignment.Right.Expression.StringConstantType.ToString() -ne '{{expectedType}}' -or
                $zipAssignment.Right.Expression.Value -cne $originalZip) { exit 7 }
            $placeholderResult = @(& ($script.GetScriptBlock()))
            if ($placeholderResult.Count -ne 0 -or $global:LASTEXITCODE -ne 1) { exit 4 }
            $grantAssignment = $script.Find({
                param($node)
                $node -is [System.Management.Automation.Language.AssignmentStatementAst] -and $node.Left.Extent.Text -eq '$unsafeGrant'
            }, $true)
            $grantCheck = [ScriptBlock]::Create($grantAssignment.Extent.Text + [Environment]::NewLine + '[bool]$unsafeGrant')
            $trusted = 'S-1-5-32-544', 'S-1-5-18'
            $parentAcl = [Security.AccessControl.RawSecurityDescriptor]::new('O:BAD:P(A;;FA;;;BA)(A;OICIIO;FA;;;CO)(A;;0x1200a9;;;BU)')
            if (& $grantCheck) { exit 5 }
            $parentAcl = [Security.AccessControl.RawSecurityDescriptor]::new('O:BAD:P(A;;FA;;;BA)(A;;0x2;;;BU)')
            if (-not (& $grantCheck)) { exit 6 }
            $cleanupBlock = $script.Find({
                param($node)
                $node -is [System.Management.Automation.Language.TryStatementAst] -and
                    $node.Body.Statements[0].Extent.Text.StartsWith('$cleanup = Get-Item')
            }, $true)
            $runCleanup = [ScriptBlock]::Create($cleanupBlock.Extent.Text + [Environment]::NewLine + "Write-Output 'OK'")
            $parent = Join-Path ([IO.Path]::GetTempPath()) ('uedt-repair-test-' + [Guid]::NewGuid().ToString('N'))
            $work = Join-Path $parent 'work'
            try {
                [void][IO.Directory]::CreateDirectory($work)
                $file = Join-Path $work 'release.zip'
                [IO.File]::WriteAllText($file, 'fixture')
                $locked = [IO.File]::Open($file, 'Open', 'ReadWrite', 'None')
                try {
                    $WarningPreference = 'Stop'
                    $result = @(& $runCleanup 3>&1)
                    if ($result.Count -ne 2 -or $result[0] -isnot [Management.Automation.WarningRecord] -or
                        !$result[0].Message.EndsWith($work) -or $result[1] -ne 'OK' -or
                        ![IO.File]::Exists($file)) { exit 8 }
                } finally {
                    $locked.Dispose()
                }
                if ((& $runCleanup) -ne 'OK' -or [IO.Directory]::Exists($work)) { exit 9 }
            } finally {
                if ([IO.File]::Exists((Join-Path $work 'release.zip'))) { [IO.File]::Delete((Join-Path $work 'release.zip')) }
                if ([IO.Directory]::Exists($work)) { [IO.Directory]::Delete($work) }
                if ([IO.Directory]::Exists($parent)) { [IO.Directory]::Delete($parent) }
            }
            Write-Output 'OK'
            """;
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        var harness = Path.Combine(Path.GetTempPath(), $"uedt-ps51-{Guid.NewGuid():N}.ps1");
        try
        {
            File.WriteAllText(harness, parser, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", harness })
                info.ArgumentList.Add(arg);
            info.StandardErrorEncoding = Encoding.UTF8;
            using var process = Process.Start(info)!;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var stdout = process.StandardOutput.ReadToEndAsync(deadline.Token);
            var stderr = process.StandardError.ReadToEndAsync(deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            var diagnostic = await stderr;
            Assert.True(process.ExitCode == 0, $"Windows PowerShell exited {process.ExitCode}. {diagnostic}");
            Assert.Contains("단계: prepare-folder   종료 코드: 1", diagnostic);
            Assert.Contains(".share.log", diagnostic);
            Assert.Equal("OK", (await stdout).Trim());
        }
        finally { File.Delete(harness); }
    }

    [Fact]
    public void LauncherDoesNotEmbedAnAdministratorRepairScriptOrElevationHandler()
    {
        var launcher = typeof(Program).Assembly;
        Assert.Null(launcher.GetType("UeDtLauncher.WindowsUpdateFolderAction"));
        Assert.DoesNotContain("prepare-launcher-folder.ps1", launcher.GetManifestResourceNames());
        Assert.DoesNotContain("WindowsLauncherFolderAcl.cs", launcher.GetManifestResourceNames());
    }

    [Fact]
    public void WindowsUpdateGrantPolicyExcludesCreatorOwnerAndKeepsEffectiveOrPropagatingUntrustedWrites()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = WindowsIdentity.GetCurrent();
        var acl = new RawAcl(GenericAcl.AclRevision, 5);
        var creator = new SecurityIdentifier("S-1-3-0");
        var users = new SecurityIdentifier("S-1-5-32-545");
        var everybody = new SecurityIdentifier("S-1-1-0");
        void Add(SecurityIdentifier principal, AceFlags flags, int mask) =>
            acl.InsertAce(acl.Count, new CommonAce(flags, AceQualifier.AccessAllowed, mask, principal, false, null));

        Add(creator, AceFlags.InheritOnly | AceFlags.ContainerInherit, 0x10000000);
        Add(creator, AceFlags.Inherited, 0x2);
        Assert.Empty(WindowsPortableStorage.BlockingUpdateGrants(acl, identity.User!));
        Add(users, AceFlags.None, 0x2);
        Add(users, AceFlags.Inherited, 0x4);
        Add(everybody, AceFlags.InheritOnly, 0x2);
        Add(everybody, AceFlags.InheritOnly | AceFlags.ObjectInherit, 0x4);

        var grants = new List<(SecurityIdentifier, int, AceFlags)>();
        foreach (var ace in WindowsPortableStorage.BlockingUpdateGrants(acl, identity.User!))
            grants.Add((ace.SecurityIdentifier, ace.AccessMask, ace.AceFlags));
        Assert.Equal(new[] { (users, 0x2, AceFlags.None), (users, 0x4, AceFlags.Inherited),
            (everybody, 0x4, AceFlags.InheritOnly | AceFlags.ObjectInherit) }, grants);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void WindowsRegistrationAcceptsVolumeRootModifyWithProtectedInstallationAcl()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        var authenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        var root = new RawSecurityDescriptor("O:BAG:BAD:(A;;FA;;;BA)(A;;FA;;;SY)");
        root.DiscretionaryAcl!.InsertAce(2, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed,
            (int)FileSystemRights.Modify, authenticatedUsers, false, null));
        root.DiscretionaryAcl.InsertAce(3, new CommonAce(AceFlags.ObjectInherit | AceFlags.ContainerInherit | AceFlags.InheritOnly,
            AceQualifier.AccessAllowed, (int)FileSystemRights.Modify, authenticatedUsers, false, null));
        var install = new RawSecurityDescriptor($"O:{user.Value}G:BAD:P(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;FA;;;{user.Value})");

        WindowsPortableStorage.ValidateUpdateRegistrationAncestorAcl(@"D:\", root, user, volumeRoot: true);
        Assert.Throws<UnauthorizedAccessException>(() =>
            WindowsPortableStorage.ValidateUpdateRegistrationAncestorAcl(@"D:\", root, user));
        WindowsPortableStorage.ValidateUpdateRegistrationAncestorAcl(@"D:\DT Launcher", install, user);
        WindowsPortableStorage.ValidateUpdateRegistrationAcl(install, user);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void WindowsRegistrationNamesInheritedModifyOnTheBlockedInstallationDirectory()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User!;
        var authenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        var directory = new RawSecurityDescriptor($"O:{user.Value}G:BAD:(A;OICI;FA;;;{user.Value})");
        directory.DiscretionaryAcl!.InsertAce(1, new CommonAce(AceFlags.Inherited | AceFlags.ObjectInherit | AceFlags.ContainerInherit,
            AceQualifier.AccessAllowed, (int)FileSystemRights.Modify, authenticatedUsers, false, null));
        const string path = @"D:\DT 'Launcher’";
        var blocked = Assert.Throws<UnauthorizedAccessException>(() =>
            WindowsPortableStorage.ValidateUpdateRegistrationAncestorAcl(path, directory, user));
        Assert.Contains(path, blocked.Message);
        Assert.Contains(authenticatedUsers.Value, blocked.Message);
        Assert.Contains("속성 쓰기, 삭제", blocked.Message);
        Assert.Contains("상속", blocked.Message);
        Assert.Contains($"icacls.exe 'D:\\DT ''Launcher’’' /inheritance:r /grant:r '*{user.Value}:(OI)(CI)F' " +
            "'*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F'", blocked.Message);

        directory.DiscretionaryAcl.InsertAce(1, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed,
            (int)FileSystemRights.Read, authenticatedUsers, false, null));
        blocked = Assert.Throws<UnauthorizedAccessException>(() =>
            WindowsPortableStorage.ValidateUpdateRegistrationAncestorAcl(path, directory, user));
        Assert.DoesNotContain("icacls", blocked.Message);
    }

    [Theory]
    [InlineData(0x00000040)] // FILE_DELETE_CHILD
    [InlineData(0x00040000)] // WRITE_DAC
    [InlineData(0x00080000)] // WRITE_OWNER
    [InlineData(0x40000000)] // GENERIC_WRITE
    [InlineData(0x10000000)] // GENERIC_ALL
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void WindowsRegistrationStillRejectsUnsafeVolumeRootRights(int right)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = WindowsIdentity.GetCurrent();
        var authenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        var root = new RawSecurityDescriptor("O:BAG:BAD:(A;;FA;;;BA)(A;;FA;;;SY)");
        root.DiscretionaryAcl!.InsertAce(2, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed,
            (int)FileSystemRights.Modify | right, authenticatedUsers, false, null));

        var blocked = Assert.Throws<UnauthorizedAccessException>(() =>
            WindowsPortableStorage.ValidateUpdateRegistrationAncestorAcl(@"D:\", root, identity.User!, volumeRoot: true));
        Assert.Contains(@"D:\", blocked.Message);
        Assert.Contains(authenticatedUsers.Value, blocked.Message);
        Assert.Contains($"0x{right:X8}", blocked.Message);
        Assert.DoesNotContain("icacls", blocked.Message);
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void WindowsFirstLaunchUsesActualInheritedInstallationAclAndReportsTheBlockedPath()
    {
        if (!OperatingSystem.IsWindows()) return;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        using var fixture = new Fixture(root: Path.Combine(local, "ue-dt-first-launch-acl-" + Guid.NewGuid().ToString("N")));
        var parent = Directory.CreateDirectory(Path.Combine(fixture.Root, "parent"));
        var security = parent.GetAccessControl();
        var authenticatedUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        security.AddAccessRule(new FileSystemAccessRule(authenticatedUsers, FileSystemRights.Modify,
            InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit, PropagationFlags.InheritOnly, AccessControlType.Allow));
        parent.SetAccessControl(security);

        var protectedInstall = Path.Combine(parent.FullName, "protected");
        WindowsPortableStorage.EnsurePrivateDirectory(protectedInstall);
        var protectedExe = Path.Combine(protectedInstall, "UeDtLauncher.exe");
        File.WriteAllText(protectedExe, "fixture");
        WindowsFirstLaunch.ValidateLocation(protectedInstall, protectedExe);

        var inheritedInstall = Directory.CreateDirectory(Path.Combine(parent.FullName, "inherited")).FullName;
        var inheritedExe = Path.Combine(inheritedInstall, "UeDtLauncher.exe");
        File.WriteAllText(inheritedExe, "fixture");
        var blocked = Assert.Throws<WindowsFirstLaunchLocationException>(() => WindowsFirstLaunch.ValidateLocation(inheritedInstall, inheritedExe));
        Assert.Contains($"폴더 {inheritedInstall}", blocked.Message);
        Assert.Contains(authenticatedUsers.Value, blocked.Message);
        Assert.Contains("속성 쓰기, 삭제", blocked.Message);
        Assert.Contains(@"%LOCALAPPDATA%\UE-DT-Launcher\Windows", blocked.Message);
    }

    [Fact]
    public void WindowsRegistrationCheckRejectsUntrustedFileWritesAndParentReplacement()
    {
        if (!OperatingSystem.IsWindows()) return;
        // A shared Temp ancestor can grant another local service write access.
        // Use the same private profile boundary as a registered Windows PC.
        using var fixture = new Fixture(root: Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ue-dt-acl-" + Guid.NewGuid().ToString("N")));
        var folder = Directory.CreateDirectory(Path.Combine(fixture.Root, "등록 폴더"));
        var file = new FileInfo(Path.Combine(folder.FullName, "launcher.config.json"));
        File.WriteAllText(file.FullName, "{}");
        using (var read = WindowsPortableStorage.OpenUpdateRegistration(file.FullName))
            Assert.Equal((int)'{', read.ReadByte());

        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        var fileSecurity = file.GetAccessControl();
        var original = fileSecurity.GetSecurityDescriptorBinaryForm();
        foreach (var right in new[] { FileSystemRights.WriteData, FileSystemRights.Delete,
                     FileSystemRights.ChangePermissions, FileSystemRights.TakeOwnership })
        {
            try
            {
                fileSecurity.AddAccessRule(new FileSystemAccessRule(users, right, AccessControlType.Allow));
                file.SetAccessControl(fileSecurity);
                Assert.Throws<UnauthorizedAccessException>(ReadRegistration);
            }
            finally
            {
                fileSecurity.SetSecurityDescriptorBinaryForm(original, AccessControlSections.Access);
                file.SetAccessControl(fileSecurity);
            }
        }

        var directorySecurity = folder.GetAccessControl();
        var directoryOriginal = directorySecurity.GetSecurityDescriptorBinaryForm();
        try
        {
            directorySecurity.AddAccessRule(new FileSystemAccessRule(users,
                FileSystemRights.DeleteSubdirectoriesAndFiles, AccessControlType.Allow));
            folder.SetAccessControl(directorySecurity);
            Assert.Throws<UnauthorizedAccessException>(ReadRegistration);
        }
        finally
        {
            directorySecurity.SetSecurityDescriptorBinaryForm(directoryOriginal, AccessControlSections.Access);
            folder.SetAccessControl(directorySecurity);
        }

        void ReadRegistration()
        {
            if (OperatingSystem.IsWindows())
                using (WindowsPortableStorage.OpenUpdateRegistration(file.FullName)) { }
        }
    }

    [Fact]
    public void WindowsRegistrationAclAcceptsAdministratorsSidWithReadOnlyRegistrationAccess()
    {
        if (!OperatingSystem.IsWindows()) return;
        var user = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        var acl = new RawSecurityDescriptor("O:BAG:BAD:(A;;FA;;;BA)(A;;FA;;;SY)(A;;FR;;;S-1-5-21-1-2-3-1001)");
        WindowsPortableStorage.ValidateUpdateRegistrationAcl(acl, user);
        Assert.Equal("S-1-5-32-544", acl.Owner?.Value);
    }

    [Fact]
    public void WindowsUpdateReportsAllBlockedFoldersAndLinkWithoutWriting()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var version = Directory.CreateDirectory(Path.Combine(fixture.Root, "launcher-versions", "slot"));
        var state = Directory.CreateDirectory(Path.Combine(fixture.Root, "launcher-update-state"));
        var staging = Directory.CreateDirectory(Path.Combine(fixture.Root, "staging", "launcher"));
        var ordinary = new SecurityIdentifier("S-1-5-32-545");
        var everyone = new SecurityIdentifier("S-1-1-0");
        var ordinarySid = ordinary.Value;
        var everyoneSid = everyone.Value;
        foreach (var (path, mask) in new[] { (version, (FileSystemRights)0x2), (state, (FileSystemRights)0x4) })
        {
            var acl = path.GetAccessControl();
            acl.AddAccessRule(new FileSystemAccessRule(ordinary, mask, AccessControlType.Allow));
            acl.AddAccessRule(new FileSystemAccessRule(everyone, FileSystemRights.WriteAttributes, AccessControlType.Allow));
            path.SetAccessControl(acl);
        }
        var link = Path.Combine(staging.FullName, "link");
        using (var command = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = $"/d /c mklink /j \"{link}\" \"{version.FullName}\"",
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true
        })!)
        {
            command.WaitForExit();
            Assert.Equal(0, command.ExitCode);
        }
        try
        {
            var folders = fixture.Update.InspectWindowsUpdateFolders();
            Assert.Equal(3, folders.Length);
            foreach (var (path, mask) in new[] { (version, 0x2), (state, 0x4) })
            {
                var failure = Assert.Single(folders, folder => folder.Folder == path.FullName);
                Assert.Contains(failure.Grants, grant => grant.Sid == ordinarySid && (grant.Mask & mask) == mask);
                Assert.Contains(failure.Grants, grant => grant.Sid == everyoneSid);
            }
            Assert.Empty(Assert.Single(folders, folder => folder.Folder == link).Grants);
            Assert.Empty(state.GetFiles());
            Assert.Empty(version.GetFiles());
        }
        finally { Directory.Delete(link); }
    }

    [Fact]
    public async Task WindowsDoctorReportsFilesOccupyingRequiredUpdateFolders()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        fixture.Config.TargetPlatform = LauncherBuildInfo.Platform;
        fixture.Config.Security.EnforceCatalogFreshness = true;
        var configPath = Path.Combine(fixture.Root, "launcher.config.json");
        await JsonFiles.WriteAsync(configPath, fixture.Config);
        var paths = new[] { "launcher-update-state", PortableLauncherUpdate.VersionsDirectory, "staging" }
            .Select(name => Path.Combine(fixture.Root, name)).ToArray();
        foreach (var path in paths) File.WriteAllText(path, "blocking file");

        var folders = fixture.Update.InspectWindowsUpdateFolders();
        Assert.Equal(paths, folders.Select(folder => folder.Folder));
        Assert.All(folders, folder => Assert.Contains("파일이 있습니다", folder.Problem));
        var diagnostic = await LauncherUpdateDiagnostics.ReadForDoctorAsync(fixture.Root, configPath);
        Assert.True(diagnostic.CurrentPathCheck);
        Assert.Equal("protected-path", diagnostic.Reason);
        Assert.Equal(paths, diagnostic.PathFailure!.UpdateFolders!.Select(folder => folder.Folder));
        Assert.All(paths, path => Assert.Equal("blocking file", File.ReadAllText(path)));
    }

    [Fact]
    public void ProtectedPathDiagnosticsFallBackToPrivateWindowsStorageAndKeepPathsMasked()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var blockedPreferences = Path.Combine(fixture.Root, "prefs-file");
        File.WriteAllText(blockedPreferences, "");
        var config = Path.Combine(fixture.Root, "launcher.config.json");
        var prior = Environment.GetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride);
        Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, blockedPreferences);
        try
        {
            var secret = Path.Combine(fixture.Root, "launcher-versions", "private-key-location");
            fixture.Config.ManifestPublicKeyPath = secret;
            var error = Assert.Throws<LauncherUpdatePathException>(() => fixture.Update.CheckProtectedPaths(fixture.Config, config));
            const LauncherUpdateReason phase = LauncherUpdateReason.ProtectedPath;
            var report = LauncherUpdateDiagnostics.Result(phase, error);
            LauncherUpdateDiagnostics.Write(fixture.Root, config, report, phase, error, fixture.Config);
            Assert.Equal(report, LauncherUpdateDiagnostics.Read(fixture.Root, config));
            Assert.Null(LauncherUpdateDiagnostics.Read(fixture.Root, config + ".other").PathFailure);
            var detail = Assert.IsType<LauncherUpdatePathFailure>(report.PathFailure);
            Assert.Equal("manifestPublicKeyPath", detail.Item);
            Assert.StartsWith("masked-", detail.MaskedPath);
            Assert.Equal(nameof(InvalidDataException), detail.ErrorType);
            Assert.Equal("launcher-versions", detail.UpdateDirectory);
            var folder = Assert.Single(Directory.GetDirectories(fixture.Root, "launcher-update-diagnostics-*"));
            var contents = File.ReadAllText(Assert.Single(Directory.GetFiles(folder)));
            Assert.DoesNotContain(fixture.Root, contents);
            Assert.DoesNotContain("private-key-location", contents);

            fixture.Config.ManifestPublicKeyPath = Path.Combine(folder, "protected.pem");
            LauncherUpdateDiagnostics.Write(fixture.Root, config, report with { CheckedUtc = report.CheckedUtc!.Value.AddMinutes(1) },
                phase, error, fixture.Config);
            Assert.Equal(report, LauncherUpdateDiagnostics.Read(fixture.Root, config));
        }
        finally { Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, prior); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative-data")]
    [InlineData(@"C:relative-data")]
    [InlineData(@"\relative-data")]
    [InlineData("C:\\bad\0path")]
    public void WindowsBearerAndUpdateProtectionRejectUnresolvedProgramData(string programData)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var previousLookup = ManagedLauncherPathLayout.WindowsFolderLookup.Value;
        var previousRoot = Environment.GetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT");
        Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", null);
        ManagedLauncherPathLayout.WindowsFolderLookup.Value = (folder, options) =>
        {
            Assert.Equal(Environment.SpecialFolderOption.DoNotVerify, options);
            return folder == Environment.SpecialFolder.CommonApplicationData ? programData : Environment.GetFolderPath(folder, options);
        };
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => CredentialStore.Read("fixture"));
            Assert.Throws<UnauthorizedAccessException>(() => CredentialStore.Save("fixture", "synthetic-token"));
            Assert.False(LauncherUpdateStartup.IsManagedRoot(fixture.Root));
            var failure = Assert.Throws<LauncherUpdatePathException>(() => fixture.Update.CheckProtectedPaths(fixture.Config));
            Assert.Equal("managedCredentials", failure.Item);
            Assert.IsType<UnauthorizedAccessException>(failure.InnerException);

            var redirected = Path.Combine(fixture.Root, PortableLauncherUpdate.VersionsDirectory);
            ManagedLauncherPathLayout.WindowsFolderLookup.Value = (folder, options) =>
                folder == Environment.SpecialFolder.CommonApplicationData ? redirected : Environment.GetFolderPath(folder, options);
            Assert.Equal(Path.Combine(redirected, "UE-DT Launcher", "credentials"), ManagedLauncherPathLayout.Current().CredentialRoot);
            Assert.Null(CredentialStore.Read("fixture"));
            failure = Assert.Throws<LauncherUpdatePathException>(() => fixture.Update.CheckProtectedPaths(fixture.Config));
            Assert.Equal("managedCredentials", failure.Item);
            Assert.Equal(PortableLauncherUpdate.VersionsDirectory, failure.UpdateDirectory);
            Assert.IsType<InvalidDataException>(failure.InnerException);
        }
        finally
        {
            ManagedLauncherPathLayout.WindowsFolderLookup.Value = previousLookup;
            Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", previousRoot);
        }
    }

    [Fact]
    public async Task DoctorShowsLivePathFailureWhenBothDiagnosticStoresAreBlocked()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var blockedPreferences = Path.Combine(fixture.Root, "prefs-file");
        File.WriteAllText(blockedPreferences, "protected content");
        var configPath = Path.Combine(fixture.Root, "launcher.config.json");
        fixture.Config.TargetPlatform = LauncherBuildInfo.Platform;
        fixture.Config.Security.EnforceCatalogFreshness = true;
        await JsonFiles.WriteAsync(configPath, fixture.Config);
        var originalConfig = File.ReadAllText(configPath);

        var previousLookup = ManagedLauncherPathLayout.WindowsFolderLookup.Value;
        var previousRoot = Environment.GetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT");
        var previousPreferences = Environment.GetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride);
        Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", null);
        Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, blockedPreferences);
        ManagedLauncherPathLayout.WindowsFolderLookup.Value = (folder, options) =>
            folder == Environment.SpecialFolder.CommonApplicationData ? "" : Environment.GetFolderPath(folder, options);
        try
        {
            var error = Assert.Throws<LauncherUpdatePathException>(() => fixture.Update.CheckProtectedPaths(fixture.Config, configPath));
            const LauncherUpdateReason phase = LauncherUpdateReason.ProtectedPath;
            var check = LauncherUpdateDiagnostics.Result(phase, error);
            LauncherUpdateDiagnostics.Write(fixture.Root, configPath, check, phase, error, fixture.Config);
            Assert.Null(LauncherUpdateDiagnostics.Read(fixture.Root, configPath).PathFailure);

            var observed = await LauncherUpdateDiagnostics.ReadForDoctorAsync(fixture.Root, configPath);
            Assert.True(observed.CurrentPathCheck);
            Assert.NotNull(observed.CheckedUtc);
            Assert.Equal("protected-path", observed.Reason);
            Assert.Equal(check.PathFailure, observed.PathFailure);
            Assert.Equal("managedCredentials", observed.PathFailure!.Item);
            Assert.Equal("unavailable", observed.PathFailure.MaskedPath);
            Assert.Equal(nameof(UnauthorizedAccessException), observed.PathFailure.ErrorType);
            Assert.Contains("managedCredentials", observed.FormatPathFailure());
            Assert.Null((await LauncherUpdateDiagnostics.ReadForDoctorAsync(fixture.Root, configPath + ".other")).PathFailure);
            Assert.Empty(Directory.GetDirectories(fixture.Root, "launcher-update-diagnostics-*"));
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, "launcher-update-state")));
            Assert.Equal(originalConfig, File.ReadAllText(configPath));
            Assert.Equal("protected content", File.ReadAllText(blockedPreferences));
        }
        finally
        {
            ManagedLauncherPathLayout.WindowsFolderLookup.Value = previousLookup;
            Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", previousRoot);
            Environment.SetEnvironmentVariable(Gui.LauncherUiPreferences.DirectoryOverride, previousPreferences);
        }
    }

    [Theory]
    [InlineData("update-lock")]
    [InlineData("storage-lock")]
    [InlineData("storage-inventory")]
    [InlineData("slot-publish")]
    public async Task StageReportsRealFilesystemFailures(string reason)
    {
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline);
        var slots = Path.Combine(fixture.Root, PortableLauncherUpdate.VersionsDirectory);
        switch (reason)
        {
            case "update-lock":
                Directory.CreateDirectory(Path.Combine(fixture.Root, "launcher-update-state", "general.lock"));
                break;
            case "storage-lock":
                Directory.CreateDirectory(Path.Combine(fixture.Root, "launcher-update-state", "storage.lock"));
                break;
            case "storage-inventory":
                var deep = Directory.CreateDirectory(Path.Combine(slots, "one", "two", "three", "four"));
                File.WriteAllText(Path.Combine(deep.FullName, "file"), "fixture");
                break;
            case "slot-publish":
                File.WriteAllText(slots, "blocks directory publication");
                break;
        }
        var phase = LauncherUpdateReason.Configuration;
        var error = await Record.ExceptionAsync(() => fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token,
            client, value => phase = value));
        Assert.NotNull(error);
        Assert.Equal(reason, LauncherUpdateDiagnostics.Result(phase, error).Reason);
        Assert.Null(fixture.Update.ReadState().Pending);
    }

    [Fact]
    public async Task StageReportsStoreBudgetExhaustionWithSparseLinuxFixture()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline);
        var slots = Directory.CreateDirectory(Path.Combine(fixture.Root, PortableLauncherUpdate.VersionsDirectory));
        await using (var filler = File.Create(Path.Combine(slots.FullName, "sparse")))
            filler.SetLength(PortableLauncherUpdate.MaxUpdateStoreBytes);
        Assert.Equal(LauncherUpdateReason.StorageLimit,
            await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client));
        Assert.True(fixture.Update.ReadState().StorageLimited);
        Assert.Null(fixture.Update.ReadState().Pending);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StalledCatalogRequestDistinguishesDeadlineFromShutdown(bool stopping)
    {
        using var fixture = new Fixture();
        using var lifetime = new CancellationTokenSource();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        using var handler = new StalledHttp();
        using var client = new HttpClient(handler);
        var phase = LauncherUpdateReason.Configuration;
        var stage = fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, client, value => phase = value);
        async Task<LauncherUpdateCheck> CompleteStage()
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stage);
            return LauncherUpdateDiagnostics.Result(LauncherUpdateStartup.FailureReason(phase, error, lifetime.Token), error);
        }
        var completed = CompleteStage();
        await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (stopping)
        {
            await LauncherUpdateStartup.DrainStagingAsync(lifetime, completed, TimeSpan.FromSeconds(2));
            Assert.True(completed.IsCompletedSuccessfully);
        }
        else deadline.CancelAfter(TimeSpan.FromMilliseconds(30));
        Assert.Equal(stopping ? "cancelled" : "timeout", (await completed.WaitAsync(TimeSpan.FromSeconds(5))).Reason);
    }

    [Fact]
    public async Task ShutdownReturnsWhenTheStageDoesNotRespondBeforeTheGracePeriod()
    {
        using var lifetime = new CancellationTokenSource();
        var stage = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await LauncherUpdateStartup.DrainStagingAsync(lifetime, stage.Task, TimeSpan.FromMilliseconds(30))
            .WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(lifetime.IsCancellationRequested);
        Assert.False(stage.Task.IsCompleted);
        stage.SetResult();
    }

    [Fact]
    public void DiagnosticDistinguishesDiskFullFromTransferFailure()
    {
        // /dev/full exercises the real Linux error without consuming host storage.
        var error = OperatingSystem.IsLinux() && File.Exists("/dev/full")
            ? Assert.Throws<IOException>(() =>
            {
                using var full = new FileStream("/dev/full", FileMode.Open, FileAccess.Write, FileShare.Write, bufferSize: 1);
                full.WriteByte(1);
            })
            : new IOException("Fixture storage exhausted.", OperatingSystem.IsWindows() ? 112 : 28);
        Assert.Equal("disk-full", LauncherUpdateDiagnostics.Result(LauncherUpdateReason.Download, error).Reason);
    }

    [Fact]
    public async Task IncompatibleShortcutUpdateIsRejectedOnceAndANewerCompatibleReleaseCanBePrepared()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var legacyClient = fixture.Client(null, deadline);
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, legacyClient);
        var candidate = Assert.IsType<LauncherUpdateSlot>(fixture.Update.ReadState().Pending);
        Assert.Contains("다시 열면 적용", fixture.Update.Notice);
        var shortcut = new[] { "shortcut-gui", "--config", Path.Combine(fixture.Root, "selection.json") };
        var configBoundShortcut = Program.StartsShortcutGui(shortcut);
        Assert.True(configBoundShortcut);
        var statePath = Path.Combine(fixture.Root, "launcher-update-state", "general.json");
        byte[]? recorded = null;

        // Repeat the signed candidate preflight and background staging used on
        // Windows startup without creating a GUI or starting either payload.
        for (var restart = 0; restart < 3; restart++)
        {
            var update = new PortableLauncherUpdate(fixture.Root, Platform, "general");
            Assert.True(update.TryLock(out var lease));
            using (lease)
            {
                var state = update.RecoverStartupState();
                if (state.Pending is { } pending)
                    Assert.Null(LauncherUpdateStartup.VerifyPendingCandidate(update, fixture.Config,
                        state, pending, configBoundShortcut, deadline.Token));
            }
            await update.StageAsync(fixture.Config, "1.0.0", deadline.Token, legacyClient);
            var rejected = update.ReadState();
            Assert.Null(rejected.Pending);
            Assert.Null(rejected.Trial);
            Assert.Equal(new LauncherUpdateFailure(candidate, PortableLauncherUpdate.ShortcutIncompatibleReason),
                Assert.Single(rejected.Failures!));
            Assert.Contains("호환되는 새 버전 게시", update.Notice);
            Assert.DoesNotContain("다시 열면 적용", update.Notice);
            var currentBytes = File.ReadAllBytes(statePath);
            recorded ??= currentBytes;
            Assert.Equal(recorded, currentBytes);
        }

        using var compatibleClient = fixture.Client(null, deadline, version: "3.0.0",
            generalPayload: File.ReadAllBytes(ConsoleStreamsTests.Launcher));
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, compatibleClient);
        Assert.True(fixture.Update.TryLock(out var compatibleLease));
        using (compatibleLease)
        {
            var updated = fixture.Update.RecoverStartupState();
            var compatible = Assert.IsType<LauncherUpdateSlot>(updated.Pending);
            Assert.Equal("3.0.0", compatible.Version);
            Assert.NotNull(LauncherUpdateStartup.VerifyPendingCandidate(fixture.Update, fixture.Config,
                updated, compatible, configBoundShortcut, deadline.Token));
            Assert.Contains("다시 열면 적용", fixture.Update.Notice);
        }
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
            () => fixture.ConfirmAndCommit(slot, attempt), time.Token);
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
        Assert.Throws<InvalidDataException>(() => fixture.Update.Commit(slot, attempt));
        fixture.WriteCandidateProof(slot, attempt);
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
            fixture.ConfirmAndCommit(candidate, attempt);
            controller.Cancel(); // The old implementation lost the final byte at this boundary.
        }, controller.Token);
        await child.WriteAsync(new byte[] { 1 }, limit.Token);
        await LauncherUpdateStartup.ReadPhaseAsync(child, 2, limit.Token);
        await child.WriteAsync(new byte[] { 3 }, limit.Token);
        await LauncherUpdateStartup.ReadPhaseAsync(child, 4, limit.Token);
        if (outcome == "cancel-during-publication")
        {
            fixture.WriteCandidateProof(candidate, attempt);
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
        var selected = LauncherUpdateStartup.UseKnownSlot([state.Active!, state.Previous!], (slot, token) =>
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
    public async Task SlotInventoryFailureKeepsTheSignedSlotIntactAndExplainsFallback()
    {
        using var fixture = new Fixture();
        using var time = new CancellationTokenSource();
        using var client = fixture.Client(null, time);
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", time.Token, client);
        var slot = Assert.IsType<LauncherUpdateSlot>(fixture.Update.ReadState().Pending);
        var directory = Path.GetDirectoryName(fixture.Update.Executable(slot))!;
        var report = Path.Combine(LauncherUpdateStartup.CrashLogDirectory(directory), "crash.json");
        Assert.False(SafePath.IsInside(directory, report, SafePath.FileSystemComparison));
        var work = LauncherSlotPaths.Default(Path.Combine(directory, "upload-work"));
        Assert.Equal(Path.Combine(LauncherSlotPaths.Find(directory)!.Bootstrap, "upload-work"), work);
        Assert.Throws<LauncherSlotWriteException>(() => LauncherSlotPaths.Writable(Path.Combine(directory, "report.json")));
        Assert.Throws<LauncherSlotWriteException>(() => LauncherSlotPaths.WritableTree(LauncherSlotPaths.Find(directory)!.Bootstrap));
        var extra = Directory.CreateDirectory(Path.Combine(directory, "logs"));
        await Assert.ThrowsAsync<LauncherUpdateSlotInventoryException>(() => fixture.Update.VerifySlotAsync(fixture.Config, slot, default));
        Assert.True(extra.Exists);
        var check = LauncherUpdateDiagnostics.Result(LauncherUpdateReason.SlotInventoryFallback);
        Assert.Equal("fallback", check.Result);
        Assert.True(LauncherUpdateStartup.NeedsStartupNotice(check));
        Assert.Contains("파일 구성이 변경", LauncherUpdateStartup.CheckNotice(check));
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

    public static IEnumerable<object[]> CrashCuts()
    {
        foreach (var phase in Enum.GetValues<PersistedPhase>())
        foreach (var actor in new[] { "controller", "candidate" })
        foreach (var after in new[] { false, true })
            yield return [phase, actor, after];
    }

    public static IEnumerable<object[]> ProcessCrashCuts()
    {
        var operations = new[]
        {
            "Pending", "Trial", "Health", "Window", "Ack", "Confirmation", "Publish",
            "RejectCommitted", "Reject", "Revoke", "RecoverTrial", "RecoverActive",
            "StorageSet", "StorageClear", "SnapshotFlush", "Cleanup"
        };
        foreach (var operation in operations)
        {
            if (operation == "Window" && !OperatingSystem.IsWindows()) continue;
            foreach (var actor in new[] { "controller", "candidate", "previous" })
            foreach (var after in new[] { false, true })
                yield return [operation, actor, after];
        }
    }

    [Theory]
    [MemberData(nameof(ProcessCrashCuts))]
    public async Task RealActorExitPreservesStatusAndRestartSelection(string operation, string actor, bool after)
    {
        using var fixture = new Fixture(OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var previousClient = fixture.Client(null, deadline);
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", deadline.Token, previousClient);
        var first = fixture.Update.ReadState();
        var previous = Assert.IsType<LauncherUpdateSlot>(first.Pending);
        var firstAttempt = Guid.NewGuid().ToString("N");
        fixture.Update.Save(first with { Trial = previous });
        fixture.WriteCandidateProof(previous, firstAttempt);
        fixture.ConfirmAndCommit(previous, firstAttempt);
        var initial = fixture.Update.ReadState();

        using var nextClient = fixture.Client(null, deadline, "3.0.0");
        await fixture.Update.StageAsync(fixture.Config, previous.Version, deadline.Token, nextClient);
        var staged = fixture.Update.ReadState();
        var candidate = Assert.IsType<LauncherUpdateSlot>(staged.Pending);
        var attempt = Guid.NewGuid().ToString("N");
        var stateFile = Path.Combine(fixture.Root, "launcher-update-state", "general.json");
        var partial = Path.Combine(fixture.Root, "staging", "launcher", "3.0.0", Guid.NewGuid().ToString("N"));
        if (operation == "Cleanup")
        {
            Directory.CreateDirectory(partial);
            File.WriteAllBytes(Path.Combine(partial, fixture.Update.ExecutableName), [1, 2]);
        }
        var state = operation switch
        {
            "Pending" => staged with { Pending = null },
            "Trial" or "Revoke" => staged,
            "StorageClear" => staged with { StorageLimited = true, StorageLimitedVersion = candidate.Version },
            "RecoverActive" => staged with
            {
                // The first write must record the interrupted trial, the second reject the unconfirmed active.
                Active = candidate with { Version = "4.0.0" },
                AcceptedAttempt = Guid.NewGuid().ToString("N"),
                Previous = previous,
                PreviousAcceptedAttempt = firstAttempt,
                Trial = candidate
            },
            _ => staged with { Trial = candidate }
        };
        fixture.Update.Save(state);
        if (operation is "Publish" or "RejectCommitted" or "Confirmation")
        {
            fixture.WriteCandidateProof(candidate, attempt);
            if (operation != "Confirmation")
                fixture.Update.ConfirmCandidate(candidate, attempt, Environment.ProcessId);
            if (operation == "RejectCommitted") fixture.Update.Commit(candidate, attempt);
        }
        var spec = Path.Combine(fixture.Root, "actor.json");
        await JsonFiles.WriteAsync(spec, new
        {
            fixture.Root, Platform = fixture.PlatformId, Operation = operation, After = after,
            Initial = initial, Candidate = candidate, Attempt = attempt, Channel = Guid.NewGuid().ToString("N")
        }, deadline.Token);
        using var controller = ChildActor.Start(spec, "controller");
        using var candidateProcess = ChildActor.Start(spec, "candidate");
        using var previousProcess = ChildActor.Start(spec, "previous");
        var actors = new Dictionary<string, ChildActor>
        {
            ["controller"] = controller, ["candidate"] = candidateProcess, ["previous"] = previousProcess
        };
        var ownerName = operation is "Health" or "Window" || operation == "Ack" && !after ? "candidate" : "controller";
        var owner = actors[ownerName];
        await Task.WhenAll(actors.Values.Select(child => child.ExpectAsync("ready", deadline.Token)));
        foreach (var child in actors.Values) await child.SendAsync("start", deadline.Token);
        await owner.ExpectAsync("cut", deadline.Token);
        var stopped = actors[actor];
        await stopped.CrashAsync(deadline.Token);

        LauncherUpdateSlot? Status(LauncherUpdateState snapshot) =>
            LauncherUpdateStartup.UseKnownSlot(fixture.Update.ConfirmedSlots(snapshot), (slot, token) =>
            {
                fixture.Update.VerifySlotAsync(fixture.Config, slot, token).GetAwaiter().GetResult();
                return slot;
            });
        var atCut = fixture.Update.ReadState();
        var expectedStatus = operation == "Publish" && after || operation == "RejectCommitted" && !after ? candidate : previous;
        Assert.Equal(expectedStatus, Status(atCut));
        if (operation == "RejectCommitted")
        {
            Assert.Equal(after ? previous : candidate, atCut.Active);
            Assert.Equal(after ? firstAttempt : attempt, atCut.AcceptedAttempt);
        }
        if (operation == "RecoverActive")
        {
            Assert.Null(atCut.Trial);
            Assert.Equal(after ? previous.Version : "4.0.0", atCut.Active!.Version);
            Assert.Equal(after ? 2 : 1, atCut.Failures!.Length);
        }
        if (operation == "Cleanup") Assert.Equal(!after, Directory.Exists(partial));

        if (actor != ownerName) await owner.SendAsync("resume", deadline.Token);
        foreach (var pair in actors.Where(pair => pair.Key != actor))
            await pair.Value.ExpectAsync("done", deadline.Token);
        foreach (var pair in actors.Where(pair => pair.Key != actor))
            await pair.Value.ExitAsync(deadline.Token);

        // Process exit and release of the file's exclusive share are separate observations on Windows.
        var recovered = new PortableLauncherUpdate(fixture.Root, fixture.PlatformId, "general");
        SingleInstanceLock? lease;
        while (!recovered.TryLock(out lease))
            await Task.Delay(TimeSpan.FromMilliseconds(10), deadline.Token);
        LauncherUpdateState restarted;
        using (lease) restarted = recovered.RecoverStartupState();
        var expectedRestart = operation switch
        {
            "Publish" => after || actor != ownerName ? candidate : previous,
            "RejectCommitted" => !after && actor == ownerName ? candidate : previous,
            "Ack" => actor == "previous" ? candidate : previous,
            _ => previous
        };
        Assert.Equal(expectedRestart, Status(restarted));
        Assert.Equal(expectedRestart, restarted.Active);
        Assert.Null(restarted.Trial);
        Assert.True(File.Exists(stateFile));
        if (operation == "RecoverActive")
            Assert.Equal(2, restarted.Failures!.Length);
    }

    private sealed class ChildActor : IDisposable
    {
        private readonly Process _process;
        private readonly Task<string> _stderr;

        private ChildActor(Process process)
        {
            _process = process;
            _stderr = process.StandardError.ReadToEndAsync();
        }

        internal static ChildActor Start(string spec, string role)
        {
            var output = new DirectoryInfo(AppContext.BaseDirectory);
            var root = output;
            while (!File.Exists(Path.Combine(root.FullName, "UeDtLauncher.sln")))
                root = root.Parent ?? throw new IOException("Fixture source root not found.");
            var debugOrRelease = output.Parent!.Name;
            var actor = Path.Combine(root.FullName, "tools", "LauncherUpdateTrialFixture", "bin",
                debugOrRelease, "net8.0", "LauncherUpdateTrialFixture.dll");
            var command = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { actor, "--crash-actor", spec, role }
            };
            return new(Process.Start(command) ?? throw new IOException("Could not start fixture actor."));
        }

        internal async Task ExpectAsync(string expected, CancellationToken token)
        {
            var line = await _process.StandardOutput.ReadLineAsync(token);
            Assert.True(line == expected, $"Expected '{expected}', got '{line}' from {_process.Id}. " +
                (_stderr.IsCompletedSuccessfully ? _stderr.Result : ""));
        }

        internal async Task SendAsync(string line, CancellationToken token)
        {
            await _process.StandardInput.WriteLineAsync(line.AsMemory(), token);
            await _process.StandardInput.FlushAsync(token);
        }

        internal async Task CrashAsync(CancellationToken token)
        {
            Assert.False(_process.HasExited);
            _process.Kill();
            await _process.WaitForExitAsync(token);
            Assert.NotEqual(0, _process.ExitCode);
        }

        internal async Task ExitAsync(CancellationToken token)
        {
            await SendAsync("exit", token);
            await _process.WaitForExitAsync(token);
            Assert.Equal(0, _process.ExitCode);
        }

        public void Dispose()
        {
            // Failure cleanup touches only the handle created by this fixture.
            if (!_process.HasExited) { _process.Kill(); _process.WaitForExit(); }
            _process.Dispose();
        }
    }

    public enum PersistedPhase
    {
        Download,
        Verification,
        Staging,
        Pending,
        Trial,
        HealthProof,
        WindowProof,
        Acknowledgement,
        Confirmation,
        ActivePublication,
        Commit,
        SlotCleanup,
        LegacyActiveWithoutConfirmation
    }

    [Theory]
    [MemberData(nameof(CrashCuts))]
    public async Task CrashMatrixSelectsOnlyLastConfirmedVersion(PersistedPhase phase, string actor, bool after)
    {
        using var fixture = new Fixture(OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64");
        using var time = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var previousClient = fixture.Client(null, time);
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", time.Token, previousClient);
        var first = fixture.Update.ReadState();
        var previous = Assert.IsType<LauncherUpdateSlot>(first.Pending);
        var previousAttempt = Guid.NewGuid().ToString("N");
        fixture.Update.Save(first with { Trial = previous });
        fixture.WriteCandidateProof(previous, previousAttempt);
        fixture.ConfirmAndCommit(previous, previousAttempt);

        const string next = "3.0.0";
        var attempt = Guid.NewGuid().ToString("N");
        var reached = (int)phase - (after ? 0 : 1);
        bool Persisted(PersistedPhase value) => reached >= (int)value;
        var legacyFault = phase == PersistedPhase.LegacyActiveWithoutConfirmation && after;
        if (phase == PersistedPhase.LegacyActiveWithoutConfirmation) reached = (int)PersistedPhase.Trial;
        var partial = Path.Combine(fixture.Root, "staging", "launcher", next, Guid.NewGuid().ToString("N"));
        if (Persisted(PersistedPhase.Download) && !Persisted(PersistedPhase.Staging))
        {
            Directory.CreateDirectory(partial);
            File.WriteAllText(Path.Combine(partial, fixture.Update.ExecutableName), actor);
        }
        if (Persisted(PersistedPhase.Verification))
            Assert.True(await PortableLauncherUpdate.VerifyManifestSignatureAsync(fixture.Config, "{}", fixture.Sign("{}"), time.Token));

        LauncherUpdateSlot? candidate = null;
        using var nextClient = fixture.Client(null, time, next);
        if (Persisted(PersistedPhase.Staging) && !Persisted(PersistedPhase.Pending))
        {
            RuntimeStatePersistence.Boundary.Value = (_, edge) =>
            {
                if (edge == "replace") throw new IOException("Interrupted after verified staging before pending publication.");
            };
            try { await Assert.ThrowsAsync<IOException>(() => fixture.Update.StageAsync(fixture.Config, previous.Version, time.Token, nextClient)); }
            finally { RuntimeStatePersistence.Boundary.Value = null; }
        }
        if (Persisted(PersistedPhase.Pending))
        {
            await fixture.Update.StageAsync(fixture.Config, previous.Version, time.Token, nextClient);
            var staged = fixture.Update.ReadState();
            candidate = Assert.IsType<LauncherUpdateSlot>(staged.Pending);
            if (Persisted(PersistedPhase.Trial)) fixture.Update.Save(staged with { Trial = candidate });
            if (Persisted(PersistedPhase.HealthProof)) fixture.Update.WriteHealth(attempt, candidate);
            if (Persisted(PersistedPhase.WindowProof) && OperatingSystem.IsWindows()) fixture.Update.WriteWindowStarted(attempt, candidate);
            if (Persisted(PersistedPhase.Confirmation)) fixture.Update.ConfirmCandidate(candidate, attempt, Environment.ProcessId);
            if (legacyFault)
            {
                // Older code could leave a published active with no window or confirmation.
                fixture.Update.Save(staged with
                {
                    Active = candidate, AcceptedAttempt = attempt, Pending = null, Trial = null,
                    Previous = previous, PreviousAcceptedAttempt = previousAttempt
                });
            }
            else if (Persisted(PersistedPhase.ActivePublication))
            {
                if (phase == PersistedPhase.ActivePublication || phase == PersistedPhase.Commit && !after)
                {
                    RuntimeStatePersistence.Boundary.Value = (_, edge) =>
                    {
                        if (edge == "ack") throw new IOException("Interrupted after the durable replacement.");
                    };
                    try { Assert.Throws<IOException>(() => fixture.Update.Commit(candidate, attempt)); }
                    finally { RuntimeStatePersistence.Boundary.Value = null; }
                }
                else fixture.Update.Commit(candidate, attempt);
            }
            else if (Persisted(PersistedPhase.Confirmation))
            {
                RuntimeStatePersistence.Boundary.Value = (_, edge) =>
                {
                    if (edge == "replace") throw new IOException("Interrupted before the commit replacement.");
                };
                try { Assert.Throws<IOException>(() => fixture.Update.Commit(candidate, attempt)); }
                finally { RuntimeStatePersistence.Boundary.Value = null; }
            }
        }
        if (phase == PersistedPhase.SlotCleanup)
        {
            Directory.CreateDirectory(partial);
            File.WriteAllText(Path.Combine(partial, fixture.Update.ExecutableName), actor);
            if (after) fixture.Update.RecoverInterruptedDownloads();
            Assert.Equal(!after, Directory.Exists(partial));
        }
        var expected = Persisted(PersistedPhase.ActivePublication) ? candidate : previous;
        var restarted = new PortableLauncherUpdate(fixture.Root, fixture.PlatformId, "general");
        LauncherUpdateSlot? Select(LauncherUpdateState state) =>
            LauncherUpdateStartup.UseKnownSlot(restarted.ConfirmedSlots(state), (slot, token) =>
            {
                restarted.VerifySlotAsync(fixture.Config, slot, token).GetAwaiter().GetResult();
                return slot;
            });
        Assert.Equal(expected, Select(restarted.ReadState())); // Also works when recovery cannot write.
        Assert.True(restarted.TryLock(out var lease));
        using (lease)
        {
            var recovered = restarted.RecoverStartupState();
            Assert.Equal(expected, Select(recovered));
            Assert.Equal(expected, recovered.Active);
            Assert.Null(recovered.Trial);
            if (legacyFault || Persisted(PersistedPhase.Trial) && !Persisted(PersistedPhase.ActivePublication))
                Assert.Equal(candidate, Assert.Single(recovered.Failures!).Slot);
        }
    }

    internal sealed class Fixture : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public string Root { get; }
        public LauncherConfig Config { get; }
        public PortableLauncherUpdate Update { get; }

        public string PlatformId { get; }

        public Fixture(string platform = Platform, string? root = null)
        {
            Root = root is null ? Directory.CreateTempSubdirectory("self-update-").FullName : Directory.CreateDirectory(root).FullName;
            PlatformId = platform;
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
            Update = new PortableLauncherUpdate(Root, platform, "general");
        }

        public void WriteCandidateProof(LauncherUpdateSlot candidate, string attempt)
        {
            Update.WriteHealth(attempt, candidate);
            if (PlatformId == "windows-x64") Update.WriteWindowStarted(attempt, candidate);
        }

        public void ConfirmAndCommit(LauncherUpdateSlot candidate, string attempt)
        {
            Update.ConfirmCandidate(candidate, attempt, Environment.ProcessId);
            Update.Commit(candidate, attempt);
        }

        public HttpClient Client(string? failure, CancellationTokenSource cancel, string version = Version,
            byte[]? generalPayload = null, Stream? stalledPayload = null,
            Func<HttpRequestMessage, string, HttpResponseMessage?>? fileResponse = null,
            ECDsa? requestKey = null, string signingKeyId = "fixture", bool legacySignature = false)
        {
            var releasePath = $"/releases/ue-dt-launcher/prod/stable/{version}/{PlatformId}/";
            var entry = Update.ExecutableName;
            var developer = PlatformId == "windows-x64" ? "UeDtLauncher.Developer.exe" : "UeDtLauncher.Developer";
            const string descriptor = "launcher-build.json";
            var commit = new string('a', 40);
            var info = version + "+" + commit;
            var files = new Dictionary<string, byte[]>
            {
                [entry] = generalPayload ?? [1], [developer] = [2],
                [descriptor] = JsonSerializer.SerializeToUtf8Bytes(new LauncherPayloadBuild(version, commit, info, info), JsonFiles.Options)
            };
            var manifestFiles = files.Select(file => new ManifestFile
            {
                Path = file.Key, Size = file.Value.Length,
                Sha256 = failure == "manifest-sha" ? "invalid" : Convert.ToHexString(SHA256.HashData(file.Value))
            }).ToList();
            if (failure == "manifest-duplicate") manifestFiles.Add(manifestFiles[0]);
            var manifest = Json(new LauncherManifest
            {
                AppId = PortableLauncherUpdate.Project, Platform = PlatformId, Version = version, EntryPoint = entry,
                BaseUrl = Origin + releasePath + "files",
                Files = manifestFiles
            });
            var catalog = Json(new DistributionCatalog
            {
                SchemaVersion = 2, IssuedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O"),
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(failure == "catalog-expired" ? -1 : 1).ToString("O"),
                SelectionPolicy = failure == "catalog-policy" ? "unknown-policy" : CatalogRecommendation.ExplicitPolicy, Sequence = 2,
                Projects = failure == "empty-catalog" ? [] : [new DistributionProject
                {
                    ProjectId = PortableLauncherUpdate.Project,
                    Releases = [new DistributionRelease
                    {
                        Version = version, Environment = "prod", Channel = "stable", Platform = PlatformId,
                        IsLatest = failure != "no-recommendation",
                        AllowedClientProfiles = ["general"],
                        ManifestUrl = Origin + releasePath + (failure == "manifest-url" ? "unexpected.json" : "manifest.json"),
                        ManifestSignatureUrl = Origin + releasePath + "manifest.json.sig"
                    }]
                }]
            });
            var envelope = new DistributionEnvelope(Convert.ToBase64String(Encoding.UTF8.GetBytes(catalog)),
                Sign(failure == "catalog-signature" ? "wrong catalog" : catalog));
            var transport = new ResponseHttp(request =>
            {
                var path = request.RequestUri!.AbsolutePath;
                HttpResponseMessage Ok(HttpContent content) => new(HttpStatusCode.OK) { Content = content, RequestMessage = request };
                var responseEnvelope = envelope;
                const string challenge = "portable-update-fixture";
                if (requestKey is not null)
                {
                    if (path == "/api/v1/auth/challenge") return Ok(new StringContent(Json(new AuthChallenge(challenge))));
                    Assert.DoesNotContain(request.Headers, header => header.Key.StartsWith("If-", StringComparison.OrdinalIgnoreCase));
                    var range = request.Headers.Range?.ToString();
                    var proof = RequestSignatures.Parse(request.Headers.GetValues("Signature-Input").Single(),
                        request.Method.Method, RequestSignatures.Target(request.RequestUri), range is not null);
                    Assert.True(RequestSignatures.Verify(proof, request.Headers.GetValues(RequestSignatures.ChallengeHeader).Single(),
                        range, request.Headers.GetValues("Signature").Single(), requestKey.ExportSubjectPublicKeyInfoPem()));
                    if (path == "/api/v1/catalog")
                    {
                        var hash = ResumeCache.Digest(catalog);
                        var binding = Sign(Encoding.UTF8.GetString(RequestSignatures.BindingBytes(proof, hash)));
                        responseEnvelope = envelope with { RequestBinding = new(proof.KeyId, proof.Nonce, proof.Method, proof.TargetUri, hash, binding) };
                    }
                }
                if (path == "/api/v1/catalog") return failure == "catalog-denied"
                    ? throw new HttpRequestException("Fixture response", null, HttpStatusCode.Forbidden)
                    : Ok(new StringContent(Json(responseEnvelope)));
                if (path == releasePath + "manifest.json") return failure == "manifest-missing"
                    ? throw new HttpRequestException("Fixture response", null, HttpStatusCode.NotFound)
                    : Ok(new StringContent(manifest));
                if (path == releasePath + "manifest.json.sig")
                    return Ok(new StringContent(legacySignature
                        ? Convert.ToBase64String(_key.SignData(Encoding.UTF8.GetBytes(manifest), HashAlgorithmName.SHA256))
                        : Sign(failure == "manifest-signature" ? "wrong manifest" : manifest, signingKeyId)));
                var name = path[(path.LastIndexOf('/') + 1)..];
                if (fileResponse?.Invoke(request, name) is { } response) return response;
                if (failure == "download-error")
                    throw new HttpRequestException("Fixture response", null, HttpStatusCode.ServiceUnavailable);
                if (name == entry && stalledPayload is not null)
                    return Ok(new StreamContent(stalledPayload));
                if (name == entry && failure == "cancelled-download")
                {
                    cancel.Cancel();
                    cancel.Token.ThrowIfCancellationRequested();
                }
                return Ok(new ByteArrayContent(name == entry && failure == "file-hash" ? [7] : files[name]));
            });
            return new HttpClient(requestKey is null ? transport :
                new DeviceSignatureHandler(Config, transport, new(1, "portable-fixture", requestKey.ExportPkcs8PrivateKeyPem())));
        }

        internal string Sign(string value, string keyId = "fixture") => Json(new DetachedSignatureEnvelope
        {
            KeyId = keyId, Signature = Convert.ToBase64String(_key.SignData(Encoding.UTF8.GetBytes(value), HashAlgorithmName.SHA256))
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

    private sealed class ResponseHttp(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request));
    }

    private sealed class StalledHttp : HttpMessageHandler
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The fixture request must be cancelled.");
        }
    }
}
