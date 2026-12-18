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
    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task CatalogRetriesOnlyWithinItsBusyAttemptLimit(int busyResponses)
    {
        var requests = 0;
        var waits = new List<string>();
        var clock = new ControlledTimerClock();
        using var http = new HttpClient(new StubHandler((_, _) =>
        {
            var response = ++requests <= busyResponses
                ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new DistributionCatalog(), JsonFiles.Options))
                };
            return Task.FromResult(response);
        }));
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var pending = CatalogResolver.DownloadCatalogAsync(
            new LauncherConfig { CatalogUrl = "https://updates.example.com/catalog.json" }, http,
            (stage, message, _) => { if (stage == CatalogResolver.BusyWaitStage) waits.Add(message); },
            watchdog.Token, timeProvider: clock, retryUnavailable: true);
        for (var retry = 0; retry < Math.Min(busyResponses, 3); retry++)
        {
            var minimum = TimeSpan.FromSeconds(1 << retry);
            var maximum = minimum + TimeSpan.FromMilliseconds(400);
            while (clock.ActiveTimer(minimum, maximum) is null) await Task.Delay(1, watchdog.Token);
            clock.Advance(maximum);
        }
        if (busyResponses == 4)
        {
            var error = await Assert.ThrowsAsync<HttpStatusFailureException>(() => pending);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
        }
        else Assert.NotNull(await pending);
        Assert.Equal(Math.Min(busyResponses + 1, 4), requests);
        Assert.Equal(Math.Min(busyResponses, 3), waits.Count);
    }

    [Theory]
    [InlineData(6, false)]
    [InlineData(6, true)]
    [InlineData(30, false)]
    public async Task BusyCatalogHonorsRetryAfterWithinBudgetAndCancelsDuringWait(int seconds, bool cancel)
    {
        var clock = new ControlledTimerClock();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var requests = 0;
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(++requests == 1
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds)) }
            }
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new DistributionCatalog(), JsonFiles.Options))
            })));
        var pending = CatalogResolver.DownloadCatalogAsync(
            new LauncherConfig { CatalogUrl = "https://updates.example.com/catalog.json" }, http,
            cancellationToken: stop.Token, timeProvider: clock, retryUnavailable: true);
        if (seconds > 15)
        {
            var error = await Assert.ThrowsAsync<HttpStatusFailureException>(() => pending);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, error.StatusCode);
            Assert.Equal(1, requests);
        }
        else if (cancel)
        {
            Assert.NotNull(clock.ActiveTimer(TimeSpan.FromSeconds(seconds), TimeSpan.FromMilliseconds(seconds * 1000 + 400)));
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
            Assert.Equal(1, requests);
        }
        else
        {
            clock.Advance(TimeSpan.FromSeconds(seconds - 1));
            Assert.Equal(1, requests);
            Assert.NotNull(clock.ActiveTimer(TimeSpan.FromSeconds(seconds), TimeSpan.FromMilliseconds(seconds * 1000 + 400)));
            clock.Advance(TimeSpan.FromMilliseconds(1400));
            Assert.NotNull(await pending);
            Assert.Equal(2, requests);
        }
    }

    [Fact]
    public async Task CatalogServerOneSecondMinimumStillSpreadsIncreasingRetryDelays()
    {
        var delays = new[] { new HashSet<TimeSpan>(), new HashSet<TimeSpan>(), new HashSet<TimeSpan>() };
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        for (var client = 0; client < 8; client++)
        {
            var clock = new ControlledTimerClock();
            using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                {
                    Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1)) }
                })));
            var pending = CatalogResolver.DownloadCatalogAsync(
                new LauncherConfig { CatalogUrl = "https://updates.example.com/catalog.json" }, http,
                cancellationToken: watchdog.Token, timeProvider: clock, retryUnavailable: true);
            for (var retry = 0; retry < delays.Length; retry++)
            {
                var minimum = TimeSpan.FromSeconds(1 << retry);
                var maximum = minimum + TimeSpan.FromMilliseconds(400);
                TimeSpan? observed;
                while ((observed = clock.ActiveTimer(minimum, maximum)) is null) await Task.Delay(1, watchdog.Token);
                delays[retry].Add(observed.Value);
                clock.Advance(maximum);
            }
            await Assert.ThrowsAsync<HttpStatusFailureException>(() => pending);
        }
        Assert.All(delays, times => Assert.True(times.Count > 1));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.OK)]
    public async Task CatalogDoesNotRetryAuthenticationMissingOrMalformedResponses(HttpStatusCode status)
    {
        var requests = 0;
        using var http = new HttpClient(new StubHandler((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("{") });
        }));
        var config = new LauncherConfig { CatalogUrl = "https://updates.example.com/catalog.json" };
        var lookup = CatalogResolver.DownloadCatalogAsync(config, http, retryUnavailable: true);
        if (status == HttpStatusCode.OK) await Assert.ThrowsAnyAsync<JsonException>(() => lookup);
        else Assert.Equal(status, (await Assert.ThrowsAsync<HttpRequestException>(() => lookup)).StatusCode);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task CatalogDoesNotRetryAnInvalidSignature()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var temp = new TempDirectory();
        var publicKey = Path.Combine(temp.Path, "public.pem");
        await File.WriteAllTextAsync(publicKey, key.ExportSubjectPublicKeyInfoPem());
        var requests = new List<string>();
        var invalidSignature = Convert.ToBase64String(key.SignData("different content"u8.ToArray(), HashAlgorithmName.SHA256));
        using var http = new HttpClient(new StubHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            requests.Add(path);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(path.EndsWith(".sig", StringComparison.Ordinal)
                    ? invalidSignature : JsonSerializer.Serialize(new DistributionCatalog(), JsonFiles.Options))
            });
        }));
        var config = new LauncherConfig
        {
            CatalogUrl = "https://updates.example.com/catalog.json",
            CatalogSignatureUrl = "https://updates.example.com/catalog.json.sig",
            CatalogPublicKeyPath = publicKey,
            RequireSignedManifests = true
        };
        await Assert.ThrowsAnyAsync<CryptographicException>(() => CatalogResolver.DownloadCatalogAsync(config, http, retryUnavailable: true));
        Assert.Equal(new[] { "/catalog.json", "/catalog.json.sig" }, requests);
    }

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

        var beforeVerification = await File.ReadAllBytesAsync(Path.Combine(temp.Path, "catalog-trust.json"));
        var newer = Encode(12);
        using var verification = HttpReturning(newer.Json, newer.Signature);
        Assert.Equal(12, (await CatalogResolver.DownloadCatalogAsync(Config(), verification, recordTrust: false)).Sequence);
        Assert.Equal(beforeVerification, await File.ReadAllBytesAsync(Path.Combine(temp.Path, "catalog-trust.json")));
        using var older = HttpReturning(firstCatalog.Json, firstCatalog.Signature);
        await Assert.ThrowsAsync<InvalidDataException>(() => CatalogResolver.DownloadCatalogAsync(Config(), older, recordTrust: false));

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
    public async Task SlowRateLimitedHeadersLeaveTimeForTheCatalogAndItsWaiter()
    {
        using var temp = new TempDirectory();
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var clock = new ControlledTimerClock();
        var start = clock.GetTimestamp();
        var header = TimeSpan.FromSeconds(9);
        var retryAfter = TimeSpan.FromSeconds(44);
        var poll = TimeSpan.FromMilliseconds(25);
        var sends = 0;
        var followerSent = false;
        LauncherConfig Config()
        {
            var config = FreshCatalogConfig(temp.Path);
            config.HttpTimeoutSeconds = 10;
            return config;
        }
        using var first = new HttpClient(new DistributionReadRetryHandler(new(timeProvider: clock),
            new StubHandler(async (_, token) =>
            {
                var attempt = ++sends;
                await Task.Delay(header, clock, token);
                return attempt <= 4
                    ? new(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new RetryConditionHeaderValue(retryAfter) } }
                    : new(HttpStatusCode.OK) { Content = new StringContent(CatalogJson(10)) };
            }))) { Timeout = Timeout.InfiniteTimeSpan };
        using var second = new HttpClient(new StubHandler((_, _) =>
        {
            Volatile.Write(ref followerSent, true);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(CatalogJson(11)) });
        }));
        var initial = CatalogResolver.DownloadCatalogAsync(Config(), first, cancellationToken: watchdog.Token, timeProvider: clock);
        var following = CatalogResolver.DownloadCatalogAsync(Config(), second, cancellationToken: watchdog.Token, timeProvider: clock);
        try
        {
            for (var i = 0; i < 4; i++)
            {
                await AdvanceTimerAsync(header);
                await AdvanceTimerAsync(retryAfter);
            }
            // A real 210-second deadline would already have fired at this point.
            Assert.Equal(TimeSpan.FromSeconds(212), clock.GetElapsedTime(start));
            Assert.False(initial.IsCompleted);
            Assert.False(following.IsCompleted);
            Assert.False(Volatile.Read(ref followerSent));

            await AdvanceTimerAsync(header);
            Assert.Equal(10, (await initial.WaitAsync(watchdog.Token)).Sequence);
            Assert.Equal(TimeSpan.FromSeconds(221), clock.GetElapsedTime(start));
            while (!following.IsCompleted)
            {
                if (clock.HasActiveTimer(poll)) clock.Advance(poll);
                else await Task.Delay(1, watchdog.Token);
            }
            Assert.Equal(11, (await following).Sequence);
            Assert.Equal(5, sends);
        }
        finally { watchdog.Cancel(); }

        async Task AdvanceTimerAsync(TimeSpan duration)
        {
            while (!clock.HasActiveTimer(duration))
            {
                // Propagate a premature lease deadline immediately.
                if (initial.IsCompleted) await initial;
                await Task.Delay(1, watchdog.Token);
            }
            clock.Advance(duration);
        }
    }

    [Theory]
    [InlineData("none", false, 260)]
    [InlineData("bearer", true, 510)]
    [InlineData("request-signature-v1", false, 440)]
    public void CatalogHoldAndLeaseWaitBudgetsShareAllPermittedAttempts(string authentication, bool detached, int seconds)
    {
        var config = new LauncherConfig { HttpTimeoutSeconds = 10 };
        config.Security.AuthenticationMode = authentication;
        if (detached) config.CatalogSignatureUrl = "https://updates.example.com/catalog.sig";
        if (authentication == "request-signature-v1") config.DistributionServerUrl = "https://updates.example.com";
        Assert.Equal(TimeSpan.FromSeconds(seconds), CatalogTrustManager.ReadBudget(config));
        Assert.Equal(TimeSpan.FromSeconds(seconds + 1), CatalogTrustManager.LeaseWaitBudget(config));
    }

    [Fact]
    public async Task CatalogLeaseWaitTimeoutReportsItsOwnReason()
    {
        using var temp = new TempDirectory();
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var config = FreshCatalogConfig(temp.Path);
        var clock = new ControlledTimerClock();
        var wait = CatalogTrustManager.LeaseWaitBudget(config);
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
