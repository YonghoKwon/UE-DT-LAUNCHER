using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class ManagedAssetTests
{
    [Fact]
    public async Task AssetChangedDuringAgentRefreshLeavesTheCatalogAndOtherImageAvailable()
    {
        var root = Directory.CreateTempSubdirectory("uedt-img-");
        var windows = OperatingSystem.IsWindows();
        var endpoint = windows ? "uedt-img-" + Guid.NewGuid().ToString("N") : Path.Combine(root.FullName, "a.sock");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var listener = windows ? null : new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        if (listener is not null) { listener.Bind(new UnixDomainSocketEndPoint(endpoint)); listener.Listen(2); }
        var platform = windows ? "windows-x64" : "linux-x64";
        var original = new byte[] { 1, 2, 3 };
        var changed = new byte[] { 4, 5, 6 };
        var thumbnail = new byte[] { 7, 8, 9 };
        var catalog = new DistributionCatalog
        {
            Projects =
            [
                new() { ProjectId = "demo", DisplayName = "Demo", Hero = Asset(original), Thumbnail = Asset(thumbnail),
                    Releases = [new() { Version = "1.0.0", Platform = platform }] }
            ]
        };
        var cache = Path.Combine(root.FullName, "cache");
        var server = ServeAsync();
        try
        {
            var snapshot = await CatalogSnapshotService.LoadAsync(new() { DeploymentMode = "managed-agent" }, platform,
                deadline.Token, includeImages: true, agent: new ManagedAgentClient(endpoint), imageCacheRoot: cache);
            var project = Assert.Single(snapshot.Projects);
            Assert.Equal("Demo", project.DisplayName);
            Assert.Equal("1.0.0", Assert.Single(snapshot.Releases).Version);
            Assert.Null(project.HeroPath);
            Assert.Equal(thumbnail, File.ReadAllBytes(Assert.IsType<string>(project.ThumbnailPath)));
            Assert.Equal(project.ThumbnailPath, Assert.Single(Directory.GetFiles(cache, "*", SearchOption.AllDirectories)));
            await server;
        }
        finally
        {
            deadline.Cancel();
            listener?.Dispose();
            root.Delete(recursive: true);
        }

        async Task ServeAsync()
        {
            foreach (var kind in new string?[] { null, "hero", "thumbnail" })
            {
                await using Stream stream = windows
                    ? new NamedPipeServerStream(endpoint, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous)
                    : new NetworkStream(await listener!.AcceptAsync(deadline.Token), ownsSocket: true);
                if (stream is NamedPipeServerStream pipe) await pipe.WaitForConnectionAsync(deadline.Token);
                var request = await ManagedAgentFrameCodec.ReadAsync<ManagedAgentRequest>(stream, deadline.Token);
                var response = new ManagedAgentResponse { CorrelationId = request.CorrelationId, Success = true };
                if (kind is null)
                {
                    Assert.Equal("catalog", request.Command);
                    response.Catalog = catalog;
                }
                else
                {
                    Assert.Equal("project-asset", request.Command);
                    Assert.Equal(kind, request.AssetKind);
                    var data = kind == "hero" ? changed : thumbnail;
                    await ManagedAgentFrameCodec.WriteAsync(stream, new ManagedAgentResponse
                    {
                        CorrelationId = request.CorrelationId, Success = true, IsFinal = false,
                        AssetChunk = new(0, data.Length, Hash(data), ".png", data)
                    }, deadline.Token);
                    // The receiver rejects the changed hero on the first chunk and closes its connection.
                    if (kind == "hero") continue;
                }
                await ManagedAgentFrameCodec.WriteAsync(stream, response, deadline.Token);
            }
        }

        static RemoteProjectAsset Asset(byte[] data) =>
            new($"https://fixture.invalid/releases/_project-assets/demo/{Hash(data)}.png", Hash(data), data.Length);
        static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    }

    [Fact]
    public async Task VerifiedImageStreamPublishesOnlyTheCompletedCacheFile()
    {
        var data = Enumerable.Range(0, 100_000).Select(i => (byte)i).ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var root = Path.Combine(Path.GetTempPath(), "uedt-image-" + Guid.NewGuid().ToString("N"));
        using var stream = new MemoryStream();
        for (var offset = 0; offset < data.Length; offset += 64 * 1024)
            await ManagedAgentFrameCodec.WriteAsync(stream, new ManagedAgentResponse { CorrelationId = "id", IsFinal = false, Success = true,
                AssetChunk = new(offset, data.Length, hash, ".png", data.Skip(offset).Take(64 * 1024).ToArray()) });
        await ManagedAgentFrameCodec.WriteAsync(stream, new ManagedAgentResponse { CorrelationId = "id", Success = true });
        stream.Position = 0;
        try
        {
            var path = await ManagedAssetReceiver.ReceiveAsync(stream, "id", root, default);
            Assert.Equal(data, File.ReadAllBytes(path!)); Assert.Single(Directory.GetFiles(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("offset")]
    [InlineData("hash")]
    [InlineData("incomplete")]
    [InlineData("correlation")]
    [InlineData("extension")]
    [InlineData("oversized")]
    public async Task InvalidImageStreamsLeaveNoCacheFile(string corruption)
    {
        byte[] data = [1, 2, 3]; var hash = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
        var root = Path.Combine(Path.GetTempPath(), "uedt-image-" + Guid.NewGuid().ToString("N"));
        using var stream = new MemoryStream();
        await ManagedAgentFrameCodec.WriteAsync(stream, new ManagedAgentResponse
        {
            CorrelationId = corruption == "correlation" ? "other" : "id", IsFinal = false, Success = true,
            AssetChunk = new(corruption == "offset" ? 1 : 0, corruption == "oversized" ? 21 * 1024 * 1024 : corruption == "incomplete" ? 4 : 3,
                corruption == "hash" ? new string('0', 64) : hash, corruption == "extension" ? "/../../file" : ".png", data)
        });
        await ManagedAgentFrameCodec.WriteAsync(stream, new ManagedAgentResponse { CorrelationId = "id", Success = true }); stream.Position = 0;
        try
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => ManagedAssetReceiver.ReceiveAsync(stream, "id", root, default));
            Assert.Empty(Directory.GetFiles(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ImageCommandCannotRequestUrlsPathsOrReleaseOverrides()
    {
        var request = new ManagedAgentRequest { Command = "project-asset", ProjectId = "demo", AssetKind = "hero", StreamProgress = true };
        Assert.Null(ManagedAgentProtocol.Validate(request));
        request.AssetKind = "http://internal"; Assert.NotNull(ManagedAgentProtocol.Validate(request));
        request.AssetKind = "hero"; request.Selection = new("demo", "prod", "stable", "windows-x64", "1"); Assert.NotNull(ManagedAgentProtocol.Validate(request));
    }
}
