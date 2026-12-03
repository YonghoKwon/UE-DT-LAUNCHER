using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using UeDtLauncher.Distribution;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class PublishPackageTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("uedt-publish-tests-").FullName;
    private readonly DistributionSettings settings;
    private readonly IntakeStore store;

    public PublishPackageTests()
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "store")).FullName;
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = Path.Combine(root, "signing.pem");
        File.WriteAllText(key, signer.ExportPkcs8PrivateKeyPem());
        settings = new() { Root = directory, SigningKeyPath = key, PolicyPath = Path.Combine(root, "policy.json"),
            ListenUrl = "http://127.0.0.1:0", PublicUrl = "http://127.0.0.1:19001",
            AuthenticationMode = "request-signature-v1", HttpUploads = new(true, MaxActivePerKey: 1) };
        store = new(settings);
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task DevelopmentCannotEnterTheGeneralTrackOrBeDownloadedWithTheGeneralGrant()
    {
        async Task<IntakeJob> Ingest(ReleaseSidecar release, params string[] binaries)
        {
            var folder = Directory.CreateDirectory(Path.Combine(store.Root, "incoming", release.Version)).FullName;
            var zip = Path.Combine(folder, "package.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                ZipFile(archive, "Windows/Demo.exe", "entry");
                foreach (var binary in binaries) ZipFile(archive, "Windows/Demo/Binaries/Win64/" + binary, "fixture");
            }
            release.ProjectId = "demo";
            release.EntryPoint = "Demo.exe";
            release.PayloadRoot = "Windows";
            await SidecarPackageValidator.GenerateAsync(zip, Path.Combine(folder, "release.json"), release);
            return await store.IngestAsync(folder);
        }

        var legacy = await Ingest(new() { Version = "legacy" }, "Demo.exe");
        Assert.Equal("failed", legacy.State);
        Assert.Contains("cannot use prod/stable", legacy.Message);
        var mixed = await Ingest(new() { Version = "mixed", Build = "shipping" }, "Demo-Win64-Shipping.exe", "Demo.exe");
        Assert.Equal("failed", mixed.State);
        Assert.Contains("both Shipping and Development", mixed.Message);
        var mislabelled = await Ingest(new() { Version = "mislabelled", Build = "shipping" }, "Demo.exe");
        Assert.Equal("failed", mislabelled.State);
        Assert.Contains("Declared build differs", mislabelled.Message);

        var shipping = new ReleaseSidecar { Version = "1.0.0", Build = "shipping" };
        var development = new ReleaseSidecar { Version = "2.0.0", Build = "development", Environment = "dev", Channel = "beta" };
        foreach (var release in new[] { shipping, development })
        {
            var job = await Ingest(release, release.Build == "shipping" ? "Demo-Win64-Shipping.exe" : "Demo.exe");
            Assert.Equal("pending", job.State);
            await new ApprovedPublisher(store).ApproveAsync(job.Id);
            new ReleasePromotions(store).Promote(new(release.ProjectId, release.Environment, release.Channel, release.Platform,
                release.Version), 0, "isolated validation");
        }

        using var generalKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var developerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keys = new DistributionDeviceKeys(store);
        keys.Add("regular", new(1, "regular-key", generalKey.ExportSubjectPublicKeyInfoPem()));
        keys.Add("developer", new(1, "developer-key", developerKey.ExportSubjectPublicKeyInfoPem()));
        var developer = Client("developer", false);
        developer.Grants.Add(new() { ProjectId = "demo", Environment = "dev", Channel = "beta" });
        await JsonFiles.WriteAsync(settings.PolicyPath, new AccessPolicy { Clients = [Client("regular", false), developer] });

        await using var application = DistributionHttp.CreateApplication(store);
        await application.StartAsync();
        using var client = ClientFor(application);

        async Task<string[]> Catalog(ECDsa key, string id)
        {
            using var response = await Send(client, key, id, HttpMethod.Get,
                "/api/v1/catalog?selectionPolicy=explicit-promotion-v1");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var envelope = JsonSerializer.Deserialize<DistributionEnvelope>(await response.Content.ReadAsStringAsync(), JsonFiles.Options)!;
            return JsonSerializer.Deserialize<DistributionCatalog>(Convert.FromBase64String(envelope.Payload), JsonFiles.Options)!
                .Projects.SelectMany(project => project.Releases).Select(release => release.Build ?? "").Order().ToArray();
        }

        Assert.Equal(["shipping"], await Catalog(generalKey, "regular-key"));
        Assert.Equal(["development", "shipping"], await Catalog(developerKey, "developer-key"));
        foreach (var file in new[] { "manifest.json", "files/Demo/Binaries/Win64/Demo.exe" })
        {
            var url = "/releases/" + development.ReleaseId + "/" + file;
            using var denied = await Send(client, generalKey, "regular-key", HttpMethod.Get, url);
            using var allowed = await Send(client, developerKey, "developer-key", HttpMethod.Get, url);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }
        await application.StopAsync();
    }

    [Fact]
    public async Task SignedHttpIngressRejectsInvalidRequestsAndResumesAfterServerRestart()
    {
        using var primary = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var reader = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var registration = new DistributionDeviceKeys(store);
        registration.Add("primary", new(1, "primary-key", primary.ExportSubjectPublicKeyInfoPem()));
        registration.Add("reader", new(1, "reader-key", reader.ExportSubjectPublicKeyInfoPem()));
        registration.Add("other", new(1, "other-key", other.ExportSubjectPublicKeyInfoPem()));
        await JsonFiles.WriteAsync(settings.PolicyPath, new AccessPolicy { Clients =
        [
            Client("primary", true), Client("reader", false), Client("other", true)
        ] });
        var id = Guid.NewGuid().ToString("N");
        var path = UploadProtocol.Prefix + id + "/";
        var bytes = new byte[UploadProtocol.ChunkBytes + 37];
        new Random(123).NextBytes(bytes);
        var sidecar = Metadata(bytes);
        var data = JsonSerializer.SerializeToUtf8Bytes(sidecar, JsonFiles.Options);
        var first = bytes[..UploadProtocol.ChunkBytes];
        var last = bytes[UploadProtocol.ChunkBytes..];
        await using (var application = DistributionHttp.CreateApplication(store))
        {
            await application.StartAsync();
            using var browser = ClientFor(application);
            using (var unsigned = await browser.PutAsync(path + "start", new ByteArrayContent(data)))
                Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, await Put(browser, reader, "reader-key", path + "start", data));
            var incomplete = System.Text.Json.Nodes.JsonNode.Parse(data)!.AsObject();
            incomplete.Remove("platform");
            Assert.Equal(HttpStatusCode.BadRequest, await Put(browser, primary, "primary-key", path + "start",
                JsonSerializer.SerializeToUtf8Bytes(incomplete, JsonFiles.Options)));
            Assert.Equal(HttpStatusCode.BadRequest, await Put(browser, primary, "primary-key", path + "start", data, UploadProtocol.Digest([1])));
            Assert.Equal(HttpStatusCode.Created, await Put(browser, primary, "primary-key", path + "start", data));
            Assert.Equal(HttpStatusCode.Conflict, await Put(browser, primary, "primary-key", path + "start", data));
            Assert.Equal(HttpStatusCode.TooManyRequests, await Put(browser, primary, "primary-key",
                UploadProtocol.Prefix + Guid.NewGuid().ToString("N") + "/start", data, retryBusy: false));
            Assert.Equal(HttpStatusCode.Conflict, await Put(browser, primary, "primary-key", path + "chunks/1", last));
            Assert.Equal(HttpStatusCode.Forbidden, await Put(browser, other, "other-key", path + "chunks/0", first));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Put(browser, primary, "primary-key", path + "chunks/0", bytes));
            Assert.Equal(HttpStatusCode.OK, await Put(browser, primary, "primary-key", path + "chunks/0", first));
            Assert.Equal(HttpStatusCode.Conflict, await Put(browser, primary, "primary-key", path + "complete", []));
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(settings.Root, "incoming")));
            await application.StopAsync();
        }
        await using (var application = DistributionHttp.CreateApplication(new IntakeStore(settings)))
        {
            await application.StartAsync();
            using var browser = ClientFor(application);
            using (var status = await Send(browser, primary, "primary-key", HttpMethod.Get, path + "status"))
            {
                Assert.Equal(HttpStatusCode.OK, status.StatusCode);
                var signed = JsonSerializer.Deserialize<SignedUploadStatus>(await status.Content.ReadAsStringAsync(), JsonFiles.Options)!;
                var receipt = JsonSerializer.Deserialize<UploadStatusReceipt>(signed.Payload, JsonFiles.Options)!;
                Assert.Equal(new UploadChunkRange(0, 0), Assert.Single(receipt.Received));
            }
            Assert.Equal(HttpStatusCode.OK, await Put(browser, primary, "primary-key", path + "chunks/0", first));
            Assert.Equal(HttpStatusCode.OK, await Put(browser, primary, "primary-key", path + "chunks/1", last));
            Assert.Equal(HttpStatusCode.Accepted, await Put(browser, primary, "primary-key", path + "complete", []));
            var final = Path.Combine(settings.Root, "incoming", "http-" + id, sidecar.PackageFile);
            for (var attempt = 0; attempt < 100 && !File.Exists(final); attempt++) await Task.Delay(100);
            Assert.Equal(bytes, await File.ReadAllBytesAsync(final));
            Assert.Equal(HttpStatusCode.Conflict, await Put(browser, primary, "primary-key", path + "start", data));
            await application.StopAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedAdmissionAndCredentialChangeBeforeHandoffDoNotLeaveIncomingData(bool expire)
    {
        // The interrupted directory reserves the configured maximum until recovery runs.
        settings.HttpUploads = settings.HttpUploads with { MaxSessionBytes = 1024 * 1024 };
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var registration = new DistributionDeviceKeys(store);
        var clock = new MutableClock();
        var start = clock.Now;
        registration.Add("primary", new(1, "primary-key", key.ExportSubjectPublicKeyInfoPem()), expire ? start.AddMinutes(1) : null);
        await JsonFiles.WriteAsync(settings.PolicyPath, new AccessPolicy { Clients = [Client("primary", true)] });
        var interrupted = 0;
        var hooks = new DistributionHttp.TestHooks
        {
            Clock = clock,
            UploadBoundary = phase =>
            {
                if (phase == "prepare-directory" && Interlocked.Increment(ref interrupted) == 1)
                    throw new IOException("Owned interruption before staging record.");
                if (phase == "before-handoff")
                {
                    if (expire) clock.Now = start.AddMinutes(2);
                    else registration.Revoke("primary-key");
                }
            }
        };
        await using var app = DistributionHttp.CreateApplicationCore(store, hooks);
        await app.StartAsync();
        using var browser = ClientFor(app);
        var bytes = new byte[] { 1, 2, 3 };
        var metadata = JsonSerializer.SerializeToUtf8Bytes(Metadata(bytes), JsonFiles.Options);
        var first = UploadProtocol.Prefix + Guid.NewGuid().ToString("N") + "/";
        var second = Guid.NewGuid().ToString("N");
        var path = UploadProtocol.Prefix + second + "/";
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await Put(browser, key, "primary-key", first + "start", metadata));
        Assert.Equal(HttpStatusCode.Created, await Put(browser, key, "primary-key", path + "start", metadata));
        Assert.Equal(HttpStatusCode.OK, await Put(browser, key, "primary-key", path + "chunks/0", bytes));
        Assert.Equal(HttpStatusCode.Accepted, await Put(browser, key, "primary-key", path + "complete", []));
        var receipt = Path.Combine(settings.Root, ".http-uploads", "receipts", second + ".json");
        var active = Path.Combine(settings.Root, ".http-uploads", "active", second);
        for (var attempt = 0; attempt < 100 && Directory.Exists(active); attempt++) await Task.Delay(100);
        Assert.False(Directory.Exists(active));
        Assert.Contains("\"state\": \"denied\"", await File.ReadAllTextAsync(receipt));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(settings.Root, "incoming")));
        clock.Now = start;
        using (var response = await Send(browser, key, "primary-key", HttpMethod.Get, path + "status"))
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var snapshot = store.Authority.ReadSnapshot();
        Assert.Equal(expire ? 1 : 0, store.Authority.ReadAudit(snapshot)
            .Count(entry => entry.Action == "credential-expired" && entry.Job == "primary-key"));
        await app.StopAsync();
    }

    [Fact]
    public async Task MalformedReservationIsKeptWithoutBreakingAnUnrelatedAdmission()
    {
        settings.HttpUploads = settings.HttpUploads with { MaxSessionBytes = 1024 * 1024 };
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        new DistributionDeviceKeys(store).Add("primary", new(1, "primary-key", key.ExportSubjectPublicKeyInfoPem()));
        await JsonFiles.WriteAsync(settings.PolicyPath, new AccessPolicy { Clients = [Client("primary", true)] });
        var area = Path.Combine(settings.Root, ".http-uploads");
        MaintenanceStorage.PrivateDirectory(area);
        var active = Path.Combine(area, "active");
        MaintenanceStorage.PrivateDirectory(active);
        var unknown = Path.Combine(active, Guid.NewGuid().ToString("N"));
        MaintenanceStorage.PrivateDirectory(unknown);
        await File.WriteAllTextAsync(Path.Combine(unknown, "session.json"), "{\"release\":null}");
        await using var app = DistributionHttp.CreateApplication(store);
        await app.StartAsync();
        using var browser = ClientFor(app);
        var path = UploadProtocol.Prefix + Guid.NewGuid().ToString("N") + "/start";
        var sidecar = JsonSerializer.SerializeToUtf8Bytes(Metadata([1, 2, 3]), JsonFiles.Options);
        Assert.Equal(HttpStatusCode.Created, await Put(browser, key, "primary-key", path, sidecar));
        Assert.Equal("{\"release\":null}", await File.ReadAllTextAsync(Path.Combine(unknown, "session.json")));
        await app.StopAsync();
    }

    [Fact]
    public async Task LowerLimitAtRestartDoesNotHideReceiptsOrStrandEarlierSessions()
    {
        settings.HttpUploads = settings.HttpUploads with { MaxSessionBytes = 1024, IdleHours = 1 };
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        new DistributionDeviceKeys(store).Add("primary", new(1, "primary-key", key.ExportSubjectPublicKeyInfoPem()));
        await JsonFiles.WriteAsync(settings.PolicyPath, new AccessPolicy { Clients = [Client("primary", true)] });
        var bytes = new byte[] { 1, 2, 3 };
        var data = JsonSerializer.SerializeToUtf8Bytes(Metadata(bytes), JsonFiles.Options);
        var submitted = Guid.NewGuid().ToString("N");
        var unfinished = Guid.NewGuid().ToString("N");
        var area = Path.Combine(settings.Root, ".http-uploads");
        string Url(string id, string operation) => UploadProtocol.Prefix + id + "/" + operation;
        await using (var original = DistributionHttp.CreateApplication(store))
        {
            await original.StartAsync();
            using var client = ClientFor(original);
            Assert.Equal(HttpStatusCode.Created, await Put(client, key, "primary-key", Url(submitted, "start"), data));
            Assert.Equal(HttpStatusCode.OK, await Put(client, key, "primary-key", Url(submitted, "chunks/0"), bytes));
            Assert.Equal(HttpStatusCode.Accepted, await Put(client, key, "primary-key", Url(submitted, "complete"), []));
            var active = Path.Combine(area, "active", submitted);
            for (var attempt = 0; attempt < 100 && Directory.Exists(active); attempt++) await Task.Delay(100);
            Assert.False(Directory.Exists(active));
            Assert.Equal(HttpStatusCode.Created, await Put(client, key, "primary-key", Url(unfinished, "start"), data));
            await original.StopAsync();
        }
        var record = Path.Combine(area, "active", unfinished, "session.json");
        var old = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(record))!.AsObject();
        old["updatedAt"] = DateTimeOffset.UtcNow.AddHours(-2).ToString("O");
        await JsonFiles.WriteAsync(record, old);
        settings.HttpUploads = settings.HttpUploads with { MaxSessionBytes = 2 };
        await using var restarted = DistributionHttp.CreateApplication(new IntakeStore(settings));
        await restarted.StartAsync();
        using var browser = ClientFor(restarted);
        using (var receipt = await Send(browser, key, "primary-key", HttpMethod.Get, Url(submitted, "status")))
        {
            Assert.Equal(HttpStatusCode.OK, receipt.StatusCode);
            var envelope = await receipt.Content.ReadAsStringAsync();
            var signed = JsonSerializer.Deserialize<SignedUploadStatus>(envelope, JsonFiles.Options)!;
            Assert.Equal("submitted", JsonSerializer.Deserialize<UploadStatusReceipt>(signed.Payload, JsonFiles.Options)!.State);
        }
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, await Put(browser, key, "primary-key", Url(Guid.NewGuid().ToString("N"), "start"), data));
        var activeDirectory = Path.GetDirectoryName(record)!;
        for (var attempt = 0; attempt < 100 && Directory.Exists(activeDirectory); attempt++) await Task.Delay(100);
        SignedUploadSessions.RequireNoActiveSessions(settings.Root);
        using (var expired = await Send(browser, key, "primary-key", HttpMethod.Get, Url(unfinished, "status")))
        {
            Assert.Equal(HttpStatusCode.OK, expired.StatusCode);
            var signed = JsonSerializer.Deserialize<SignedUploadStatus>(await expired.Content.ReadAsStringAsync(), JsonFiles.Options)!;
            Assert.Equal("expired", JsonSerializer.Deserialize<UploadStatusReceipt>(signed.Payload, JsonFiles.Options)!.State);
        }
        await restarted.StopAsync();
    }

    [Theory]
    [InlineData("rootless", "Windows")]
    [InlineData("wrapped", "Original")]
    public async Task PackageZipKeepsExactlyOneWrapperAndCanonicalizesSharedDirectories(string layout, string wrapper)
    {
        var source = Path.Combine(root, "input.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(source, ZipArchiveMode.Create))
        {
            var prefix = layout == "wrapped" ? "Original/" : "";
            ZipFile(zip, prefix + "game.exe", "game");
            zip.CreateEntry(prefix + "Engine/");
            zip.CreateEntry(prefix + "engine/");
            ZipFile(zip, prefix + "Engine/one.bin", "one");
            ZipFile(zip, prefix + "engine/two.bin", "two");
        }
        var release = Metadata([1]);
        var output = Path.Combine(root, "output.zip");
        var plan = await PublishPackageArchive.PrepareAsync(source, release, output);
        Assert.Equal(wrapper, plan.PayloadRoot);
        using var packed = System.IO.Compression.ZipFile.OpenRead(output);
        Assert.Contains(packed.Entries, item => item.FullName == wrapper + "/game.exe");
        Assert.Contains(packed.Entries, item => item.FullName == wrapper + "/Engine/one.bin");
        Assert.Contains(packed.Entries, item => item.FullName == wrapper + "/Engine/two.bin");
        Assert.DoesNotContain(packed.Entries, item => item.FullName.Contains("/engine/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ZipValidatorMergesOnlyDirectoryAliasesAndRejectsFilesAndAmbiguousRoots()
    {
        var source = Path.Combine(root, "input.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(source, ZipArchiveMode.Create))
        {
            ZipFile(zip, "game.exe", "game");
            zip.CreateEntry("Engine/");
            zip.CreateEntry("engine/");
            ZipFile(zip, "Engine/one.bin", "one");
            ZipFile(zip, "engine/two.bin", "two");
        }
        var release = Metadata(await File.ReadAllBytesAsync(source));
        await SidecarPackageValidator.ValidateAndExtractAsync(source, release, Path.Combine(root, "unpacked"));
        Assert.True(File.Exists(Path.Combine(root, "unpacked", "Engine", "two.bin")));

        using (var zip = System.IO.Compression.ZipFile.Open(source, ZipArchiveMode.Update)) ZipFile(zip, "engine/ONE.bin", "collision");
        release = Metadata(await File.ReadAllBytesAsync(source));
        await Assert.ThrowsAsync<InvalidDataException>(() => SidecarPackageValidator.ValidateArchiveAsync(source, release));

        var multiple = Path.Combine(root, "multiple.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(multiple, ZipArchiveMode.Create))
        {
            ZipFile(zip, "One/game.exe", "game");
            ZipFile(zip, "Two/game.exe", "game");
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => PublishPackageArchive.PrepareAsync(multiple, release, null));
    }

    [Fact]
    public async Task WindowsZipUsesSidecarEntrySpellingOnCaseSensitiveDisk()
    {
        var source = Path.Combine(root, "case.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(source, ZipArchiveMode.Create))
        {
            zip.CreateEntry("engine/");
            ZipFile(zip, "engine/Game.exe", "game");
        }
        var release = Metadata(await File.ReadAllBytesAsync(source));
        release.EntryPoint = "Engine/game.exe";
        var output = Path.Combine(root, "extracted");
        await SidecarPackageValidator.ValidateAndExtractAsync(source, release, output);
        var child = Assert.Single(Directory.EnumerateDirectories(output));
        Assert.Equal("Engine", Path.GetFileName(child));
        Assert.Equal("game.exe", Path.GetFileName(Assert.Single(Directory.EnumerateFiles(child))));
    }

    [Fact]
    public async Task SidecarRequiredPathDepthIsBoundedBeforeZipLookup()
    {
        var source = Path.Combine(root, "input.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(source, ZipArchiveMode.Create)) ZipFile(zip, "game.exe", "game");
        var release = Metadata(await File.ReadAllBytesAsync(source));
        release.EntryPoint = string.Join('/', Enumerable.Repeat("dir", 129)) + "/game.exe";
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => SidecarPackageValidator.ValidateArchiveAsync(source, release));
        Assert.Contains("depth", error.Message);
    }

    [Fact]
    public async Task FtpSuccessfulIntakeRemovesOriginalAndFailureRemainsRetentionEligible()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var good = await MakeDrop(inbox, "good", valid: true);
        var ok = await FtpIntake.SubmitAsync(store, good, default);
        Assert.Equal("pending", ok.State);
        Assert.True(ok.OriginalRemoved);
        Assert.False(Directory.Exists(good));
        Assert.False(Directory.Exists(store.Get(ok.JobId).Source));
        Assert.True(Directory.Exists(store.Get(ok.JobId).Snapshot));

        var bad = await MakeDrop(inbox, "bad", valid: false);
        var failed = await FtpIntake.SubmitAsync(store, bad, default);
        Assert.Equal("failed", failed.State);
        Assert.False(failed.OriginalRemoved);
        Assert.False(Directory.Exists(bad));
        Assert.Equal(store.Get(failed.JobId).Source, failed.PreservedAt);
        Assert.Contains(RetentionMaintenance.InspectCandidates(settings), candidate => candidate.JobId == failed.JobId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FtpPreservesOriginalWhenSnapshotDisappearsOrSourceInodeChanges(bool replaceOriginal)
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var source = await MakeDrop(inbox, "drop", valid: true);
        IntakeJob? observed = null;
        FtpIntake.Boundary.Value = (phase, job) =>
        {
            if (phase != "intake-completed") return;
            observed = job;
            if (replaceOriginal)
            {
                var original = Path.Combine(job.Source, "package.zip");
                var displaced = Path.Combine(root, "displaced.zip");
                File.Move(original, displaced);
                File.Copy(displaced, original);
            }
            else File.Delete(Path.Combine(job.Snapshot!, "package.zip"));
        };
        try { await Assert.ThrowsAsync<IntakeOperationException>(() => FtpIntake.SubmitAsync(store, source, default)); }
        finally { FtpIntake.Boundary.Value = null; }
        Assert.NotNull(observed);
        Assert.True(File.Exists(Path.Combine(observed!.Source, "package.zip")));
        Assert.True(File.Exists(Path.Combine(observed.Source, "release.json")));
        Assert.Throws<InvalidOperationException>(() => FtpIntake.RequireNoPending(settings.Root));
    }

    [Theory]
    [InlineData("delete-intent")]
    [InlineData("custody")]
    public async Task DurableFtpDeletionIntentFencesRejectionAndResumes(string boundary)
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var source = await MakeDrop(inbox, "drop", valid: true);
        IntakeJob? observed = null;
        FtpIntake.Boundary.Value = (phase, job) =>
        {
            if (phase != boundary) return;
            observed = job;
            throw new InvalidOperationException("Owned interruption at FTP deletion intent.");
        };
        try { await Assert.ThrowsAsync<InvalidOperationException>(() => FtpIntake.SubmitAsync(store, source, default)); }
        finally { FtpIntake.Boundary.Value = null; }
        Assert.NotNull(observed);
        Assert.Throws<IntakeOperationException>(() => store.Reject(observed!.Id));
        await FtpIntake.RecoverAsync(store, error => throw error, default);
        FtpIntake.RequireNoPending(settings.Root);
        Assert.False(Directory.Exists(observed!.Source));
    }

    [Fact]
    public async Task MissingFtpOriginalBeforeCustodyDoesNotCommitDeletionLedger()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var source = await MakeDrop(inbox, "drop", valid: true);
        string? quarantine = null;
        FtpIntake.Boundary.Value = (phase, job) =>
        {
            if (phase != "quarantined") return;
            quarantine = Path.Combine(settings.Root, ".ftp-intake", Path.GetFileName(job.Source)[4..] + ".delete");
            File.Move(Path.Combine(quarantine, "package.zip"), Path.Combine(root, "unexpectedly-moved.zip"));
        };
        try { await Assert.ThrowsAsync<IntakeOperationException>(() => FtpIntake.SubmitAsync(store, source, default)); }
        finally { FtpIntake.Boundary.Value = null; }
        Assert.NotNull(quarantine);
        Assert.True(File.Exists(Path.Combine(quarantine!, "release.json")));
        var snapshot = store.Authority.ReadSnapshot();
        Assert.DoesNotContain(store.Authority.ReadAudit(snapshot), entry => entry.Action == "ftp-source-deleted");
        Assert.Throws<InvalidOperationException>(() => FtpIntake.RequireNoPending(settings.Root));
    }

    [Fact]
    public async Task RestorePreservesTheStoredFtpJobIdForAccept()
    {
        await JsonFiles.WriteAsync(settings.PolicyPath, new AccessPolicy());
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var source = await MakeDrop(inbox, "drop", valid: true);
        var submission = await FtpIntake.SubmitAsync(store, source, default);
        var backup = Path.Combine(root, "backup");
        var restored = Path.Combine(root, "restored");
        _ = await DistributionBackup.CreateAsync(settings, backup);
        _ = await DistributionBackup.StageAsync(backup, restored, settings);
        _ = await DistributionBackup.ActivateAsync(restored, settings, true);
        var target = new DistributionSettings { Root = restored, SigningKeyPath = settings.SigningKeyPath, PublicUrl = settings.PublicUrl };
        Assert.Equal(0, await ReleaseAccept.RunAsync(target, submission.UploadId, null, true,
            new StringReader("y\n"), new StringWriter(), true));
        Assert.Equal("published", new IntakeStore(target).Get(submission.JobId).State);
    }

    [Fact]
    public async Task AcceptRequiresBothConfirmationsAndPromotesExactRevision()
    {
        var source = await MakeDrop(Path.Combine(settings.Root, "incoming"), "manual", valid: true);
        var job = await store.IngestAsync(source);
        const string release = "demo/prod/stable/1.0.0/windows-x64";
        var selection = new ReleaseSelection("demo", "prod", "stable", "windows-x64", "1.0.0");
        var output = new StringWriter();
        Assert.Equal(1, await ReleaseAccept.RunAsync(settings, "manual", "validated", false, new StringReader(""), output, true));
        Assert.Equal(1, await ReleaseAccept.RunAsync(settings, "manual", "validated", false, new StringReader("n\n"), output, true));
        Assert.Contains("버전: 1.0.0", output.ToString());
        Assert.Contains("파일: 1개", output.ToString());
        Assert.Equal("pending", store.Get(job.Id).State);
        Assert.Equal(0, new ReleasePromotions(store).Inspect(selection).Revision);
        var input = new StringReader($"y\npromote {release} 0\n");
        Assert.Equal(0, await ReleaseAccept.RunAsync(settings, "manual", "validated", false, input, output, true));
        Assert.Equal("published", store.Get(job.Id).State);
        Assert.Equal(1, new ReleasePromotions(store).Inspect(selection).Revision);
    }

    [Fact]
    public async Task GuidedFtpResumesByFolderAndIdWithoutDuplicatingPublicationOrPromotion()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var source = await MakeDrop(inbox, "guided", valid: true, build: "shipping", entryPoint: "Bin\\game.exe");
        var output = new StringWriter();
        const string release = "demo/prod/stable/1.0.0/windows-x64";
        var selection = new ReleaseSelection("demo", "prod", "stable", "windows-x64", "1.0.0");
        var promotions = new ReleasePromotions(store);

        Assert.Equal(1, await ReleaseAccept.RunFtpAsync(settings, source, null, "검증 완료", false,
            new StringReader(""), output, interactive: false));
        Assert.True(Directory.Exists(source));
        Assert.Empty(store.List());

        Assert.Equal(1, await Run());
        var job = Assert.Single(store.List());
        Assert.Equal("pending", job.State);
        Assert.False(Directory.Exists(source));
        Assert.Equal(1, await Run($"승인 {release}\n"));
        Assert.Equal("pending", store.Get(job.Id).State);
        Assert.Equal(1, await Run("y\n"));
        Assert.Equal("published", store.Get(job.Id).State);
        Assert.Equal(0, promotions.Inspect(selection).Revision);
        var id = Path.GetFileName(job.Source)[4..];
        Assert.Equal(0, await Run($"승격 {release}\n", id));
        var completedHead = store.Authority.ReadSnapshot().Head.HeadSha256;
        Assert.Equal(0, await Run());
        Assert.Equal(0, await Run(id: id));
        Assert.Equal(completedHead, store.Authority.ReadSnapshot().Head.HeadSha256);
        Assert.Single(promotions.Inspect(selection).History);
        Assert.Single(store.List());
        Assert.Contains("프로젝트: demo | 버전: 1.0.0 | 환경: prod | 채널: stable | 플랫폼: windows-x64", output.ToString());
        Assert.Contains("파일: 1개 | 펼친 크기: 7 B | ZIP:", output.ToString());
        Assert.Contains("빌드: Shipping", output.ToString());
        Assert.Contains("승격 대상", output.ToString());
        Assert.Contains($"'승격 {release}'", output.ToString());

        await MakeDrop(inbox, "guided", valid: true, version: "2.0.0");
        Assert.Equal(1, await Run());
        Assert.True(Directory.Exists(source));
        Assert.Single(store.List());

        Task<int> Run(string confirmations = "", string? id = null) => ReleaseAccept.RunFtpAsync(
            settings, id is null ? source : null, id, "검증 완료", false,
            new StringReader(confirmations), output, interactive: true);
    }

    [Fact]
    public async Task GuidedFtpPreparedReservationKeepsExactTargetAcrossConcurrentDrops()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var interrupted = await MakeDrop(inbox, "interrupted", valid: true);
        var other = await MakeDrop(inbox, "other", valid: false, version: "2.0.0");
        string? id = null;
        await Assert.ThrowsAsync<OperationCanceledException>(() => FtpIntake.SubmitOrResumeAsync(store, interrupted, reserved =>
        {
            id = reserved;
            throw new OperationCanceledException();
        }, default));
        Assert.True(Directory.Exists(interrupted));
        Assert.NotNull(id);
        var results = await Task.WhenAll(
            FtpIntake.ResumeAsync(store, id, default),
            FtpIntake.SubmitOrResumeAsync(store, other, _ => { }, default));
        Assert.Equal("pending", results[0].State);
        Assert.Equal(id, results[0].UploadId);
        Assert.Equal("failed", results[1].State);
        Assert.NotEqual(results[0].JobId, results[1].JobId);
        Assert.True(Directory.Exists(results[1].PreservedAt));
        Assert.Equal(2, store.List().Count);
        Assert.Equal(results[0].JobId, (await FtpIntake.SubmitOrResumeAsync(store, interrupted, _ => { }, default)).JobId);
    }

    [Fact]
    public async Task GuidedFtpStaleConfirmationPreservesTheCompetingRecommendation()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var source = await MakeDrop(inbox, "guided", valid: true);
        var other = await MakeDrop(Path.Combine(settings.Root, "incoming"), "other", valid: true, version: "2.0.0");
        var otherPublished = await new ApprovedPublisher(store).ApproveAsync((await store.IngestAsync(other)).Id);
        var promotions = new ReleasePromotions(store);
        using var input = new PromotionRaceReader(() =>
            promotions.Promote(new("demo", "prod", "stable", "windows-x64", "2.0.0"), 0, "other operator"));
        Assert.Equal(1, await ReleaseAccept.RunFtpAsync(settings, source, null, "검증 완료", false,
            input, new StringWriter(), interactive: true));
        var view = promotions.Inspect(new("demo", "prod", "stable", "windows-x64", "1.0.0"));
        Assert.Equal(otherPublished.ReleaseId, view.RecommendedRelease);
        Assert.Single(view.History);
        Assert.All(store.List(), job => Assert.Equal("published", job.State));
    }

    [Fact]
    public async Task GuidedFtpResumesAnInterruptedPublicationWithNewConfirmation()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var source = await MakeDrop(inbox, "guided", valid: true);
        var signingKey = await File.ReadAllTextAsync(settings.SigningKeyPath);
        File.Delete(settings.SigningKeyPath);
        const string release = "demo/prod/stable/1.0.0/windows-x64";
        Assert.Equal(1, await Run("y\n"));
        var job = Assert.Single(store.List());
        Assert.Equal("publishing", job.State);
        Assert.False(Directory.Exists(source));
        await File.WriteAllTextAsync(settings.SigningKeyPath, signingKey);
        Assert.Equal(1, await Run(""));
        Assert.Equal("publishing", store.Get(job.Id).State);
        Assert.Equal(0, await Run("y\n"));
        Assert.Equal("published", Assert.Single(store.List()).State);
        Assert.Equal(release, Assert.Single(new ApprovedPublisher(store).List()).ReleaseId);

        Task<int> Run(string confirmations) => ReleaseAccept.RunFtpAsync(settings, source, null, null,
            noPromote: true, new StringReader(confirmations), new StringWriter(), interactive: true);
    }

    [Fact]
    public async Task FtpNameReservationIsSharedByBothIntakeModes()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var source = await MakeDrop(inbox, "shared", valid: true);
        const string first = "demo/prod/stable/1.0.0/windows-x64";
        Assert.Equal(0, await ReleaseAccept.RunFtpAsync(settings, source, null, null, true,
            new StringReader("y\n"), new StringWriter(), true));
        var original = Assert.Single(store.List());
        await MakeDrop(inbox, "shared", valid: true, version: "2.0.0");
        await Assert.ThrowsAsync<IntakeOperationException>(() => FtpIntake.SubmitAsync(store, source, default));
        var output = new StringWriter();
        Assert.Equal(1, await ReleaseAccept.RunFtpAsync(settings, source, null, "fixture", false,
            new StringReader($"승격 {first}\n"), output, true));
        Assert.DoesNotContain("승격 대상", output.ToString());
        Assert.True(Directory.Exists(source));
        Assert.Equal(original.Id, Assert.Single(store.List()).Id);
        Assert.Empty(new ReleasePromotions(store).Snapshot().Events);

        var other = await MakeDrop(inbox, "legacy-first", valid: true, version: "3.0.0");
        var intake = await FtpIntake.SubmitAsync(store, other, default);
        Assert.Equal(0, await ReleaseAccept.RunFtpAsync(settings, other, null, null, true,
            new StringReader("y\n"), new StringWriter(), true));
        Assert.Equal("published", store.Get(intake.JobId).State);
    }

    [Fact]
    public async Task AmbiguousUploadIdDisplaysAllSourcesAndRequiresAnExactSelection()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var ftp = await FtpIntake.SubmitAsync(store, await MakeDrop(inbox, "drop", valid: true), default);
        var incoming = Path.Combine(store.Root, "incoming");
        var manual = await store.IngestAsync(await MakeDrop(incoming, ftp.UploadId, valid: true, version: "2.0.0"));
        var http = await store.IngestAsync(await MakeDrop(incoming, "http-" + ftp.UploadId, valid: true, version: "3.0.0"));
        var output = new StringWriter();
        var head = store.Authority.ReadSnapshot().Head.HeadSha256;
        Assert.Equal(1, await ReleaseAccept.RunAsync(settings, ftp.UploadId, null, true, new StringReader(""), output, true));
        Assert.Contains($"FTP | ftp-{ftp.UploadId} | {ftp.JobId} | --ftp-upload-id", output.ToString());
        Assert.Contains($"HTTP | http-{ftp.UploadId} | {http.Id} | --incoming-name", output.ToString());
        Assert.Contains($"수동 | {ftp.UploadId} | {manual.Id} | --incoming-name", output.ToString());
        Assert.Equal(head, store.Authority.ReadSnapshot().Head.HeadSha256);
        Assert.Equal(0, await ReleaseAccept.RunAsync(settings, ftp.UploadId, null, true,
            new StringReader("y\n"), new StringWriter(), true, exactIncoming: true));
        Assert.Equal("published", store.Get(manual.Id).State);
        Assert.Equal("pending", store.Get(http.Id).State);
        Assert.Equal("pending", store.Get(ftp.JobId).State);
    }

    [Fact]
    public async Task FtpSelectorRequiresEvidenceBeyondTheIncomingPrefix()
    {
        var id = Guid.NewGuid().ToString("N");
        var manualSource = await MakeDrop(Path.Combine(store.Root, "incoming"), "ftp-" + id, valid: true);
        var manual = await store.IngestAsync(manualSource);
        var output = new StringWriter();
        Assert.Equal(1, await ReleaseAccept.RunFtpAsync(settings, null, id, null, true,
            new StringReader("y\n"), output, true));
        Assert.DoesNotContain("게시 대상", output.ToString());
        Assert.Equal("pending", store.Get(manual.Id).State);
    }

    [Fact]
    public async Task FtpRetryUsesDurableOriginalEvidenceBeforeApprovalAndPromotion()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var source = await MakeDrop(inbox, "space-retry", valid: true);
        var failed = await FtpIntake.SubmitAsync(new IntakeStore(settings, _ => 0), source, default);
        Assert.Equal("failed", failed.State);
        Assert.True(Directory.Exists(failed.PreservedAt));
        FtpIntake.RequireNoPending(store.Root);
        var evidence = Path.Combine(store.Root, ".ftp-intake", failed.UploadId + ".retry");
        Assert.True(File.Exists(evidence));
        Assert.False(File.Exists(Path.ChangeExtension(evidence, ".json")));
        await JsonFiles.WriteAsync(settings.PolicyPath, new AccessPolicy());
        var backup = await DistributionBackup.CreateAsync(settings, Path.Combine(root, "retry-backup"));
        Assert.Contains(backup.Files, file => file.Path == $"incoming/ftp-{failed.UploadId}/package.zip");
        Assert.DoesNotContain(backup.Files, file => file.Path.EndsWith(".retry", StringComparison.Ordinal));
        var reopened = new IntakeStore(settings);
        reopened.Retry(failed.JobId);
        const string release = "demo/prod/stable/1.0.0/windows-x64";
        Assert.Equal(0, await ReleaseAccept.RunFtpAsync(settings, null, failed.UploadId, "fixture", false,
            new StringReader($"y\n승격 {release}\n"), new StringWriter(), true));
        Assert.False(Directory.Exists(failed.PreservedAt));
        Assert.Equal("published", reopened.Get(failed.JobId).State);
        Assert.Equal(release, Assert.Single(new ReleasePromotions(reopened).Snapshot().Events).ReleaseId);
        Assert.False(File.Exists(evidence));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidPublishedManifestBlocksPromotionPreview(bool copyOtherSignature)
    {
        var (ftpId, first, second) = await PublishManifestFixturesAsync();
        File.Copy(Path.Combine(second.Directory, "manifest.json"), Path.Combine(first.Directory, "manifest.json"), true);
        if (copyOtherSignature)
            File.Copy(Path.Combine(second.Directory, "manifest.json.sig"), Path.Combine(first.Directory, "manifest.json.sig"), true);
        var output = new StringWriter();
        Assert.Equal(1, await ReleaseAccept.RunFtpAsync(settings, null, ftpId, "fixture", false,
            new StringReader($"승격 {first.ReleaseId}\n"), output, true));
        Assert.DoesNotContain("승격 대상", output.ToString());
        Assert.Empty(new ReleasePromotions(store).Snapshot().Events);
    }

    [Fact]
    public async Task PromotionRejectsASignedManifestChangedWhileConfirmationIsOpen()
    {
        var (ftpId, first, _) = await PublishManifestFixturesAsync();
        var path = Path.Combine(first.Directory, "manifest.json");
        var manifest = await JsonFiles.ReadAsync<LauncherManifest>(path);
        manifest.Files[0].Size++;
        using var input = new CallbackReader($"승격 {first.ReleaseId}\n", () =>
        {
            var changed = JsonSerializer.Serialize(manifest, JsonFiles.Options);
            File.WriteAllText(path, changed);
            File.WriteAllText(path + ".sig", new ApprovedPublisher(store).Sign(changed));
        });
        var output = new StringWriter();
        Assert.Equal(1, await ReleaseAccept.RunFtpAsync(settings, null, ftpId, "fixture", false, input, output, true));
        Assert.Contains("승격 대상", output.ToString());
        Assert.DoesNotContain("승격 완료", output.ToString());
        Assert.Empty(new ReleasePromotions(store).Snapshot().Events);
    }

    private async Task<(string FtpId, PublishedRelease First, PublishedRelease Second)> PublishManifestFixturesAsync()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var ftp = await FtpIntake.SubmitAsync(store, await MakeDrop(inbox, "drop", valid: true), default);
        var other = await store.IngestAsync(await MakeDrop(Path.Combine(store.Root, "incoming"), "other", valid: true, version: "2.0.0"));
        var publisher = new ApprovedPublisher(store);
        return (ftp.UploadId, await publisher.ApproveAsync(ftp.JobId), await publisher.ApproveAsync(other.Id));
    }

    private sealed class CallbackReader(string input, Action beforeRead) : StringReader(input)
    {
        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            beforeRead();
            return base.ReadLineAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task FtpCleanupFailureShowsExactJobAndCustodyLocationWithoutOfferingApproval()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var source = await MakeDrop(inbox, "cleanup", valid: true);
        var output = new StringWriter();
        IntakeJob? observed = null;
        string? quarantine = null;
        var displaced = Path.Combine(root, "displaced.zip");
        FtpIntake.Boundary.Value = (phase, job) =>
        {
            if (phase != "quarantined") return;
            observed = job;
            quarantine = Path.Combine(settings.Root, ".ftp-intake", Path.GetFileName(job.Source)[4..] + ".delete");
            File.Move(Path.Combine(quarantine, "package.zip"), displaced);
        };
        try
        {
            Assert.Equal(1, await ReleaseAccept.RunFtpAsync(settings, source, null, null, true,
                new StringReader(""), output, true));
        }
        finally { FtpIntake.Boundary.Value = null; }
        Assert.NotNull(observed);
        Assert.NotNull(quarantine);
        Assert.Contains($"작업 ID: {observed.Id}", output.ToString());
        Assert.Contains(quarantine, output.ToString());
        Assert.Contains("콘솔 2번", output.ToString());
        Assert.DoesNotContain("게시 대상", output.ToString());
        Assert.True(File.Exists(displaced));
        Assert.True(File.Exists(Path.Combine(quarantine, "release.json")));
        Assert.Equal("pending", store.Get(observed.Id).State);
    }

    private sealed class PromotionRaceReader(Action beforePromotion) : StringReader(
        "y\n승격 demo/prod/stable/1.0.0/windows-x64\n")
    {
        private int reads;

        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            if (++reads == 2) beforePromotion();
            return base.ReadLineAsync(cancellationToken);
        }
    }

    [Fact]
    public async Task BulkUploadPolicyRequiresMatchingPreviewAndPreservesReadGrants()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var registration = new DistributionDeviceKeys(store);
        registration.Add("primary", new(1, "primary-key", key.ExportSubjectPublicKeyInfoPem()));
        await JsonFiles.WriteAsync(settings.PolicyPath, new AccessPolicy { Clients = [Client("primary", false)] });
        var preview = JsonSerializer.SerializeToElement(await ClientEnrollment.UploadGrantsAsync(settings, "grant", ["primary"], true, null), JsonFiles.Options);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ClientEnrollment.UploadGrantsAsync(settings, "grant", ["primary"], false, "stale"));
        await ClientEnrollment.UploadGrantsAsync(settings, "grant", ["primary"], false, preview.GetProperty("fingerprint").GetString());
        var granted = await JsonFiles.ReadAsync<AccessPolicy>(settings.PolicyPath);
        Assert.Single(granted.Clients[0].Grants);
        Assert.Equal("upload:demo:prod:stable", Assert.Single(granted.Clients[0].UploadGrants!));
        preview = JsonSerializer.SerializeToElement(await ClientEnrollment.UploadGrantsAsync(settings, "revoke", ["primary"], true, null), JsonFiles.Options);
        await ClientEnrollment.UploadGrantsAsync(settings, "revoke", ["primary"], false, preview.GetProperty("fingerprint").GetString());
        var revoked = await JsonFiles.ReadAsync<AccessPolicy>(settings.PolicyPath);
        Assert.Single(revoked.Clients[0].Grants);
        Assert.Null(revoked.Clients[0].UploadGrants);
    }

    [Fact]
    public void UploadEligibilityDoesNotTreatUnlatchedExpiredKeyAsActive()
    {
        var now = DateTimeOffset.UtcNow;
        var key = new RegisteredDeviceKey("key", "id", "public", false, now.AddMinutes(-1).ToString("O"));
        Assert.False(DistributionDeviceKeys.IsActive(key, now));
        Assert.True(DistributionDeviceKeys.IsActive(key with { ExpiresAtUtc = now.AddMinutes(1).ToString("O") }, now));
    }

    private static ClientAccess Client(string id, bool upload) => new()
    {
        Id = id, Addresses = ["127.0.0.1/32"],
        Grants = [new() { ProjectId = "demo", Environment = "prod", Channel = "stable" }],
        UploadGrants = upload ? ["upload:demo:prod:stable"] : null
    };

    private sealed class MutableClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static HttpClient ClientFor(WebApplication app) => new(new HttpClientHandler { AllowAutoRedirect = false })
        { BaseAddress = new Uri(app.Urls.Single()) };

    private async Task<HttpStatusCode> Put(HttpClient browser, ECDsa key, string keyId, string path, byte[] data,
        string? digest = null, bool retryBusy = true)
    {
        using var response = await Send(browser, key, keyId, HttpMethod.Put, path, data, digest, retryBusy);
        return response.StatusCode;
    }

    private async Task<HttpResponseMessage> Send(HttpClient browser, ECDsa key, string keyId, HttpMethod method, string path,
        byte[]? data = null, string? digest = null, bool retryBusy = true)
    {
        for (var attempt = 0; ; attempt++)
        {
            var response = await SendOnce(browser, key, keyId, method, path, data, digest);
            if (response.StatusCode != HttpStatusCode.TooManyRequests || !retryBusy || attempt == 4) return response;
            response.Dispose();
            await Task.Delay(250);
        }
    }

    private async Task<HttpResponseMessage> SendOnce(HttpClient browser, ECDsa key, string keyId, HttpMethod method, string path,
        byte[]? data = null, string? digest = null)
    {
        var raw = await browser.GetStringAsync("/api/v1/auth/challenge?keyId=" + keyId);
        var challenge = JsonSerializer.Deserialize<AuthChallenge>(raw, JsonFiles.Options)!.Challenge;
        using var request = new HttpRequestMessage(method, path);
        var proof = new RequestSignatureContext(keyId, RequestSignatures.NewNonce(), method.Method, settings.PublicUrl + path);
        if (data is not null)
        {
            digest ??= UploadProtocol.Digest(data);
            request.Content = new ByteArrayContent(data);
            request.Content.Headers.ContentLength = data.Length;
            request.Content.Headers.TryAddWithoutValidation("Content-Digest", digest);
        }
        var signingKey = key.ExportPkcs8PrivateKeyPem();
        var signed = path.StartsWith(UploadProtocol.Prefix, StringComparison.Ordinal)
            ? RequestSignatures.SignUpload(proof, challenge, data?.Length, digest, signingKey)
            : RequestSignatures.Sign(proof, challenge, null, signingKey);
        request.Headers.Add(RequestSignatures.ChallengeHeader, challenge);
        request.Headers.Add("Signature-Input", signed.Input);
        request.Headers.Add("Signature", signed.Signature);
        return await browser.SendAsync(request);
    }

    private static ReleaseSidecar Metadata(byte[] bytes) => new()
    {
        ProjectId = "demo", Version = "1.0.0", EntryPoint = "game.exe", PackageFile = "package.zip",
        PackageSize = bytes.Length, PackageSha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()
    };

    private static async Task<string> MakeDrop(string inbox, string name, bool valid, string version = "1.0.0",
        string? build = null, string entryPoint = "game.exe")
    {
        var path = Directory.CreateDirectory(Path.Combine(inbox, name)).FullName;
        var zip = Path.Combine(path, "package.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, ZipArchiveMode.Create))
            ZipFile(archive, valid ? entryPoint.Replace('\\', '/') : "missing.exe", "fixture");
        var metadata = Metadata(await File.ReadAllBytesAsync(zip));
        metadata.Version = version;
        metadata.Build = build;
        metadata.EntryPoint = entryPoint;
        await JsonFiles.WriteAsync(Path.Combine(path, "release.json"), metadata);
        return path;
    }

    private static void ZipFile(ZipArchive archive, string name, string body)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(body);
    }
}
