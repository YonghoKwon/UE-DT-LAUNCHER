using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class AutomaticProjectUpdateTests
{
    [Fact]
    public async Task DefaultOffAndMissingProjectDoNotInstallButEnabledProjectsUpdateIndependently()
    {
        using var fixture = new Fixture();
        var first = await fixture.InstallAsync("first");
        var other = await fixture.InstallAsync("other");
        Assert.False(new LauncherUiPreferences().AutoUpdateInstalledPrograms);
        Assert.Equal(AutomaticUpdateStatus.Disabled, await fixture.UpdateAsync("first", enabled: () => false));
        Assert.Equal(0, fixture.CatalogReads);
        Assert.Equal(AutomaticUpdateStatus.NotInstalled, await fixture.UpdateAsync("new-app"));
        Assert.False(File.Exists(fixture.PayloadPath("new-app", "2.0")));
        Assert.Equal(AutomaticUpdateStatus.Updated, await fixture.UpdateAsync("first", enabled: () => true));
        Assert.Equal(AutomaticUpdateStatus.Updated, await fixture.UpdateAsync("other", enabled: () => true));
        Assert.Equal("2.0", await File.ReadAllTextAsync(fixture.PayloadPath("first", "2.0")));
        Assert.Equal("2.0", await File.ReadAllTextAsync(fixture.PayloadPath("other", "2.0")));
        Assert.Equal("1.0", await File.ReadAllTextAsync(Path.Combine(first.InstallDir, "game.exe")));
        Assert.Equal("1.0", await File.ReadAllTextAsync(Path.Combine(other.InstallDir, "game.exe")));
        Assert.Equal(AutomaticUpdateStatus.Current, await fixture.UpdateAsync("first"));
    }

    [Theory]
    [InlineData(RuntimeState.Running, (int)AutomaticUpdateStatus.Running)]
    [InlineData(RuntimeState.Unknown, (int)AutomaticUpdateStatus.RuntimeUnknown)]
    [InlineData(RuntimeState.LaunchPending, (int)AutomaticUpdateStatus.Transition)]
    public async Task HoldsUpdateWhileSourceRuntimeIsNotQuiescent(RuntimeState state, int expected)
    {
        using var fixture = new Fixture();
        var current = await fixture.InstallAsync("first");
        RuntimeStore.Write(current, RuntimeTestSupport.Active(current, state));
        Assert.Equal((AutomaticUpdateStatus)expected, await fixture.UpdateAsync("first"));
        Assert.False(File.Exists(fixture.PayloadPath("first", "2.0")));
        Assert.Equal(0, fixture.ManifestReads);
        RuntimeTestSupport.Stopped(current);
        Assert.Equal(AutomaticUpdateStatus.Updated, await fixture.UpdateAsync("first"));
    }

    [Fact]
    public async Task RecommendationChangedWhileCheckingTheSignedManifestDefersApply()
    {
        using var fixture = new Fixture();
        await fixture.InstallAsync("first");
        fixture.ManifestRead = () =>
        {
            if (fixture.ManifestReads == 2) fixture.Recommended = "3.0";
        };
        Assert.Equal(AutomaticUpdateStatus.RecommendationChanged, await fixture.UpdateAsync("first"));
        Assert.False(Directory.Exists(Path.GetDirectoryName(fixture.PayloadPath("first", "2.0"))));
        Assert.Equal("1.0", await File.ReadAllTextAsync(fixture.PayloadPath("first", "1.0")));
        Assert.Equal(AutomaticUpdateStatus.Updated, await fixture.UpdateAsync("first", version: "3.0"));
    }

    [Fact]
    public async Task TrackLeaseAndServiceConfigurationDeferWithoutDownloading()
    {
        using var fixture = new Fixture();
        var first = await fixture.InstallAsync("first");
        using (RuntimeServiceState.Lock(first))
            Assert.Equal(AutomaticUpdateStatus.Transition, await fixture.UpdateAsync("first"));
        await fixture.ConfigureServiceAsync();
        Assert.Equal(AutomaticUpdateStatus.Service, await fixture.UpdateAsync("first"));
        Assert.Equal(0, fixture.CatalogReads);
        Assert.False(File.Exists(fixture.PayloadPath("first", "2.0")));
    }

    [Fact]
    public async Task BusyCatalogTrustLeaseDefersWithoutWaitingUnderInstallationLease()
    {
        using var fixture = new Fixture();
        await fixture.InstallAsync("first");
        var path = await fixture.CatalogLockPathAsync("first", "2.0");
        SingleInstanceLock? busy = null;
        fixture.ManifestRead = () => busy ??= SingleInstanceLock.Acquire(path);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            Assert.Equal(AutomaticUpdateStatus.Transition, await fixture.UpdateAsync("first", token: deadline.Token));
            Assert.False(deadline.IsCancellationRequested);
            Assert.False(File.Exists(fixture.PayloadPath("first", "2.0")));
        }
        finally { busy?.Dispose(); }
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task RetryBudgetPersistsAcrossEngineInstances(HttpStatusCode failure)
    {
        using var fixture = new Fixture { SignatureStatus = failure, InvalidSignature = failure == HttpStatusCode.OK };
        await fixture.InstallAsync("first");
        if (failure == HttpStatusCode.InternalServerError)
        {
            for (var attempt = 1; attempt < LauncherEngine.AutomaticUpdateAttemptLimit; ++attempt)
                Assert.Equal(AutomaticUpdateStatus.RetryPending, await fixture.UpdateAsync("first"));
        }
        Assert.Equal(AutomaticUpdateStatus.Stopped, await fixture.UpdateAsync("first"));
        var requests = fixture.ManifestReads;
        Assert.Equal(failure == HttpStatusCode.InternalServerError ? LauncherEngine.AutomaticUpdateAttemptLimit : 1, requests);
        fixture.InvalidSignature = false;
        fixture.SignatureStatus = HttpStatusCode.OK;
        Assert.Equal(AutomaticUpdateStatus.Stopped, await fixture.UpdateAsync("first"));
        Assert.Equal(requests, fixture.ManifestReads);
        Assert.False(File.Exists(fixture.PayloadPath("first", "2.0")));
    }

    [Fact]
    public async Task CancellationDuringApplyKeepsThePreviousInstallationAndRollsBackTheTarget()
    {
        using var fixture = new Fixture();
        await fixture.InstallAsync("first");
        using var cancellation = new CancellationTokenSource();
        Assert.Equal(AutomaticUpdateStatus.Cancelled, await fixture.UpdateAsync("first", progress: value =>
        {
            if (value is { Stage: "Manifest", Percent: 80 }) cancellation.Cancel();
        }, token: cancellation.Token));
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal("1.0", await File.ReadAllTextAsync(fixture.PayloadPath("first", "1.0")));
        Assert.False(File.Exists(fixture.PayloadPath("first", "2.0")));
        Assert.Equal(AutomaticUpdateStatus.Stopped, await fixture.UpdateAsync("first"));
    }

    [Fact]
    public async Task RateLimitCooldownPersistsWithoutConsumingAnotherAttempt()
    {
        using var fixture = new Fixture { SignatureStatus = HttpStatusCode.TooManyRequests };
        await fixture.InstallAsync("first");
        Assert.Equal(AutomaticUpdateStatus.RetryPending, await fixture.UpdateAsync("first"));
        Assert.Equal(AutomaticUpdateStatus.RetryPending, await fixture.UpdateAsync("first"));
        Assert.Equal(1, fixture.ManifestReads);
    }

    [Fact]
    public async Task RequestTimeoutWithLiveOperationTokenUsesTheBoundedRetryBudget()
    {
        using var fixture = new Fixture { SignatureTimeout = true };
        await fixture.InstallAsync("first");
        using var operation = new CancellationTokenSource();
        Assert.Equal(AutomaticUpdateStatus.RetryPending, await fixture.UpdateAsync("first", token: operation.Token));
        Assert.Equal(AutomaticUpdateStatus.RetryPending, await fixture.UpdateAsync("first", token: operation.Token));
        Assert.Equal(AutomaticUpdateStatus.Stopped, await fixture.UpdateAsync("first", token: operation.Token));
        Assert.False(operation.IsCancellationRequested);
        Assert.Equal(AutomaticUpdateStatus.Stopped, await fixture.UpdateAsync("first", token: operation.Token));
        Assert.Equal(3, fixture.ManifestReads);
    }

    [Fact]
    public async Task MalformedSignatureStopsTheCandidateAcrossProcessLifetimes()
    {
        using var fixture = new Fixture { MalformedSignature = true };
        await fixture.InstallAsync("first");
        Assert.Equal(AutomaticUpdateStatus.Stopped, await fixture.UpdateAsync("first"));
        fixture.MalformedSignature = false;
        Assert.Equal(AutomaticUpdateStatus.Stopped, await fixture.UpdateAsync("first"));
        Assert.Equal(1, fixture.ManifestReads);
        Assert.False(File.Exists(fixture.PayloadPath("first", "2.0")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OptionalZipUnavailableOrOverBudgetDoesNotStopTheUpdate(bool overBudget)
    {
        using var fixture = new Fixture();
        await fixture.InstallAsync("first");
        await fixture.ConfigureOptionalZipAsync(overBudget);

        Assert.Equal(AutomaticUpdateStatus.Updated, await fixture.UpdateAsync("first"));
        Assert.Equal("2.0", await File.ReadAllTextAsync(fixture.PayloadPath("first", "2.0")));
        Assert.Equal(new[] { "optional-zip" }, (await fixture.ReadInstallStateAsync("first", "2.0")).SkippedOptionalPackages);
        Assert.Equal(overBudget ? 0 : 1, fixture.ZipReads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RequiredFileFailureOrOptionalZipAuthorizationFailureStopsTheCandidate(bool optionalZipDenied)
    {
        using var fixture = new Fixture();
        await fixture.InstallAsync("first");
        if (optionalZipDenied)
        {
            await fixture.ConfigureOptionalZipAsync(overBudget: false);
            fixture.ZipStatus = HttpStatusCode.Forbidden;
        }
        else fixture.PayloadStatus = HttpStatusCode.NotFound;

        Assert.Equal(AutomaticUpdateStatus.Stopped, await fixture.UpdateAsync("first"));
        Assert.False(File.Exists(fixture.PayloadPath("first", "2.0")));
        var manifestReads = fixture.ManifestReads;
        Assert.Equal(AutomaticUpdateStatus.Stopped, await fixture.UpdateAsync("first"));
        Assert.Equal(manifestReads, fixture.ManifestReads);
        Assert.Equal("1.0", await File.ReadAllTextAsync(fixture.PayloadPath("first", "1.0")));
    }

    [Theory]
    [InlineData("manifest")]
    [InlineData("signature")]
    [InlineData("payload")]
    public async Task StalledResponseBodyReleasesTrackAndInstallLeases(string endpoint)
    {
        using var fixture = new Fixture { StalledResponse = endpoint };
        var installed = await fixture.InstallAsync("first");
        using var operation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Assert.Equal(AutomaticUpdateStatus.RetryPending, await fixture.UpdateAsync("first", token: operation.Token));
        Assert.False(operation.IsCancellationRequested);
        using (RuntimeServiceState.Lock(installed))
        using (InstallationMutationLease.AcquireMaintenance(installed))
            Assert.Equal("1.0", await File.ReadAllTextAsync(fixture.PayloadPath("first", "1.0")));
        Assert.False(File.Exists(fixture.PayloadPath("first", "2.0")));
        fixture.StalledResponse = null;
        Assert.Equal(AutomaticUpdateStatus.Updated, await fixture.UpdateAsync("first", token: operation.Token));
    }

    private sealed class Fixture : IDisposable
    {
        private const string Origin = "https://update.example.test";
        private const string KeyId = "fixture";
        private const string Platform = "windows-x64";
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly string _root = Directory.CreateTempSubdirectory("uedt-auto-").FullName;
        private string ConfigPath => Path.Combine(_root, "launcher.json");
        internal int CatalogReads { get; private set; }
        internal int ManifestReads { get; private set; }
        internal int ZipReads { get; private set; }
        internal string Recommended { get; set; } = "2.0";
        internal Action? ManifestRead { get; set; }
        internal bool InvalidSignature { get; set; }
        internal bool MalformedSignature { get; set; }
        internal bool SignatureTimeout { get; set; }
        internal string? StalledResponse { get; set; }
        internal HttpStatusCode SignatureStatus { get; set; } = HttpStatusCode.OK;
        internal HttpStatusCode ZipStatus { get; set; } = HttpStatusCode.NotFound;
        internal HttpStatusCode PayloadStatus { get; set; } = HttpStatusCode.OK;

        internal Fixture()
        {
            var keyPath = Path.Combine(_root, "signing.pem");
            File.WriteAllText(keyPath, _key.ExportSubjectPublicKeyInfoPem());
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(new LauncherConfig
            {
                SchemaVersion = 3, DistributionServerUrl = Origin, TargetPlatform = Platform,
                RequireSignedManifests = true, ManifestPublicKeyPath = keyPath, HttpTimeoutSeconds = 10,
                Security = new() { CredentialName = "fixture", TrustedSigningKeys = [new() { KeyId = KeyId, PublicKeyPath = keyPath }] }
            }, JsonFiles.Options));
        }

        private static ReleaseSelection Selection(string projectId, string version) => new(projectId, "prod", "stable", Platform, version);

        private async Task<LauncherConfig> LoadAsync(string projectId)
        {
            var config = await LauncherPaths.LoadResolvedAsync(ConfigPath, readOnly: true);
            config.ProjectId = projectId;
            return config;
        }

        internal async Task<LauncherConfig> InstallAsync(string projectId)
        {
            var config = await LoadAsync(projectId);
            VersionedReleasePaths.Bind(config, Selection(projectId, "1.0"));
            Directory.CreateDirectory(config.InstallDir);
            await File.WriteAllTextAsync(Path.Combine(config.InstallDir, "game.exe"), "1.0");
            await JsonFiles.WriteAsync(config.InstalledManifestPath, Manifest(projectId, "1.0"));
            await JsonFiles.WriteAsync(config.InstallStatePath, new InstallState
            {
                Version = "1.0", Channel = "stable", Environment = "prod", Platform = Platform,
                ManifestSha256 = ResumeCache.Digest(JsonSerializer.Serialize(Manifest(projectId, "1.0"), JsonFiles.Options))
            });
            RuntimeTestSupport.Stopped(config);
            return config;
        }

        internal string PayloadPath(string projectId, string version) =>
            Path.Combine(_root, "app", Selection(projectId, version).ReleaseId.Replace('/', Path.DirectorySeparatorChar), "game.exe");

        internal async Task<string> CatalogLockPathAsync(string projectId, string version)
        {
            var config = await LoadAsync(projectId);
            VersionedReleasePaths.Bind(config, Selection(projectId, version));
            return Path.Combine(Path.GetDirectoryName(CatalogTrustManager.TrustPath(config))!, "catalog-trust.lock");
        }

        internal async Task ConfigureServiceAsync()
        {
            var config = await JsonFiles.ReadAsync<LauncherConfig>(ConfigPath);
            config.ServiceMode = new();
            await JsonFiles.WriteAsync(ConfigPath, config);
        }

        internal async Task ConfigureOptionalZipAsync(bool overBudget)
        {
            var config = await JsonFiles.ReadAsync<LauncherConfig>(ConfigPath);
            config.Packages = [new LauncherPackage
            {
                Id = "optional-zip", Format = "zip", Url = $"{Origin}/first/2.0/optional.zip",
                Size = 10, Sha256 = new string('a', 64), Required = false
            }];
            if (overBudget) config.Security.MaxTotalDownloadBytes = 10;
            await JsonFiles.WriteAsync(ConfigPath, config);
        }

        internal async Task<InstallState> ReadInstallStateAsync(string projectId, string version)
        {
            var config = await LoadAsync(projectId);
            VersionedReleasePaths.Bind(config, Selection(projectId, version));
            return await JsonFiles.ReadAsync<InstallState>(config.InstallStatePath);
        }

        internal async Task<AutomaticUpdateStatus> UpdateAsync(string projectId, Func<bool>? enabled = null,
            string version = "2.0", Action<LauncherProgress>? progress = null, CancellationToken token = default)
        {
            using var http = new HttpClient(new Transport(this));
            using var engine = new LauncherEngine(await LoadAsync(projectId), progress, null, false, http);
            engine.SupervisorStarted = process =>
            {
                process.Dispose();
                Assert.Fail("Automatic update started a process.");
            };
            return await engine.RunAutomaticUpdateAsync(Selection(projectId, version), enabled ?? (() => true), token);
        }

        private static LauncherManifest Manifest(string projectId, string version) => new()
        {
            AppId = projectId, Platform = Platform, Version = version, EntryPoint = "game.exe",
            Files = [new() { Path = "game.exe", Size = Encoding.UTF8.GetByteCount(version),
                Url = $"{Origin}/{projectId}/{version}/payload",
                Sha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version))) }]
        };

        private string Sign(string contents) => Convert.ToBase64String(_key.SignData(Encoding.UTF8.GetBytes(contents), HashAlgorithmName.SHA256));

        private sealed class Transport(Fixture fixture) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/api/v1/catalog")
                {
                    var now = DateTimeOffset.UtcNow;
                    var signed = JsonSerializer.Serialize(new DistributionCatalog
                    {
                        SchemaVersion = 2, Sequence = ++fixture.CatalogReads, SelectionPolicy = CatalogRecommendation.ExplicitPolicy,
                        IssuedAtUtc = now.ToString("O"), ExpiresAtUtc = now.AddHours(1).ToString("O"),
                        Projects = new[] { "first", "other", "new-app" }.Select(projectId => new DistributionProject
                        {
                            ProjectId = projectId,
                            Releases = new[] { "1.0", "2.0", "3.0" }.Select(version => new DistributionRelease
                            {
                                Version = version, Platform = Platform, IsLatest = version == fixture.Recommended,
                                ManifestUrl = $"{Origin}/{projectId}/{version}/manifest",
                                ManifestSignatureUrl = $"{Origin}/{projectId}/{version}/signature"
                            }).ToList()
                        }).ToList()
                    }, JsonFiles.Options);
                    var signature = JsonSerializer.Serialize(new DetachedSignatureEnvelope
                    {
                        KeyId = KeyId, Signature = fixture.Sign(signed)
                    }, JsonFiles.Options);
                    return Ok(JsonSerializer.Serialize(new DistributionEnvelope(
                        Convert.ToBase64String(Encoding.UTF8.GetBytes(signed)), signature), JsonFiles.Options));
                }
                var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var manifest = JsonSerializer.Serialize(Manifest(parts[0], parts[1]), JsonFiles.Options);
                if (parts[2] == "signature" && fixture.SignatureTimeout)
                    return Task.FromException<HttpResponseMessage>(new OperationCanceledException());
                if (parts[2] == "signature" && fixture.SignatureStatus != HttpStatusCode.OK)
                {
                    var failure = new HttpResponseMessage(fixture.SignatureStatus);
                    if (fixture.SignatureStatus == HttpStatusCode.TooManyRequests)
                        failure.Headers.RetryAfter = new(TimeSpan.FromHours(1));
                    return Task.FromResult(failure);
                }
                switch (parts[2])
                {
                    case "manifest":
                        ++fixture.ManifestReads;
                        fixture.ManifestRead?.Invoke();
                        return Reply("manifest", manifest);
                    case "signature":
                        return Reply("signature", fixture.MalformedSignature ? "%%%invalid-base64%%%" :
                            fixture.InvalidSignature ? fixture.Sign("different contents") : fixture.Sign(manifest));
                    case "payload":
                        return fixture.PayloadStatus == HttpStatusCode.OK
                            ? Reply("payload", parts[1])
                            : Task.FromResult(new HttpResponseMessage(fixture.PayloadStatus));
                    case "optional.zip":
                        ++fixture.ZipReads;
                        return Task.FromResult(new HttpResponseMessage(fixture.ZipStatus));
                    default:
                        throw new InvalidOperationException($"Unexpected fixture request {path}");
                }
            }

            private static Task<HttpResponseMessage> Ok(string content) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) });

            private Task<HttpResponseMessage> Reply(string endpoint, string content) =>
                fixture.StalledResponse == endpoint && (endpoint == "payload" || fixture.ManifestReads == 2)
                    ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledBody()) })
                    : Ok(content);
        }

        private sealed class StalledBody : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => throw new NotSupportedException();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) =>
                ReadAsync(buffer.AsMemory(offset, count), token).AsTask();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 0;
            }
        }

        public void Dispose()
        {
            _key.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }
}
