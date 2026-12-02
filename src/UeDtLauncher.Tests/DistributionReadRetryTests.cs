using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Threading.Channels;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class DistributionReadRetryTests
{
    private static readonly Uri Origin = new("http://127.0.0.1:18500");

    [Fact]
    public async Task ChallengeAndFileLimitsUseFreshProofAndPreserveRange()
    {
        var clock = new RetryClock();
        var waits = new List<int>();
        var policy = new DistributionReadRetry(waits.Add, clock);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var config = LauncherConfigurationTemplates.Distribution(new(ServerUrl: Origin.AbsoluteUri, DeploymentMode: "portable"));
        var transport = new SignedTransport();
        using var http = new HttpClient(new DistributionReadRetryHandler(policy,
            new DeviceSignatureHandler(config, transport, new(1, "pc", key.ExportPkcs8PrivateKeyPem()))));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Origin, "/releases/file"));
        request.Headers.Range = new(15, null);

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);

        Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
        Assert.Equal(new[] { 3, 60 }, waits);
        Assert.Equal(3, transport.Challenges);
        Assert.Equal(new[] { "challenge-2", "challenge-3" }, transport.UsedChallenges);
        Assert.All(transport.Ranges, range => Assert.Equal("bytes=15-", range));
        Assert.NotEqual(transport.Proofs[0].Nonce, transport.Proofs[1].Nonce);
        Assert.True(response.RequestMessage!.Options.TryGetValue(RequestSignatures.ContextKey, out var final));
        Assert.Equal(transport.Proofs[1], final);
    }

    [Fact]
    public async Task MissingHeaderBacksOffAndStopsAfterFiveRetries()
    {
        var waits = new List<int>();
        var sent = 0;
        var policy = new DistributionReadRetry(waits.Add, new RetryClock());
        using var request = new HttpRequestMessage(HttpMethod.Head, Origin);
        var error = await Assert.ThrowsAsync<HttpStatusFailureException>(() => policy.SendAsync(request, (_, _) =>
        {
            sent++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        }, default));
        Assert.Equal("rate-limited", error.Code);
        Assert.Equal(6, sent);
        Assert.Equal(new[] { 1, 2, 4, 8, 16 }, waits);
    }

    [Fact]
    public async Task RetryAfterDateAndRequestBudgetAreEnforced()
    {
        var clock = new RetryClock();
        var waits = new List<int>();
        var policy = new DistributionReadRetry(waits.Add, clock);
        using var request = new HttpRequestMessage(HttpMethod.Get, Origin);
        var sent = 0;
        var error = await Assert.ThrowsAsync<HttpStatusFailureException>(() => policy.SendAsync(request, (_, _) =>
        {
            sent++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(clock.GetUtcNow().AddSeconds(91));
            return Task.FromResult(response);
        }, default));
        Assert.Equal(91, error.RetryAfterSeconds);
        Assert.Equal(2, sent);
        Assert.Equal(new[] { 91 }, waits);
    }

    [Fact]
    public async Task ConcurrentReadsShareOneWaitAndCancellationStopsOneReader()
    {
        var clock = new RetryClock(autoAdvance: false);
        var waits = new List<int>();
        var policy = new DistributionReadRetry(waits.Add, clock);
        using var first = new HttpRequestMessage(HttpMethod.Get, Origin);
        using var second = new HttpRequestMessage(HttpMethod.Get, Origin);
        using var cancellation = new CancellationTokenSource();
        var sent = 0;
        Task<HttpResponseMessage> Send(HttpRequestMessage _, CancellationToken __) =>
            Task.FromResult(Interlocked.Increment(ref sent) == 1 ? Limited(10) : new(HttpStatusCode.OK));

        var left = policy.SendAsync(first, Send, cancellation.Token);
        var firstTimer = await clock.NextTimer();
        var right = policy.SendAsync(second, Send, default);
        var secondTimer = await clock.NextTimer();
        Assert.Equal(1, sent);
        Assert.Equal(10, Assert.Single(waits));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => left);
        Assert.False(right.IsCompleted);
        Assert.Equal(firstTimer.Due, secondTimer.Due);
        clock.Fire(secondTimer);
        using var response = await right;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, sent);
    }

    [Fact]
    public async Task OperationWaitBudgetScalesAndResetsOnlyOnFileCompletion()
    {
        var policy = new DistributionReadRetry(timeProvider: new RetryClock());
        policy.SetFileCount(100_000);
        using var request = new HttpRequestMessage(HttpMethod.Get, Origin);
        async Task SendOneAsync()
        {
            var sent = 0;
            using var result = await policy.SendAsync(request, (_, _) => Task.FromResult(
                ++sent == 1 ? Limited(90) : new(HttpStatusCode.OK)), default);
        }

        for (var file = 0; file < 13; file++) await SendOneAsync();
        await Assert.ThrowsAsync<HttpStatusFailureException>(SendOneAsync);
        policy.FileCompleted();
        await SendOneAsync();
    }

    private static HttpResponseMessage Limited(int seconds) => new(HttpStatusCode.TooManyRequests)
    { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds)) } };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyPreparedPackagesResetOperationWaitBudget(bool stalled)
    {
        using var fixture = new ClientPerformanceTests.Fixture(1);
        var policy = new DistributionReadRetry(timeProvider: new RetryClock());
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, true))
            zip.CreateEntry("settings.txt");
        var archive = buffer.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(archive));
        for (var i = 0; i < 12; i++)
            fixture.Config.Packages.Add(new()
            {
                Id = $"pkg{i}", Url = $"https://updates.example.com/pkg{i}.zip",
                Size = archive.Length, Sha256 = hash, ExtractTo = $"settings/{i}", Format = "zip"
            });
        var seen = new HashSet<string>();
        using var http = new HttpClient(new DistributionReadRetryHandler(policy, new PackageTransport(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/manifest.json")
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(fixture.Manifest, options: JsonFiles.Options) };
            if (path == "/files/file0.bin")
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(fixture.Payloads["file0.bin"]) };
            return stalled || seen.Add(path) ? Limited(60)
                : new(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) };
        })));
        using var engine = new LauncherEngine(fixture.Config, null, null, false, http, policy);
        if (stalled)
        {
            await Assert.ThrowsAsync<HttpStatusFailureException>(() => engine.PrepareAsync());
            Assert.False(File.Exists(fixture.Config.InstallStatePath));
            return;
        }
        using var prepared = await engine.PrepareAsync();
        Assert.Equal(12, prepared.Packages.AppliedPackageHashes.Count);
    }

    private sealed class PackageTransport(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(send(request));
    }

    [Fact]
    public async Task OptionalPackageValidationDoesNotBlockRequiredFilesAndUsesPrivateStaging()
    {
        using var fixture = new ClientPerformanceTests.Fixture(1);
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, true))
            zip.CreateEntry("settings.txt");
        var archive = buffer.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(archive));
        fixture.Config.Security.MaxTotalDownloadBytes = fixture.Manifest.Files[0].Size + archive.Length;
        fixture.Config.Packages.AddRange([
            new() { Id = "unavailable", Url = "unavailable.zip", Size = 1, Sha256 = hash, Required = false },
            new() { Id = "over-budget", Url = "https://updates.example.com/over-budget.zip", Size = 1, Sha256 = hash, Required = false },
            new() { Id = "required", Url = "https://updates.example.com/required.zip", Size = archive.Length, Sha256 = hash, Format = "zip" }
        ]);
        fixture.Payloads.Add("required.zip", archive);
        using var handler = new ClientPerformanceTests.PayloadHandler(fixture.Manifest, fixture.Payloads);
        using var http = new HttpClient(handler);
        using var engine = new LauncherEngine(fixture.Config, null, null, false, http);
        using var prepared = await engine.PrepareAsync();

        Assert.Equal(new[] { "unavailable", "over-budget" }, prepared.Packages.SkippedOptionalPackages);
        var file = Assert.Single(prepared.Packages.Files);
        var work = Assert.Single(new DirectoryInfo(fixture.Config.StagingDir).GetDirectories("package-work-*"));
        Assert.StartsWith(work.FullName + Path.DirectorySeparatorChar, file.SourcePath);
        if (OperatingSystem.IsWindows())
            Assert.True(work.GetAccessControl().AreAccessRulesProtected);
        else if (OperatingSystem.IsLinux())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(work.FullName));

        await engine.CommitPreparedAsync(prepared);
        Assert.True(File.Exists(Path.Combine(fixture.Config.InstallDir, "settings.txt")));
        Assert.True(File.Exists(Path.Combine(fixture.Config.InstallDir, "file0.bin")));
        Assert.Equal(2, handler.Requests);
    }

    private sealed class SignedTransport : HttpMessageHandler
    {
        internal int Challenges { get; private set; }
        internal List<RequestSignatureContext> Proofs { get; } = [];
        internal List<string> UsedChallenges { get; } = [];
        internal List<string?> Ranges { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/auth/challenge")
                return Task.FromResult(++Challenges == 1 ? Limited(3) : new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(new AuthChallenge($"challenge-{Challenges}"), options: JsonFiles.Options) });

            Assert.True(request.Options.TryGetValue(RequestSignatures.ContextKey, out var proof));
            Proofs.Add(proof!);
            UsedChallenges.Add(request.Headers.GetValues(RequestSignatures.ChallengeHeader).Single());
            Ranges.Add(request.Headers.Range?.ToString());
            var response = new HttpResponseMessage(Proofs.Count == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.PartialContent)
            { RequestMessage = request };
            if (Proofs.Count == 1) response.Headers.Add("X-UE-DT-Auth-Error", "auth-capacity");
            return Task.FromResult(response);
        }
    }

    private sealed class RetryClock(bool autoAdvance = true) : TimeProvider
    {
        private long ticks;
        private readonly Channel<SimulatedTimer> scheduled = Channel.CreateUnbounded<SimulatedTimer>();
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref ticks);
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());
        internal ValueTask<SimulatedTimer> NextTimer() => scheduled.Reader.ReadAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new SimulatedTimer(dueTime, callback, state);
            if (autoAdvance) ThreadPool.QueueUserWorkItem(_ => Fire(timer));
            else scheduled.Writer.TryWrite(timer);
            return timer;
        }

        internal void Fire(SimulatedTimer timer)
        {
            Interlocked.Add(ref ticks, timer.Due.Ticks);
            timer.Invoke();
        }

        internal sealed class SimulatedTimer(TimeSpan due, TimerCallback callback, object? state) : ITimer
        {
            internal TimeSpan Due { get; } = due;
            internal void Invoke() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
