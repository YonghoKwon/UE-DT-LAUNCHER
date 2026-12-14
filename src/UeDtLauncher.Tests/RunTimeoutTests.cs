using System.IO.Pipes;
using System.Net.Sockets;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class RunTimeoutTests
{
    [Fact]
    public async Task ManifestRequestDeadlineIsNotUserCancellation()
    {
        using var error = new StringWriter();
        using var user = new CancellationTokenSource();
        using var http = new HttpClient(new DistributionRequestTimeout(TimeSpan.FromMilliseconds(100), new StalledResponse()));
        var config = new LauncherConfig { ManifestUrl = "https://example.invalid/manifest.json" };

        var exit = await Program.RunWithCancellationAsync(error, user.Token, async () =>
        {
            await ManifestDownloader.DownloadAsync(config, http, cancellationToken: user.Token);
            return 0;
        });

        Assert.False(user.IsCancellationRequested);
        Assert.Equal(1, exit);
        Assert.StartsWith("TIMEOUT ", error.ToString());
    }

    [Fact]
    public async Task CatalogHeaderDeadlineIdentifiesWaitingForAResponse()
    {
        using var user = new CancellationTokenSource();
        using var http = new HttpClient(new DistributionRequestTimeout(TimeSpan.FromMilliseconds(100), new StalledResponse()));
        var config = new LauncherConfig { CatalogUrl = "https://example.invalid/catalog" };
        var error = await Assert.ThrowsAsync<CatalogTimeoutException>(() =>
            CatalogResolver.DownloadCatalogAsync(config, http, cancellationToken: user.Token));
        Assert.False(user.IsCancellationRequested);
        Assert.True(error.WaitingForResponse);
    }

    [Fact]
    public async Task AgentResponseDeadlineIsNotUserCancellation()
    {
        var endpoint = OperatingSystem.IsWindows() ? "uedt-run-" + Guid.NewGuid().ToString("N") :
            Path.Combine(Path.GetTempPath(), "ur-" + Guid.NewGuid().ToString("N"));
        using var user = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var error = new StringWriter();
        using var listener = OperatingSystem.IsWindows() ? null : new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        using var pipe = OperatingSystem.IsWindows() ? new NamedPipeServerStream(endpoint, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous) : null;
        if (listener is not null)
        {
            listener.Bind(new UnixDomainSocketEndPoint(endpoint));
            listener.Listen(1);
        }

        async Task StallResponseAsync()
        {
            if (pipe is not null) await pipe.WaitForConnectionAsync(deadline.Token);
            await using Stream stream = pipe is not null ? pipe :
                new NetworkStream(await listener!.AcceptAsync(deadline.Token), ownsSocket: true);
            var request = await ManagedAgentFrameCodec.ReadAsync<ManagedAgentRequest>(stream, deadline.Token);
            Assert.Equal("catalog", request.Command);
            var buffer = new byte[1];
            Assert.Equal(0, await stream.ReadAsync(buffer, deadline.Token));
        }

        var server = StallResponseAsync();
        try
        {
            var exit = await Program.RunWithCancellationAsync(error, user.Token, async () =>
            {
                await new ManagedAgentClient(endpoint).SendStreamingAsync("catalog", "demo", _ => { },
                    timeout: TimeSpan.FromSeconds(1), cancellationToken: user.Token);
                return 0;
            });
            await server;

            Assert.False(user.IsCancellationRequested);
            Assert.Equal(1, exit);
            Assert.StartsWith("TIMEOUT ", error.ToString());
        }
        finally
        {
            if (listener is not null) File.Delete(endpoint);
        }
    }

    [Fact]
    public async Task ACancelledUserTokenStillReturns130()
    {
        using var user = new CancellationTokenSource();
        using var error = new StringWriter();
        user.Cancel();

        var exit = await Program.RunWithCancellationAsync(error, user.Token, () => Task.FromCanceled<int>(user.Token));

        Assert.Equal(130, exit);
        Assert.StartsWith("CANCELLED ", error.ToString());
    }

    private sealed class StalledResponse : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The synthetic response must time out.");
        }
    }
}
