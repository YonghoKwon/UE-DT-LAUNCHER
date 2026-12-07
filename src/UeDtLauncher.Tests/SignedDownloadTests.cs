using System.Net;
using System.IO.Pipelines;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

public class SignedDownloadTests
{
    [Fact]
    public async Task ManifestDownload_RequiredWithoutSignatureConfig_IsRejected()
    {
        var config = new LauncherConfig
        {
            ManifestUrl = "https://updates.example.com/manifest.json",
            RequireSignedManifests = true
        };
        using var http = HttpReturning(ValidManifestJson());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ManifestDownloader.DownloadAsync(config, http));
    }

    [Fact]
    public async Task CatalogDownload_RequiredWithoutSignatureConfig_IsRejected()
    {
        var config = new LauncherConfig
        {
            CatalogUrl = "https://updates.example.com/catalog.json",
            RequireSignedManifests = true
        };
        using var http = HttpReturning(JsonSerializer.Serialize(new DistributionCatalog(), JsonFiles.Options));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CatalogResolver.DownloadCatalogAsync(config, http));
    }

    [Fact]
    public async Task CatalogDownload_WithValidSignature_IsAccepted()
    {
        using var temp = new TempDirectory();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKeyPath = Path.Combine(temp.Path, "public.pem");
        await File.WriteAllTextAsync(publicKeyPath, key.ExportSubjectPublicKeyInfoPem());
        var json = JsonSerializer.Serialize(new DistributionCatalog(), JsonFiles.Options);
        var signature = Convert.ToBase64String(
            key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256));
        var config = new LauncherConfig
        {
            CatalogUrl = "https://updates.example.com/catalog.json",
            CatalogSignatureUrl = "https://updates.example.com/catalog.json.sig",
            CatalogPublicKeyPath = publicKeyPath,
            RequireSignedManifests = true
        };
        using var http = HttpReturning(json, signature);

        var catalog = await CatalogResolver.DownloadCatalogAsync(config, http);

        Assert.NotNull(catalog);
    }

    [Fact]
    public async Task ConcurrentSignedCatalogDownloadsShareTrustLeaseAndStillRejectReplay()
    {
        using var temp = new TempDirectory();
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var keyPath = Path.Combine(temp.Path, "public.pem");
        await File.WriteAllTextAsync(keyPath, key.ExportSubjectPublicKeyInfoPem());
        var initialRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInitial = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var laterRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCatalog = Encode(10);
        var nextCatalog = Encode(11);
        using var first = new HttpClient(new StubHandler(async (request, token) =>
        {
            if (!IsSignature(request))
            {
                initialRequest.SetResult();
                await releaseInitial.Task.WaitAsync(token);
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(IsSignature(request) ? firstCatalog.Signature : firstCatalog.Json) };
        }));
        using var next = new HttpClient(new StubHandler((request, _) =>
        {
            laterRequest.TrySetResult();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(IsSignature(request) ? nextCatalog.Signature : nextCatalog.Json)
            });
        }));
        var initial = CatalogResolver.DownloadCatalogAsync(Config(), first, cancellationToken: deadline.Token);
        try
        {
            await initialRequest.Task.WaitAsync(deadline.Token);
            using var cancel = new CancellationTokenSource();
            var cancelled = CatalogResolver.DownloadCatalogAsync(Config(), next, cancellationToken: cancel.Token);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            var following = CatalogResolver.DownloadCatalogAsync(Config(), next, cancellationToken: deadline.Token);
            Assert.False(laterRequest.Task.IsCompleted);
            releaseInitial.SetResult();
            Assert.Equal(10, (await initial).Sequence);
            Assert.Equal(11, (await following).Sequence);
        }
        finally { releaseInitial.TrySetResult(); }

        using var replay = HttpReturning(firstCatalog.Json, firstCatalog.Signature);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => CatalogResolver.DownloadCatalogAsync(Config(), replay));
        Assert.Contains("Catalog replay detected", error.Message);
        var trust = await JsonFiles.ReadAsync<CatalogTrustState>(Path.Combine(temp.Path, "catalog-trust.json"));
        Assert.Equal(11, trust.HighestSequenceByCatalog[Config().CatalogUrl!]);

        LauncherConfig Config() => new()
        {
            SchemaVersion = 2, RequireSignedManifests = true, CatalogPublicKeyPath = keyPath,
            CatalogUrl = "https://updates.example.com/catalog.json",
            CatalogSignatureUrl = "https://updates.example.com/catalog.json.sig",
            InstallStatePath = Path.Combine(temp.Path, "install-state.json")
        };
        (string Json, string Signature) Encode(long sequence)
        {
            var json = JsonSerializer.Serialize(new DistributionCatalog
            {
                SchemaVersion = 2, Sequence = sequence, IssuedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1).ToString("O")
            }, JsonFiles.Options);
            return (json, Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256)));
        }
    }

    private static bool IsSignature(HttpRequestMessage request) =>
        request.RequestUri!.AbsolutePath.EndsWith(".sig", StringComparison.Ordinal);

    [Theory]
    [InlineData("headers", false)]
    [InlineData("catalog", false)]
    [InlineData("signature", false)]
    [InlineData("catalog", true)]
    public async Task StalledCatalogReleasesLeaseOnDeadlineOrCallerCancellation(string stage, bool cancelCaller)
    {
        using var temp = new TempDirectory();
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(watchdog.Token);
        var clock = new ControlledTimerClock();
        var config = FreshCatalogConfig(temp.Path);
        if (stage == "signature") config.CatalogSignatureUrl = config.CatalogUrl + ".sig";
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipe = new Pipe();
        using var client = new HttpClient(new StubHandler(async (request, token) =>
        {
            if (stage == "signature" && !IsSignature(request))
                return new(HttpStatusCode.OK) { Content = new StringContent(CatalogJson(10)) };
            received.SetResult();
            if (stage == "headers") await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new(HttpStatusCode.OK) { Content = new StreamContent(pipe.Reader.AsStream()) };
        }));
        var reading = CatalogResolver.DownloadCatalogAsync(config, client, cancellationToken: caller.Token, timeProvider: clock);
        try
        {
            await received.Task.WaitAsync(watchdog.Token);
            if (cancelCaller)
            {
                caller.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading);
            }
            else
            {
                var timeout = stage == "headers"
                    ? CatalogTrustManager.ReadBudget(config) : SecureHttpClientFactory.RequestTimeout(config);
                await clock.FireNextAsync(timeout, watchdog.Token);
                var error = await Assert.ThrowsAsync<CatalogTimeoutException>(() => reading);
                var diagnostic = DoctorPresentation.Failure("catalog-online", error, "client");
                Assert.Equal("timeout", diagnostic.Code);
                Assert.Contains(stage == "headers" ? "연결" : "본문", diagnostic.Message);
            }
            Assert.False(config.CatalogAuthenticated);
            Assert.False(File.Exists(Path.Combine(temp.Path, "catalog-trust.json")));
            using var next = HttpReturning(CatalogJson(11));
            Assert.Equal(11, (await CatalogResolver.DownloadCatalogAsync(FreshCatalogConfig(temp.Path), next,
                cancellationToken: watchdog.Token)).Sequence);
        }
        finally { await pipe.Writer.CompleteAsync(); }
    }

    [Fact]
    public async Task AnotherCatalogCanWaitThroughTheFullRateLimitBudget()
    {
        using var temp = new TempDirectory();
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var clock = new ControlledTimerClock();
        var retrying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sends = 0;
        using var first = new HttpClient(new DistributionReadRetryHandler(new(timeProvider: clock),
            new StubHandler(async (_, token) =>
            {
                if (++sends == 1)
                    return new(HttpStatusCode.TooManyRequests)
                    {
                        Headers = { RetryAfter = new RetryConditionHeaderValue(DistributionReadRetry.RequestWaitBudget) }
                    };
                retrying.SetResult();
                await release.Task.WaitAsync(token);
                return new(HttpStatusCode.OK) { Content = new StringContent(CatalogJson(10)) };
            }))) { Timeout = Timeout.InfiniteTimeSpan };
        using var second = HttpReturning(CatalogJson(11));
        var initial = CatalogResolver.DownloadCatalogAsync(FreshCatalogConfig(temp.Path), first,
            cancellationToken: watchdog.Token, timeProvider: clock);
        var following = CatalogResolver.DownloadCatalogAsync(FreshCatalogConfig(temp.Path), second,
            cancellationToken: watchdog.Token, timeProvider: clock);
        try
        {
            await clock.FireNextAsync(DistributionReadRetry.RequestWaitBudget, watchdog.Token);
            await retrying.Task.WaitAsync(watchdog.Token);
            var poll = TimeSpan.FromMilliseconds(25);
            await clock.FireNextAsync(poll, watchdog.Token);
            // Let the waiting operation observe that 180 seconds elapsed while the lease is still held.
            while (!following.IsCompleted && !clock.HasActiveTimer(poll))
                await Task.Delay(1, watchdog.Token);
            Assert.False(following.IsCompleted);
            release.SetResult();
            Assert.Equal(10, (await initial).Sequence);
            await clock.FireNextAsync(poll, watchdog.Token);
            Assert.Equal(11, (await following).Sequence);
            Assert.Equal(2, sends);
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public async Task CatalogLeaseWaitTimeoutReportsItsOwnReason()
    {
        using var temp = new TempDirectory();
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var config = FreshCatalogConfig(temp.Path);
        var clock = new ControlledTimerClock();
        var wait = CatalogTrustManager.ReadBudget(config) + TimeSpan.FromSeconds(1);
        using var advance = new CancellationTokenSource(wait, clock);
        using var held = SingleInstanceLock.Acquire(Path.Combine(temp.Path, "catalog-trust.lock"));
        using var http = new HttpClient(new StubHandler((_, _) => throw new InvalidOperationException("The lease is still held.")));
        var pending = CatalogResolver.DownloadCatalogAsync(config, http, cancellationToken: watchdog.Token, timeProvider: clock);
        await clock.FireNextAsync(wait, watchdog.Token);
        await clock.FireNextAsync(TimeSpan.FromMilliseconds(25), watchdog.Token);
        var error = await Assert.ThrowsAsync<CatalogTimeoutException>(() => pending);
        Assert.Contains("기다리다", DoctorPresentation.Failure("catalog-online", error, "client").Message);
    }

    private static LauncherConfig FreshCatalogConfig(string root) => new()
    {
        SchemaVersion = 2, CatalogUrl = "https://updates.example.com/catalog.json",
        InstallStatePath = Path.Combine(root, "install-state.json"), RequireSignedManifests = false
    };

    private static string CatalogJson(long sequence) => JsonSerializer.Serialize(new DistributionCatalog
    {
        SchemaVersion = 2, Sequence = sequence, IssuedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
        ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1).ToString("O")
    }, JsonFiles.Options);

    private static HttpClient HttpReturning(string json, string? signature = null) =>
        new(new StubHandler((request, _) =>
        {
            var content = IsSignature(request) ? signature ?? string.Empty : json;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(content, Encoding.UTF8)
            });
        }));

    private static string ValidManifestJson() =>
        JsonSerializer.Serialize(
            new LauncherManifest
            {
                EntryPoint = "app.exe",
                Files =
                {
                    new ManifestFile
                    {
                        Path = "app.exe",
                        Sha256 = new string('a', 64),
                        Size = 1
                    }
                }
            },
            JsonFiles.Options);

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            responseFactory(request, cancellationToken);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "uedt-signed-download-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
