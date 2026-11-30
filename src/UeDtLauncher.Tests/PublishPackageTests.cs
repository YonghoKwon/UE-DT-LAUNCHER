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
                UploadProtocol.Prefix + Guid.NewGuid().ToString("N") + "/start", data));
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

    [Fact]
    public async Task InterruptedAdmissionAndRevocationBeforeHandoffDoNotLeaveIncomingData()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var registration = new DistributionDeviceKeys(store);
        registration.Add("primary", new(1, "primary-key", key.ExportSubjectPublicKeyInfoPem()));
        await JsonFiles.WriteAsync(settings.PolicyPath, new AccessPolicy { Clients = [Client("primary", true)] });
        var interrupted = 0;
        var hooks = new DistributionHttp.TestHooks
        {
            UploadBoundary = phase =>
            {
                if (phase == "prepare-directory" && Interlocked.Increment(ref interrupted) == 1)
                    throw new IOException("Owned interruption before staging record.");
                if (phase == "before-handoff") registration.Revoke("primary-key");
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
        for (var attempt = 0; attempt < 100 && !File.Exists(receipt); attempt++) await Task.Delay(100);
        Assert.Contains("\"state\": \"denied\"", await File.ReadAllTextAsync(receipt));
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(settings.Root, "incoming")));
        await app.StopAsync();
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

    [Fact]
    public async Task DurableFtpDeletionIntentFencesRejectionAndResumes()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(settings.Root, FtpIntake.Inbox)).FullName;
        var source = await MakeDrop(inbox, "drop", valid: true);
        IntakeJob? observed = null;
        FtpIntake.Boundary.Value = (phase, job) =>
        {
            if (phase != "delete-intent") return;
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
        const string release = "demo/prod/stable/1.0.0/windows-x64";
        Assert.Equal(0, await ReleaseAccept.RunAsync(target, submission.UploadId, null, true,
            new StringReader($"approve {release}\n"), new StringWriter(), true));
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
        Assert.Equal("pending", store.Get(job.Id).State);
        Assert.Equal(0, new ReleasePromotions(store).Inspect(selection).Revision);
        var input = new StringReader($"approve {release}\npromote {release} 0\n");
        Assert.Equal(0, await ReleaseAccept.RunAsync(settings, "manual", "validated", false, input, output, true));
        Assert.Equal("published", store.Get(job.Id).State);
        Assert.Equal(1, new ReleasePromotions(store).Inspect(selection).Revision);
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

    private static HttpClient ClientFor(WebApplication app) => new(new HttpClientHandler { AllowAutoRedirect = false })
        { BaseAddress = new Uri(app.Urls.Single()) };

    private async Task<HttpStatusCode> Put(HttpClient browser, ECDsa key, string keyId, string path, byte[] data, string? digest = null)
    {
        using var response = await Send(browser, key, keyId, HttpMethod.Put, path, data, digest);
        return response.StatusCode;
    }

    private async Task<HttpResponseMessage> Send(HttpClient browser, ECDsa key, string keyId, HttpMethod method, string path,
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
        var signed = RequestSignatures.SignUpload(proof, challenge, data?.Length, digest, key.ExportPkcs8PrivateKeyPem());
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

    private static async Task<string> MakeDrop(string inbox, string name, bool valid)
    {
        var path = Directory.CreateDirectory(Path.Combine(inbox, name)).FullName;
        var zip = Path.Combine(path, "package.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, ZipArchiveMode.Create))
            ZipFile(archive, valid ? "game.exe" : "missing.exe", "fixture");
        await JsonFiles.WriteAsync(Path.Combine(path, "release.json"), Metadata(await File.ReadAllBytesAsync(zip)));
        return path;
    }

    private static void ZipFile(ZipArchive archive, string name, string body)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(body);
    }
}
