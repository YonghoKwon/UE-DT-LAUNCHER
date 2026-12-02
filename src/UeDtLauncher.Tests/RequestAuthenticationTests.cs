using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using UeDtLauncher.Distribution;
using UeDtLauncher.Distribution.Authority;
using Xunit;
using Xunit.Abstractions;

namespace UeDtLauncher.Tests;

public sealed class RequestAuthenticationTests(ITestOutputHelper output)
{
    [Fact]
    public async Task ManagedClientAddressAndRevocationApplyToRealConnections()
    {
        // Linux routes the entire 127/8 loopback block without modifying the host network.
        if (!OperatingSystem.IsLinux()) return;
        await using var fixture = await Fixture.CreateAsync(settings => settings.HttpUploads = new(Enabled: true));
        using var secondKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        new DistributionDeviceKeys(fixture.Store).Add("pc-b", new(1, "pc-b-key", secondKey.ExportSubjectPublicKeyInfoPem()));
        var policy = new AccessPolicy { Clients = [Policy("pc"), Policy("pc-b")] };
        await JsonFiles.WriteAsync(fixture.Store.Settings.PolicyPath, policy);
        using var oldSource = WithSource(fixture.Http.BaseAddress!, "127.0.0.1");
        using var newSource = WithSource(fixture.Http.BaseAddress!, "127.0.0.2");

        Assert.Equal(HttpStatusCode.OK, await Catalog(oldSource, "pc-key"));
        Assert.Equal(HttpStatusCode.Forbidden, await Catalog(newSource, "pc-key"));
        await Assert.ThrowsAsync<IOException>(() => ClientEnrollment.ChangeClientAsync(fixture.Store.Settings,
            "set-address", "pc", "127.0.0.2/32", false, beforePolicyReplace: () => throw new IOException("before rename")));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await Catalog(oldSource, "pc-key"));
        await Assert.ThrowsAsync<IOException>(() => ClientEnrollment.ChangeClientAsync(fixture.Store.Settings,
            "set-address", "pc", "127.0.0.2/32", false, afterPolicyReplace: () => throw new IOException("after rename")));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await Catalog(newSource, "pc-key"));
        Assert.Equal(HttpStatusCode.OK, await Catalog(oldSource, "pc-b-key", secondKey.ExportPkcs8PrivateKeyPem()));
        await ClientEnrollment.ChangeClientAsync(fixture.Store.Settings, "set-address", "pc", "127.0.0.2/32", dryRun: false);
        Assert.Equal(HttpStatusCode.Forbidden, await Catalog(oldSource, "pc-key"));
        Assert.Equal(HttpStatusCode.OK, await Catalog(newSource, "pc-key"));
        Assert.True((await ClientEnrollment.ListClientsAsync(fixture.Store.Settings)).Single(row => row.ClientId == "pc").HasUploadPermission);
        Assert.Equal(HttpStatusCode.Created, await StartUpload());

        await ClientEnrollment.ChangeClientAsync(fixture.Store.Settings, "revoke", "pc", null, dryRun: false);
        Assert.Equal(HttpStatusCode.Unauthorized, await Catalog(newSource, "pc-key"));
        Assert.Equal(HttpStatusCode.Unauthorized, await StartUpload());
        Assert.Equal(HttpStatusCode.OK, await Catalog(oldSource, "pc-b-key", secondKey.ExportPkcs8PrivateKeyPem()));
        Assert.False((await ClientEnrollment.ListClientsAsync(fixture.Store.Settings)).Single(row => row.ClientId == "pc").HasUploadPermission);
        Assert.Single(fixture.Store.Authority.ReadAudit(fixture.Store.Authority.ReadSnapshot()), row => row.Action == "client-address-changed");
        output.WriteLine("G1 real source IPs: old 403, new 200. G2 revoked 401, other PC 200.");

        static ClientAccess Policy(string id) => new() { Id = id, Addresses = ["127.0.0.1"],
            Grants = [new ReleaseGrant { ProjectId = "demo", Environment = "prod", Channel = "stable" }],
            UploadGrants = ["upload:demo:prod:stable"] };

        async Task<HttpStatusCode> Catalog(HttpClient http, string keyId, string? privatePem = null)
        {
            var proof = fixture.Proof("/api/v1/catalog") with { KeyId = keyId };
            using var message = fixture.Message(proof, await fixture.Challenge(keyId), privatePem: privatePem);
            using var response = await http.SendAsync(message);
            return response.StatusCode;
        }

        async Task<HttpStatusCode> StartUpload()
        {
            var path = $"/releases/_uploads/{Guid.NewGuid():N}/start";
            var data = SidecarPackageValidator.SerializeForGeneration(new ReleaseSidecar
            {
                ProjectId = "demo", Version = "2.0.0", EntryPoint = "game.exe", PackageFile = "fixture.zip",
                PackageSize = 10, PackageSha256 = new string('0', 64)
            });
            var digest = UploadProtocol.Digest(data);
            var proof = fixture.Proof(path) with { Method = "PUT" };
            var challenge = await fixture.Challenge();
            var signed = RequestSignatures.SignUpload(proof, challenge, data.Length, digest, fixture.Private);
            using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = new ByteArrayContent(data) };
            request.Content.Headers.ContentLength = data.Length;
            request.Content.Headers.TryAddWithoutValidation("Content-Digest", digest);
            request.Headers.Add(RequestSignatures.ChallengeHeader, challenge);
            request.Headers.Add("Signature-Input", signed.Input);
            request.Headers.Add("Signature", signed.Signature);
            using var response = await newSource.SendAsync(request);
            return response.StatusCode;
        }
    }

    [Fact]
    public async Task RegisteredPcConsoleChangesOnlyTargetSignedCatalogManifestAndRange()
    {
        if (!OperatingSystem.IsLinux()) return; // The isolated Linux runner provides both loopback source addresses.
        await using var fixture = await Fixture.CreateAsync(settings => settings.HttpUploads = new(Enabled: true));
        using var secondKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var secondPrivate = secondKey.ExportPkcs8PrivateKeyPem();
        new DistributionDeviceKeys(fixture.Store).Add("pc-b", new(1, "pc-b-key", secondKey.ExportSubjectPublicKeyInfoPem()));
        var stable = await Publish("prod", "stable", "2.0.0");
        var beta = await Publish("dev", "beta", "2.1.0");
        var publicGrants = new[] { Grant("prod", "stable"), Grant("dev", "beta") };
        await JsonFiles.WriteAsync(fixture.Store.Settings.PolicyPath, new AccessPolicy { Clients =
        [
            new() { Id = "pc", Addresses = ["127.0.0.1"], Grants = [publicGrants[0]] },
            new() { Id = "pc-b", Addresses = ["127.0.0.1"], Grants = [.. publicGrants] }
        ]});
        using var oldSource = WithSource(fixture.Http.BaseAddress!, "127.0.0.1");
        using var newSource = WithSource(fixture.Http.BaseAddress!, "127.0.0.2");
        // Like the product client, use one live challenge per key and a fresh nonce
        // on each request. Challenge issuance has its own rate limit.
        var targetChallenge = await fixture.Challenge();
        var otherChallenge = await fixture.Challenge("pc-b-key");

        await Check("before-target", oldSource, "pc-key", fixture.Private, true, false);
        await Check("before-new-address", newSource, "pc-key", fixture.Private, false, false, HttpStatusCode.Forbidden);
        await Check("before-other", oldSource, "pc-b-key", secondPrivate, true, true);
        await EditConsole("1", "127.0.0.2/32");
        await Check("old-address", oldSource, "pc-key", fixture.Private, false, false, HttpStatusCode.Forbidden);
        await Check("new-address", newSource, "pc-key", fixture.Private, true, false);
        await Check("address-other", oldSource, "pc-b-key", secondPrivate, true, true);

        await EditConsole("2", "demo:dev:beta");
        await Check("track-added", newSource, "pc-key", fixture.Private, true, true);
        await Check("add-other", oldSource, "pc-b-key", secondPrivate, true, true);
        await Check("unlisted-address-after-add", oldSource, "pc-key", fixture.Private, false, false, HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Forbidden, await UploadBeta());

        await EditConsole("3", "demo:dev:beta");
        await Check("track-removed", newSource, "pc-key", fixture.Private, true, false);
        await Check("remove-other", oldSource, "pc-b-key", secondPrivate, true, true);

        static ReleaseGrant Grant(string environment, string channel) => new()
            { ProjectId = "demo", Environment = environment, Channel = channel, Versions = environment == "prod" ? ["2.0.0"] : [] };

        async Task<PublishedRelease> Publish(string environment, string channel, string version)
        {
            var source = Directory.CreateDirectory(Path.Combine(fixture.Store.Root, "incoming", environment)).FullName;
            var zip = Path.Combine(source, "payload.zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(archive.CreateEntry("game.bin").Open())) writer.Write("abcdefghij");
            await SidecarPackageValidator.GenerateAsync(zip, Path.Combine(source, "release.json"), new()
                { ProjectId = "demo", Environment = environment, Channel = channel, Version = version, EntryPoint = "game.bin" });
            return await new ApprovedPublisher(fixture.Store).ApproveAsync((await fixture.Store.IngestAsync(source)).Id);
        }

        async Task EditConsole(string action, string value)
        {
            using var input = new StringReader($"13\nid:pc\n{action}\n{value}\ny\n0\n");
            using var transcript = new StringWriter();
            await new OperationsConsole(fixture.Store.Settings, Path.Combine(fixture.Root, "server.json"), input, transcript, true).RunAsync();
            Assert.Contains("등록 PC 정책 변경 완료 · pc", transcript.ToString());
        }

        async Task Check(string stage, HttpClient client, string keyId, string privatePem, bool canStable, bool canBeta,
            HttpStatusCode catalogStatus = HttpStatusCode.OK)
        {
            var challenge = keyId == "pc-key" ? targetChallenge : otherChallenge;
            var catalog = fixture.Proof("/api/v1/catalog?selectionPolicy=" + PromotionCatalog.SelectionPolicy) with { KeyId = keyId };
            using var catalogRequest = fixture.Message(catalog, challenge, privatePem: privatePem);
            using var catalogResponse = await client.SendAsync(catalogRequest);
            Assert.Equal(catalogStatus, catalogResponse.StatusCode);
            if (catalogStatus == HttpStatusCode.OK)
            {
                var signed = (await catalogResponse.Content.ReadFromJsonAsync<DistributionEnvelope>(JsonFiles.Options))!;
                RequestSignatures.VerifyBinding(signed, fixture.Config, catalog);
                var releases = JsonSerializer.Deserialize<DistributionCatalog>(Convert.FromBase64String(signed.Payload), JsonFiles.Options)!
                    .Projects.SelectMany(project => project.Releases).Select(release => release.Version).Order(StringComparer.Ordinal).ToArray();
                Assert.Equal(new[] { (canStable, stable.Metadata.Version), (canBeta, beta.Metadata.Version) }
                    .Where(item => item.Item1).Select(item => item.Version), releases);
            }

            foreach (var (release, allowed) in new[] { (stable, canStable), (beta, canBeta) })
            {
                var path = "/releases/" + release.ReleaseId;
                var manifest = fixture.Proof(path + "/manifest.json") with { KeyId = keyId };
                using var manifestRequest = fixture.Message(manifest, challenge, privatePem: privatePem);
                using var manifestResponse = await client.SendAsync(manifestRequest);
                Assert.Equal(allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden, manifestResponse.StatusCode);
                if (allowed) Assert.Equal(release.Metadata.Version,
                    (await manifestResponse.Content.ReadFromJsonAsync<LauncherManifest>(JsonFiles.Options))!.Version);

                var range = fixture.Proof(path + "/files/game.bin") with { KeyId = keyId };
                using var rangeRequest = fixture.Message(range, challenge, "bytes=3-", privatePem: privatePem);
                using var rangeResponse = await client.SendAsync(rangeRequest);
                Assert.Equal(allowed ? HttpStatusCode.PartialContent : HttpStatusCode.Forbidden, rangeResponse.StatusCode);
                if (allowed) Assert.Equal("defghij", await rangeResponse.Content.ReadAsStringAsync());
                output.WriteLine($"{stage}: {release.ReleaseId}: Catalog {(int)catalogResponse.StatusCode}, Manifest {(int)manifestResponse.StatusCode}, Range {(int)rangeResponse.StatusCode}");
            }
        }

        async Task<HttpStatusCode> UploadBeta()
        {
            var path = $"/releases/_uploads/{Guid.NewGuid():N}/start";
            var data = SidecarPackageValidator.SerializeForGeneration(beta.Metadata);
            var digest = UploadProtocol.Digest(data);
            var proof = fixture.Proof(path) with { Method = "PUT" };
            var signed = RequestSignatures.SignUpload(proof, targetChallenge, data.Length, digest, fixture.Private);
            using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = new ByteArrayContent(data) };
            request.Content.Headers.TryAddWithoutValidation("Content-Digest", digest);
            request.Headers.Add(RequestSignatures.ChallengeHeader, targetChallenge);
            request.Headers.Add("Signature-Input", signed.Input);
            request.Headers.Add("Signature", signed.Signature);
            using var response = await newSource.SendAsync(request);
            output.WriteLine($"track-added: Upload {(int)response.StatusCode}");
            return response.StatusCode;
        }
    }

    private static HttpClient WithSource(Uri origin, string ip) => new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectCallback = async (context, token) =>
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                socket.Bind(new IPEndPoint(IPAddress.Parse(ip), 0));
                await socket.ConnectAsync(context.DnsEndPoint, token);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        }
    }) { BaseAddress = origin };

    [Fact]
    public async Task ClientRevocationAlsoDisablesExistingBearerCredentials()
    {
        await using var fixture = await Fixture.CreateAsync(settings =>
        {
            settings.AuthenticationMode = "bearer";
            settings.PublicUrl = "https://127.0.0.1:18500";
            settings.HttpUploads = new(Enabled: true);
        });
        var token = new DistributionTokens(fixture.Store).Issue("pc");
        var policy = await JsonFiles.ReadAsync<AccessPolicy>(fixture.Store.Settings.PolicyPath);
        policy.Clients.Single().UploadGrants = ["upload:demo:prod:stable"];
        await JsonFiles.WriteAsync(fixture.Store.Settings.PolicyPath, policy);
        Assert.False(Assert.Single(await ClientEnrollment.ListClientsAsync(fixture.Store.Settings)).HasUploadPermission);
        Assert.Equal(HttpStatusCode.OK, await Catalog());
        await ClientEnrollment.ChangeClientAsync(fixture.Store.Settings, "revoke", "pc", null, false);
        Assert.Equal(HttpStatusCode.Unauthorized, await Catalog());

        async Task<HttpStatusCode> Catalog()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog");
            request.Headers.Authorization = new("Bearer", token);
            using var response = await fixture.Http.SendAsync(request);
            return response.StatusCode;
        }
    }
    [Fact]
    public async Task DeviceRejectionReasonsStayInServerLogs()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var logs = new AuthenticationLog();
        fixture.Services.GetRequiredService<ILoggerFactory>().AddProvider(logs);
        const string catalog = "/api/v1/catalog";
        var challenge = await fixture.Challenge();
        var absent = fixture.Proof(catalog) with { KeyId = "unregistered-fixture" };
        var proof = fixture.Proof(catalog);
        using var signatureMismatch = fixture.Message(proof, challenge);
        using var differentSigner = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var wrongSignature = RequestSignatures.Sign(proof, challenge, null,
            differentSigner.ExportPkcs8PrivateKeyPem()).Signature;
        signatureMismatch.Headers.Remove("Signature");
        signatureMismatch.Headers.Add("Signature", wrongSignature);

        await Check(await fixture.Send(absent, await fixture.Challenge(absent.KeyId)), HttpStatusCode.Unauthorized);
        await Check(await fixture.Http.SendAsync(signatureMismatch), HttpStatusCode.Unauthorized);
        await Check(await fixture.Send(fixture.Proof(catalog), challenge, ip: "192.0.2.1"), HttpStatusCode.Forbidden);
        new DistributionDeviceKeys(fixture.Store).Revoke(fixture.Public.KeyId);
        await Check(await fixture.Send(fixture.Proof(catalog), challenge), HttpStatusCode.Unauthorized);

        Assert.Equal(new[] { "key-missing", "signature-mismatch", "ip-mismatch", "key-revoked" }
            .Select(reason => $"Device authentication rejected ({reason})"), logs.Messages);
        foreach (var secret in new[] { "Authorization", "Signature", challenge, wrongSignature, fixture.Private })
            Assert.DoesNotContain(logs.Messages, message => message.Contains(secret, StringComparison.Ordinal));

        static async Task Check(HttpResponseMessage response, HttpStatusCode status)
        {
            using (response)
            {
                Assert.Equal(status, response.StatusCode);
                Assert.Empty(await response.Content.ReadAsByteArrayAsync());
                Assert.False(response.Headers.Contains("X-UE-DT-Auth-Error"));
                Assert.False(response.Headers.Contains("WWW-Authenticate"));
                Assert.True(response.Headers.CacheControl!.NoStore);
            }
        }
    }

    private sealed class AuthenticationLog : ILoggerProvider, ILogger
    {
        internal List<string> Messages { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public bool IsEnabled(LogLevel level) => true;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
        {
            if (id.Name == "DeviceAuthenticationRejected") Messages.Add(format(state, exception));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClientRenewsExpiredChallengeOnce_UsesFreshNonceAndPreservesRange(bool alwaysStale)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var config = LauncherConfigurationTemplates.Distribution(new(ServerUrl: "http://127.0.0.1:18500", DeploymentMode: "portable"));
        var transport = new StaleChallengeTransport(alwaysStale);
        using var http = new HttpClient(new DeviceSignatureHandler(config, transport, new(1, "pc", key.ExportPkcs8PrivateKeyPem())));
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:18500/releases/file"); request.Headers.Range = new(3, null);
        using var response = await http.SendAsync(request);
        Assert.Equal(alwaysStale ? HttpStatusCode.Unauthorized : HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(2, transport.Challenges); Assert.Equal(2, transport.Requests.Count);
        Assert.NotEqual(transport.Requests[0].Nonce, transport.Requests[1].Nonce);
        Assert.All(transport.Ranges, value => Assert.Equal("bytes=3-", value));
        Assert.True(response.RequestMessage!.Options.TryGetValue(RequestSignatures.ContextKey, out var successfulAttempt));
        Assert.Equal(transport.Requests[1], successfulAttempt);
    }

    private sealed class StaleChallengeTransport(bool alwaysStale) : HttpMessageHandler
    {
        public int Challenges;
        public List<RequestSignatureContext> Requests = new();
        public List<string?> Ranges = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/auth/challenge")
            {
                Challenges++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new AuthChallenge("challenge-" + Challenges), options: JsonFiles.Options) });
            }
            Assert.Null(request.Headers.Authorization);
            Assert.True(request.Options.TryGetValue(RequestSignatures.ContextKey, out var context)); Requests.Add(context!); Ranges.Add(request.Headers.Range?.ToString());
            var response = new HttpResponseMessage(alwaysStale || Requests.Count == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.PartialContent) { RequestMessage = request, Content = new ByteArrayContent([]) };
            if (response.StatusCode == HttpStatusCode.Unauthorized) response.Headers.Add("X-UE-DT-Auth-Error", "stale-challenge");
            return Task.FromResult(response);
        }
    }
    [Fact]
    public void SignatureBase_UsesRfc9421ComponentsAndParameters()
    {
        var context = new RequestSignatureContext("pc", new string('A', 43), "GET", "http://127.0.0.1/a%20b?q=one%2Ftwo");
        var text = Encoding.UTF8.GetString(RequestSignatures.SignatureBase(context, "abc.def", "bytes=3-"));
        Assert.StartsWith("\"@method\": GET\n\"@target-uri\": http://127.0.0.1/a%20b?q=one%2Ftwo\n\"x-ue-dt-challenge\": abc.def\n\"range\": bytes=3-\n", text);
        Assert.EndsWith(";keyid=\"pc\";nonce=\"" + new string('A', 43) + "\";alg=\"ecdsa-p256-sha256\";tag=\"ue-dt-request-v1\"", text);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signed = RequestSignatures.Sign(context, "abc.def", "bytes=3-", key.ExportPkcs8PrivateKeyPem());
        Assert.True(RequestSignatures.Verify(context, "abc.def", "bytes=3-", signed.Signature, key.ExportSubjectPublicKeyInfoPem()));
        Assert.False(RequestSignatures.Verify(context with { Method = "HEAD" }, "abc.def", "bytes=3-", signed.Signature, key.ExportSubjectPublicKeyInfoPem()));
        Assert.Throws<InvalidDataException>(() => RequestSignatures.Parse(signed.Input, "GET", context.TargetUri, false));
    }

    [Fact]
    public async Task NonceIsAtomic_BoundedAcrossChallenges_ExpiresMonotonically()
    {
        var clock = new MonotonicClock();
        using var state = new DeviceAuthenticationState("http://localhost", clock, 3, 2);
        var challenge = state.Issue("pc"); Assert.True(state.TryValidate(challenge, "pc", out var expiry));
        var outcomes = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => state.Consume("pc", "nonce", expiry))));
        Assert.Single(outcomes, o => o is null);
        Assert.Null(state.Consume("pc", "second", expiry));
        Assert.True(state.TryValidate(state.Issue("pc"), "pc", out var renewed));
        Assert.Equal("auth-capacity", state.Consume("pc", "third", renewed));
        Assert.Equal("replayed-request", state.Consume("pc", "nonce", expiry));
        clock.Utc = clock.Utc.AddDays(-30);
        Assert.True(state.TryValidate(challenge, "pc", out _));
        clock.Advance(61);
        Assert.False(state.TryValidate(challenge, "pc", out _));
        Assert.True(state.TryValidate(state.Issue("pc"), "pc", out var next));
        Assert.Null(state.Consume("pc", "third", next));
        using var restarted = new DeviceAuthenticationState("http://localhost", clock);
        Assert.False(restarted.TryValidate(state.Issue("pc"), "pc", out _));
        Assert.False(state.TryValidate(state.Issue("pc"), "different-key", out _));
    }

    [Fact]
    public async Task CatalogIsBoundToDeviceAndExactRequest_AndReplayIsRejected()
    {
        await using var fixture = await Fixture.CreateAsync();
        var challenge = await fixture.Challenge(); var request = fixture.Proof("/api/v1/catalog");
        using var response = await fixture.Send(request, challenge);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var envelope = (await response.Content.ReadFromJsonAsync<DistributionEnvelope>(JsonFiles.Options))!;
        RequestSignatures.VerifyBinding(envelope, fixture.Config, request);
        Assert.Throws<CryptographicException>(() => RequestSignatures.VerifyBinding(envelope, fixture.Config, request with { Nonce = RequestSignatures.NewNonce() }));
        Assert.Throws<CryptographicException>(() => RequestSignatures.VerifyBinding(envelope with { RequestBinding = null }, fixture.Config, request));
        Assert.Throws<CryptographicException>(() => RequestSignatures.VerifyBinding(envelope with { Payload = Convert.ToBase64String([1, 2]) }, fixture.Config, request));
        using var replay = await fixture.Send(request, challenge); Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        using var next = await fixture.Send(fixture.Proof("/api/v1/catalog"), challenge); Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    [Fact]
    public async Task CatalogRejectsDamagedIndexAndRetriesUnverifiedReleaseSet()
    {
        await using var fixture = await Fixture.CreateAsync();
        const string catalog = "/api/v1/catalog";
        var challenge = await fixture.Challenge();
        async Task Check(HttpStatusCode expected)
        {
            using var response = await fixture.Send(fixture.Proof(catalog), challenge);
            Assert.Equal(expected, response.StatusCode);
        }

        await Check(HttpStatusCode.OK);
        var authority = fixture.Store.Authority;
        var snapshot = authority.ReadSnapshot();
        var index = authority.DataPath(snapshot.Head.Files["catalog"]);
        var indexBytes = File.ReadAllBytes(index);
        File.AppendAllText(index, " ");
        await Check(HttpStatusCode.ServiceUnavailable);
        File.WriteAllBytes(index, indexBytes);
        await Check(HttpStatusCode.OK);

        var metadata = Path.Combine(authority.ReleaseMetadataPath, "demo/prod/stable/1.0.0/windows-x64.json");
        var metadataBytes = File.ReadAllBytes(metadata);
        File.AppendAllText(metadata, " ");
        authority.Commit(current => new(new Dictionary<AuthorityArea, JsonElement>
        {
            [AuthorityArea.Catalog] = current.Get(AuthorityArea.Catalog)
        }, []));
        await Check(HttpStatusCode.ServiceUnavailable);
        File.WriteAllBytes(metadata, metadataBytes);
        await Check(HttpStatusCode.OK);
    }

    [Fact]
    public async Task FileAndRangeRequireCurrentPolicyAndKey_NoDeveloperPrivilege()
    {
        await using var fixture = await Fixture.CreateAsync();
        var challenge = await fixture.Challenge();
        var path = "/releases/demo/prod/stable/1.0.0/windows-x64/files/game.bin";
        var fullProof = fixture.Proof(path);
        using var full = await fixture.Send(fullProof, challenge);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal("abcdefghij", await full.Content.ReadAsStringAsync());
        using var fullReplay = await fixture.Send(fullProof, challenge);
        Assert.Equal(HttpStatusCode.Unauthorized, fullReplay.StatusCode);
        using var range = await fixture.Send(fixture.Proof(path), challenge, "bytes=3-");
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode); Assert.Equal("defghij", await range.Content.ReadAsStringAsync());
        using var deniedIp = await fixture.Send(fixture.Proof(path), challenge, ip: "203.0.113.99"); Assert.Equal(HttpStatusCode.Forbidden, deniedIp.StatusCode);
        await File.WriteAllTextAsync(fixture.Store.Settings.PolicyPath, "invalid policy");
        using var invalid = await fixture.Send(fixture.Proof(path), challenge); Assert.Equal(HttpStatusCode.ServiceUnavailable, invalid.StatusCode);
        await fixture.Policy(false);
        using var noGrant = await fixture.Send(fixture.Proof(path), challenge); Assert.Equal(HttpStatusCode.Forbidden, noGrant.StatusCode);
        await fixture.Policy(true);
        new DistributionDeviceKeys(fixture.Store).Revoke("pc-key");
        using var revoked = await fixture.Send(fixture.Proof(path), challenge); Assert.Equal(HttpStatusCode.Unauthorized, revoked.StatusCode);
        Assert.Throws<InvalidDataException>(() => new DistributionDeviceKeys(fixture.Store).Add("other", fixture.Public));
    }

    [Theory]
    [InlineData("/releases/demo/prod/stable/1.0.0/windows-x64/files/game.bin", false)]
    [InlineData("/releases/demo/prod/stable/9.0.0/windows-x64/files/game.bin", true)]
    public async Task DownloadDenialConsumesProofBeforeWritingAudit(string path, bool allowsDemo)
    {
        await using var fixture = await Fixture.CreateAsync();
        await fixture.Policy(allowsDemo);
        var authority = fixture.Store.Authority;
        var challenge = await fixture.Challenge();
        var proof = fixture.Proof(path);

        await File.WriteAllTextAsync(fixture.Store.Settings.PolicyPath, "invalid policy");
        using var unavailable = await fixture.Send(proof, challenge);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        var beforeDenial = authority.ReadSnapshot();
        Assert.DoesNotContain(authority.ReadAudit(beforeDenial), entry => entry.Action == "download-denied");

        await fixture.Policy(allowsDemo);
        using var denied = await fixture.Send(proof, challenge);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var afterDenial = authority.ReadSnapshot();
        Assert.Equal("pc", Assert.Single(authority.ReadAudit(afterDenial), entry => entry.Action == "download-denied").Job);
        using var replay = await fixture.Send(proof, challenge);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);
        Assert.Equal("replayed-request", Assert.Single(replay.Headers.GetValues("X-UE-DT-Auth-Error")));
        Assert.Equal(afterDenial.Generation, authority.ReadSnapshot().Generation);
    }

    [Theory]
    [InlineData("path")]
    [InlineData("method")]
    [InlineData("query")]
    [InlineData("range")]
    [InlineData("origin")]
    [InlineData("key")]
    [InlineData("conditional")]
    [InlineData("duplicate")]
    public async Task ChangedOrAmbiguousRequestsAreRejected(string mutation)
    {
        await using var fixture = await Fixture.CreateAsync();
        var challenge = await fixture.Challenge(); var proof = fixture.Proof("/api/v1/catalog");
        using var outgoing = fixture.Message(proof, challenge);
        switch (mutation)
        {
            case "path": outgoing.RequestUri = new Uri(fixture.Http.BaseAddress!, "/releases/other"); break;
            case "query": outgoing.RequestUri = new Uri(fixture.Http.BaseAddress!, "/api/v1/catalog?developer=true"); break;
            case "method": outgoing.Method = HttpMethod.Head; break;
            case "range": outgoing.Headers.Range = new(0, 1); break;
            case "origin":
            case "key":
                outgoing.Headers.Remove("Signature-Input"); outgoing.Headers.Remove("Signature");
                var changed = mutation == "origin" ? proof with { TargetUri = "http://other.invalid/api/v1/catalog" } : proof with { KeyId = "unregistered" };
                var signature = RequestSignatures.Sign(changed, challenge, null, fixture.Private);
                outgoing.Headers.Add("Signature-Input", signature.Input); outgoing.Headers.Add("Signature", signature.Signature); break;
            case "conditional": outgoing.Headers.TryAddWithoutValidation("If-None-Match", "anything"); break;
            case "duplicate": outgoing.Headers.TryAddWithoutValidation("Signature", "sig1=:duplicate:"); break;
        }
        using var response = await fixture.Http.SendAsync(outgoing);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task HttpBearerCannotAuthenticateSignatureEndpoint_OrHttpLegacyServer()
    {
        await using var fixture = await Fixture.CreateAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog");
        request.Headers.Authorization = new("Bearer", new DistributionTokens(fixture.Store).Issue("pc"));
        using var response = await fixture.Http.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private sealed class MonotonicClock : TimeProvider
    {
        private long timestamp = 100_000;
        public DateTimeOffset Utc = DateTimeOffset.UtcNow;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => timestamp;
        public override DateTimeOffset GetUtcNow() => Utc;
        public void Advance(int seconds) => timestamp += seconds * 1000;
    }
    [Fact]
    public async Task AuthenticationLimitsProvideRetryAfterWithoutExpiringLiveProofs()
    {
        var clock = new MonotonicClock();
        await using var fixture = await Fixture.CreateAsync(_ => { }, new DistributionHttp.TestHooks
        {
            CreateAuthentication = origin => new(origin, clock, maxPerKey: 1)
        });
        const string path = "/releases/demo/prod/stable/1.0.0/windows-x64/files/game.bin";
        var challenge = await fixture.Challenge();
        var proof = fixture.Proof(path);
        using var initial = await fixture.Send(proof, challenge);
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);

        var fresh = await fixture.Challenge();
        using var capacity = await fixture.Send(fixture.Proof(path), fresh);
        Assert.Equal(HttpStatusCode.TooManyRequests, capacity.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(60), capacity.Headers.RetryAfter?.Delta);
        Assert.Equal("auth-capacity", capacity.Headers.GetValues("X-UE-DT-Auth-Error").Single());
        using var replay = await fixture.Send(proof, challenge);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        for (var count = 2; count < 30; count++) _ = await fixture.Challenge();
        using var rate = await fixture.Http.GetAsync("/api/v1/auth/challenge?keyId=pc-key");
        Assert.Equal(HttpStatusCode.TooManyRequests, rate.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(1), rate.Headers.RetryAfter?.Delta);

        clock.Advance(60);
        var afterExpiry = await fixture.Challenge();
        using var accepted = await fixture.Send(fixture.Proof(path), afterExpiry, "bytes=3-");
        Assert.Equal(HttpStatusCode.PartialContent, accepted.StatusCode);
    }
    [Fact]
    public async Task HeldDownloadReturns429ThenReleasesSlotWithoutAuthorizationCaching()
    {
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hooks=new DistributionHttp.TestHooks{BeforeFile=async context=>{entered.TrySetResult();await release.Task.WaitAsync(context.RequestAborted);}};
        await using var fixture=await Fixture.CreateAsync(settings=>settings.MaxConcurrentDownloads=1,hooks);
        var challenge=await fixture.Challenge();var path="/releases/demo/prod/stable/1.0.0/windows-x64/files/game.bin";
        var active=fixture.Send(fixture.Proof(path),challenge,"bytes=0-2");await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using(var rejected=await fixture.Send(fixture.Proof(path),challenge)){Assert.Equal(HttpStatusCode.TooManyRequests,rejected.StatusCode);Assert.Equal(1,rejected.Headers.RetryAfter!.Delta!.Value.TotalSeconds);}
        release.SetResult();using(var completed=await active)Assert.Equal(HttpStatusCode.PartialContent,completed.StatusCode);
        new DistributionDeviceKeys(fixture.Store).Revoke("pc-key");
        using var unauthorized=await fixture.Send(fixture.Proof(path),challenge);Assert.Equal(HttpStatusCode.Unauthorized,unauthorized.StatusCode);
    }
    [Fact]
    public async Task RateWindowUsesMonotonicClockAndRecoversAfter429()
    {
        var clock=new MonotonicClock();await using var fixture=await Fixture.CreateAsync(settings=>settings.MaxApiRequestsPerSecond=2,new(){Clock=clock});
        var challenge=await fixture.Challenge();using(var first=await fixture.Send(fixture.Proof("/api/v1/catalog"),challenge))Assert.Equal(HttpStatusCode.OK,first.StatusCode);
        using(var excess=await fixture.Send(fixture.Proof("/api/v1/catalog"),challenge))Assert.Equal(HttpStatusCode.TooManyRequests,excess.StatusCode);
        clock.Utc=clock.Utc.AddYears(-10);clock.Advance(1);
        using var recovered=await fixture.Send(fixture.Proof("/api/v1/catalog"),challenge);Assert.Equal(HttpStatusCode.OK,recovered.StatusCode);
    }
    [Theory][InlineData("/api/v1/catalog")][InlineData("/releases/demo/prod/stable/1.0.0/windows-x64/manifest.json")][InlineData("/releases/demo/prod/stable/1.0.0/windows-x64/files/game.bin")]
    public async Task ExpiryIsImmediateAcrossSignedEndpointsAndCannotRevive(string path)
    {
        var clock=new MonotonicClock();await using var fixture=await Fixture.CreateAsync(hooks:new(){Clock=clock},expiresAt:clock.Utc.AddSeconds(1));
        var challenge=await fixture.Challenge();clock.Utc=clock.Utc.AddSeconds(1);
        using(var expired=await fixture.Send(fixture.Proof(path),challenge))Assert.Equal(HttpStatusCode.Unauthorized,expired.StatusCode);
        clock.Utc=clock.Utc.AddDays(-1);
        using var rollback=await fixture.Send(fixture.Proof(path),challenge);Assert.Equal(HttpStatusCode.Unauthorized,rollback.StatusCode);
    }

    [Theory]
    [InlineData("GET", "game.bin", null, 200)]
    [InlineData("HEAD", "game.bin", null, 200)]
    [InlineData("GET", "hero.png", null, 200)]
    [InlineData("HEAD", "hero.png", null, 200)]
    [InlineData("GET", "missing.bin", null, 404)]
    [InlineData("GET", "game.bin", "bytes=100-", 416)]
    [InlineData("GET", "game.bin", "bytes=2-4", 206)]
    public async Task LimitedSignedFileOutcomesReturnSlotAndKeepRevocationFresh(string method,string file,string? range,int status)
    {
        await using var f=await Fixture.CreateAsync(s=>s.MaxConcurrentDownloads=1);
        await File.WriteAllTextAsync(Path.Combine(f.Root,"releases/demo/prod/stable/1.0.0/windows-x64/files/hero.png"),"image");
        var challenge=await f.Challenge();var prefix="/releases/demo/prod/stable/1.0.0/windows-x64/files/";
        using(var response=await f.Send(f.Proof(prefix+file) with{Method=method},challenge,range))
        {Assert.Equal(status,(int)response.StatusCode);if(method=="HEAD")Assert.Empty(await response.Content.ReadAsByteArrayAsync());}
        using(var next=await f.Send(f.Proof(prefix+"game.bin"),challenge))Assert.Equal(HttpStatusCode.OK,next.StatusCode);
        await f.Policy(false);
        using(var denied=await f.Send(f.Proof(prefix+file) with{Method=method},challenge,range))Assert.Equal(HttpStatusCode.Forbidden,denied.StatusCode);
        await f.Policy(true);new DistributionDeviceKeys(f.Store).Revoke("pc-key");
        using var revoked=await f.Send(f.Proof(prefix+file) with{Method=method},challenge,range);Assert.Equal(HttpStatusCode.Unauthorized,revoked.StatusCode);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task AbortedAndFailedFileHandlersReleaseLimitedSlot(bool disconnect)
    {
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var count=0;
        var hooks=new DistributionHttp.TestHooks{BeforeFile=async c=>
        {
            if(Interlocked.Increment(ref count)!=1)return;
            entered.SetResult();
            try {if(disconnect)await Task.Delay(Timeout.Infinite,c.RequestAborted);else throw new IOException("owned handler failure");}
            finally{exited.SetResult();}
        }};
        await using var f=await Fixture.CreateAsync(s=>s.MaxConcurrentDownloads=1,hooks);
        var challenge=await f.Challenge();var path="/releases/demo/prod/stable/1.0.0/windows-x64/files/game.bin";
        using var message=f.Message(f.Proof(path),challenge);using var cancel=new CancellationTokenSource();
        var pending=f.Http.SendAsync(message,cancel.Token);await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if(disconnect){cancel.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>pending);}
        else{using var failed=await pending;Assert.Equal(HttpStatusCode.ServiceUnavailable,failed.StatusCode);}
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Handler exit precedes middleware disposal; bounded fresh requests observe actual slot return.
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(true)
        {
            using var next=await f.Send(f.Proof(path),challenge);
            if(next.StatusCode!=HttpStatusCode.TooManyRequests){Assert.Equal(HttpStatusCode.OK,next.StatusCode);break;}
            await Task.Delay(10,timeout.Token);
        }
    }
    [Theory][InlineData("GET","manifest.json")][InlineData("HEAD","manifest.json.sig")][InlineData("HEAD","files/hero.png")][InlineData("GET","files/game.bin")]
    public async Task ExpiredKeyWithLimitsCannotAccessMetadataImagesOrRange(string method,string suffix)
    {
        var clock=new MonotonicClock();await using var f=await Fixture.CreateAsync(s=>s.MaxConcurrentDownloads=1,new(){Clock=clock},clock.Utc.AddSeconds(1));
        var challenge=await f.Challenge();clock.Utc=clock.Utc.AddSeconds(1);
        var proof=f.Proof("/releases/demo/prod/stable/1.0.0/windows-x64/"+suffix) with{Method=method};
        using(var expired=await f.Send(proof,challenge,suffix=="files/game.bin"?"bytes=2-4":null))Assert.Equal(HttpStatusCode.Unauthorized,expired.StatusCode);
        clock.Utc=clock.Utc.AddDays(-1);
        using var reversed=await f.Send(proof with{Nonce=RequestSignatures.NewNonce()},challenge);Assert.Equal(HttpStatusCode.Unauthorized,reversed.StatusCode);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CredentialStorage_SignedHttpMatrix(bool reopen)
    {
        var clock = new MonotonicClock();
        var expiry = clock.Utc.AddMinutes(1);
        await using var fixture = await Fixture.CreateAsync(settings => settings.MaxApiRequestsPerSecond = 2,
            new() { Clock = clock }, expiry, reopen);
        const string catalog = "/api/v1/catalog";
        var otherId = "revocable";
        var keys = new DistributionDeviceKeys(fixture.Store);
        keys.Add("pc", fixture.Public with { KeyId = otherId });
        var challenge = await fixture.Challenge();
        var proof = fixture.Proof(catalog);
        CheckCredentialResponse("valid", await fixture.Send(proof, challenge), 200);
        CheckCredentialResponse("rate limit", await fixture.Send(fixture.Proof(catalog), challenge), 429, retryAfter: "1");
        clock.Advance(1);
        CheckCredentialResponse("unregistered", await fixture.Send(fixture.Proof(catalog) with { KeyId = "unregistered" }, challenge), 401);
        CheckCredentialResponse("IP outside policy", await fixture.Send(fixture.Proof(catalog), challenge, ip: "203.0.113.99"), 403);
        clock.Advance(1);
        CheckCredentialResponse("stale challenge", await fixture.Send(fixture.Proof(catalog), "fixture-stale"), 401, authError: "stale-challenge");

        var policy = fixture.Store.Settings.PolicyPath;
        await File.WriteAllTextAsync(policy, "invalid policy");
        CheckCredentialResponse("policy unavailable", await fixture.Send(fixture.Proof(catalog), challenge), 503);
        await fixture.Policy(true);

        clock.Advance(1);
        var otherChallenge = await fixture.Challenge(otherId);
        CheckCredentialResponse("before revocation",
            await fixture.Send(fixture.Proof(catalog) with { KeyId = otherId }, otherChallenge), 200);
        keys.Revoke(otherId);
        clock.Advance(1);
        CheckCredentialResponse("immediately revoked",
            await fixture.Send(fixture.Proof(catalog) with { KeyId = otherId }, otherChallenge), 401);
        clock.Utc = expiry;
        CheckCredentialResponse("immediately expired", await fixture.Send(fixture.Proof(catalog), challenge), 401);
        clock.Advance(1);
        clock.Utc = expiry.AddDays(-1);
        CheckCredentialResponse("after clock rollback", await fixture.Send(fixture.Proof(catalog), challenge), 401);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CredentialStorage_BearerHttpMatrix(bool reopen)
    {
        var clock = new MonotonicClock();
        await using var fixture = await Fixture.CreateAsync(settings =>
        {
            settings.AuthenticationMode = "bearer";
            settings.PublicUrl = "https://127.0.0.1:18500";
        }, new() { Clock = clock }, reopen: reopen);
        var tokens = new DistributionTokens(fixture.Store);
        var token = tokens.Issue("pc");
        CheckCredentialResponse("valid bearer", await Send(token), 200);
        CheckCredentialResponse("unregistered bearer", await Send("unregistered-fixture-token"), 401);
        var id = Assert.Single(tokens.List()).Id;
        tokens.RevokeId(id);
        CheckCredentialResponse("immediately revoked by id", await Send(token), 401);

        var another = tokens.Issue("pc");
        CheckCredentialResponse("before client revocation", await Send(another), 200);
        tokens.Revoke("pc");
        CheckCredentialResponse("immediately revoked by client", await Send(another), 401);

        var expiry = clock.Utc.AddSeconds(1);
        var expiring = tokens.Issue("pc", expiry);
        CheckCredentialResponse("before expiry", await Send(expiring), 200);
        clock.Utc = expiry;
        CheckCredentialResponse("immediately expired", await Send(expiring), 401);
        clock.Utc = expiry.AddDays(-1);
        CheckCredentialResponse("after clock rollback", await Send(expiring), 401);

        if (!reopen)
        {
            var snapshot = fixture.Store.Authority.ReadSnapshot();
            var authPath = snapshot.Store.DataPath(snapshot.Head.Files["auth"]);
            File.Delete(authPath);
            CheckCredentialResponse("credential store unavailable", await Send(expiring), 503);
        }

        async Task<HttpResponseMessage> Send(string credential)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/catalog");
            request.Headers.Authorization = new("Bearer", credential);
            return await fixture.Http.SendAsync(request);
        }
    }

    [Fact]
    public async Task CredentialStorage_ConcurrentSignedExpiryLatchesOnce()
    {
        var clock = new MonotonicClock();
        var expiry = clock.Utc.AddSeconds(1);
        await using var fixture = await Fixture.CreateAsync(hooks: new() { Clock = clock }, expiresAt: expiry);
        var authority = fixture.Store.Authority;
        const string catalog = "/api/v1/catalog";
        var challenge = await fixture.Challenge();
        CheckCredentialResponse("before expiry", await fixture.Send(fixture.Proof(catalog), challenge), 200);
        var beforeExpiry = authority.ReadSnapshot().Generation;
        clock.Utc = expiry;
        await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
            CheckCredentialResponse("concurrent expiry", await fixture.Send(fixture.Proof(catalog), challenge), 401)));
        var snapshot = authority.ReadSnapshot();
        Assert.Equal(beforeExpiry + 1, snapshot.Generation);
        Assert.Equal("pc-key", Assert.Single(authority.ReadAudit(snapshot), entry => entry.Action == "credential-expired").Job);
        clock.Utc = expiry.AddDays(-1);
        CheckCredentialResponse("after clock rollback", await fixture.Send(fixture.Proof(catalog), challenge), 401);
        Assert.Equal(snapshot.Generation, authority.ReadSnapshot().Generation);
    }

    private void CheckCredentialResponse(string name, HttpResponseMessage response, int status,
        string? authError = null, string? retryAfter = null)
    {
        using (response)
        {
            var actual = ((int)response.StatusCode, Header("X-UE-DT-Auth-Error"), Header("Retry-After"),
                Header("Cache-Control"), Header("WWW-Authenticate"));
            output.WriteLine($"HTTP\t{name}\t{actual.Item1}\t{actual.Item2}\t{actual.Item3}\t{actual.Item4}\t{actual.Item5}");
            Assert.True(actual == (status, authError, retryAfter, "no-store", null), $"{name}: {actual}");
        }
        string? Header(string header) => response.Headers.TryGetValues(header, out var values) ? Assert.Single(values) : null;
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "uedt-auth-" + Guid.NewGuid().ToString("N"));
        public IntakeStore Store = null!;
        public LauncherConfig Config = null!;
        public DevicePublicKey Public = null!;
        public string Private = "";
        public HttpClient Http = null!;
        private WebApplication app = null!;
        public IServiceProvider Services => app.Services;
        public static async Task<Fixture> CreateAsync(Action<DistributionSettings>? configure=null,DistributionHttp.TestHooks? hooks=null,
            DateTimeOffset? expiresAt=null, bool reopen=false)
        {
            var f = new Fixture(); Directory.CreateDirectory(f.Root);
            var settings = new DistributionSettings { Root = f.Root, AuthenticationMode = "request-signature-v1", PublicUrl = "http://127.0.0.1:18500", ListenUrl = "http://127.0.0.1:0", PolicyPath = Path.Combine(f.Root, "policy.json"), SigningKeyPath = Path.Combine(f.Root, "release.pem") };
            configure?.Invoke(settings);
            f.Store = new(settings);
            using var releaseKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            await File.WriteAllTextAsync(settings.SigningKeyPath, releaseKey.ExportPkcs8PrivateKeyPem());
            var publicPath = Path.Combine(f.Root, "public.pem"); await File.WriteAllTextAsync(publicPath, releaseKey.ExportSubjectPublicKeyInfoPem());
            await f.Policy(true);
            f.Config = new(); f.Config.Security.TrustedSigningKeys.Add(new() { KeyId = settings.SigningKeyId, PublicKeyPath = publicPath });
            using var device = ECDsa.Create(ECCurve.NamedCurves.nistP256); f.Private = device.ExportPkcs8PrivateKeyPem();
            f.Public = new(1, "pc-key", device.ExportSubjectPublicKeyInfoPem()); new DistributionDeviceKeys(f.Store).Add("pc", f.Public,expiresAt);
            var metadata = new ReleaseSidecar { ProjectId = "demo", Version = "1.0.0" };
            var directory = Path.Combine(f.Root, "releases", metadata.ReleaseId);
            Directory.CreateDirectory(Path.Combine(directory, "files")); await File.WriteAllTextAsync(Path.Combine(directory, "files", "game.bin"), "abcdefghij");
            FileAuthorityFixtures.SeedRelease(f.Store, metadata, "test");
            new ReleasePromotions(f.Store).Promote(new(metadata.ProjectId, metadata.Environment, metadata.Channel, metadata.Platform, metadata.Version), 0, "test fixture");
            if (reopen) f.Store = new(settings);
            f.app = DistributionHttp.CreateApplicationCore(f.Store,hooks); await f.app.StartAsync();
            f.Http = new() { BaseAddress = new Uri(f.app.Urls.Single()) }; return f;
        }
        public Task Policy(bool allowed) => JsonFiles.WriteAsync(Store.Settings.PolicyPath, new AccessPolicy { Clients = [new ClientAccess { Id = "pc", Addresses = ["127.0.0.0/8"], Grants = allowed ? [new ReleaseGrant { ProjectId = "demo", Environment = "prod", Channel = "stable" }] : [] }] });
        public async Task<string> Challenge(string keyId = "pc-key") =>
            (await Http.GetFromJsonAsync<AuthChallenge>("/api/v1/auth/challenge?keyId=" + keyId, JsonFiles.Options))!.Challenge;
        public RequestSignatureContext Proof(string path) => new("pc-key", RequestSignatures.NewNonce(), "GET", Store.Settings.PublicUrl + path);
        public HttpRequestMessage Message(RequestSignatureContext proof, string challenge, string? range = null, string? ip = null, string? privatePem = null)
        {
            var message = new HttpRequestMessage(new HttpMethod(proof.Method), new Uri(proof.TargetUri).PathAndQuery);
            var signed = RequestSignatures.Sign(proof, challenge, range, privatePem ?? Private);
            message.Headers.Add("Signature-Input", signed.Input); message.Headers.Add("Signature", signed.Signature); message.Headers.Add(RequestSignatures.ChallengeHeader, challenge);
            if (range is not null) message.Headers.TryAddWithoutValidation("Range", range);
            if (ip is not null) message.Headers.Add("X-Distribution-Client-IP", ip);
            return message;
        }
        public async Task<HttpResponseMessage> Send(RequestSignatureContext proof, string challenge, string? range = null, string? ip = null)
        { using var message = Message(proof, challenge, range, ip); return await Http.SendAsync(message); }
        public async ValueTask DisposeAsync()
        { Http.Dispose(); await app.StopAsync(); await app.DisposeAsync(); Directory.Delete(Root, true); }
    }
}
