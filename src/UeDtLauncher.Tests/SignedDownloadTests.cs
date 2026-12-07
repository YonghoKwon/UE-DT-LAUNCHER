using System.Net;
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
