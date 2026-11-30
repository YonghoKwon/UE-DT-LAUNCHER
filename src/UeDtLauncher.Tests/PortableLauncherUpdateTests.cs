using System.Net;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class PortableLauncherUpdateTests
{
    private const string Origin = "https://localhost";
    private const string Platform = "windows-x64";
    private const string Version = "2.0.0";

    [Theory]
    [InlineData("catalog-signature")]
    [InlineData("manifest-signature")]
    [InlineData("file-hash")]
    [InlineData("cancelled-download")]
    public async Task StageRejectsUnverifiedOrIncompletePayload(string failure)
    {
        using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        using var client = fixture.Client(failure, cancel);
        if (failure == "cancelled-download")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fixture.Update.StageAsync(fixture.Config, "1.0.0", cancel.Token, client));
        else
            await Assert.ThrowsAnyAsync<CryptographicException>(() => fixture.Update.StageAsync(fixture.Config, "1.0.0", cancel.Token, client));

        Assert.Null(fixture.Update.ReadState().Pending);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, PortableLauncherUpdate.VersionsDirectory)));
    }

    [Fact]
    public async Task InterruptedCommitPreservesPreviousAndRejectsCandidateExactlyOnce()
    {
        using var fixture = new Fixture();
        using var cancel = new CancellationTokenSource();
        using var client = fixture.Client(null, cancel);
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", cancel.Token, client);
        var staged = fixture.Update.ReadState();
        var candidate = Assert.IsType<LauncherUpdateSlot>(staged.Pending);
        var previous = candidate with { Version = "1.0.0", ManifestHash = new string('7', 64) };
        fixture.Update.Save(staged with { Active = previous, Trial = candidate });
        var attempt = Guid.NewGuid().ToString("N");
        fixture.Update.WriteHealth(attempt, candidate);
        Assert.True(fixture.Update.HasHealth(attempt, candidate, Environment.ProcessId));
        Assert.False(fixture.Update.HasHealth(attempt, previous, Environment.ProcessId));
        Assert.False(fixture.Update.HasHealth(attempt, candidate, Environment.ProcessId + 1));

        RuntimeStatePersistence.Boundary.Value = (_, boundary) =>
        {
            if (boundary == "replace") throw new IOException("Simulated interruption before pointer commit");
        };
        try { Assert.Throws<IOException>(() => fixture.Update.Save(staged with { Active = candidate, Previous = previous, Pending = null })); }
        finally { RuntimeStatePersistence.Boundary.Value = null; }

        var recovered = fixture.Update.ReadState();
        Assert.Equal(previous, recovered.Active);
        Assert.Equal(candidate, recovered.Trial);
        fixture.Update.Reject(recovered, candidate, "interrupted-trial");
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", cancel.Token, client);
        recovered = fixture.Update.ReadState();
        Assert.Equal(previous, recovered.Active);
        Assert.Null(recovered.Trial);
        Assert.Null(recovered.Pending);
        Assert.Equal(candidate, Assert.Single(recovered.Failures!).Slot);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        public string Root { get; } = Directory.CreateTempSubdirectory("self-update-").FullName;
        public LauncherConfig Config { get; }
        public PortableLauncherUpdate Update { get; }

        public Fixture()
        {
            if (OperatingSystem.IsWindows())
            {
                using var identity = WindowsIdentity.GetCurrent();
                var acl = new DirectorySecurity();
                acl.SetAccessRuleProtection(true, false);
                acl.SetOwner(identity.User!);
                acl.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                new DirectoryInfo(Root).SetAccessControl(acl);
            }
            var publicKey = Path.Combine(Root, "key.pem");
            File.WriteAllText(publicKey, _key.ExportSubjectPublicKeyInfoPem());
            Config = new LauncherConfig
            {
                SchemaVersion = 2, RequireSignedManifests = true, DistributionServerUrl = Origin,
                CatalogUrl = Origin + "/api/v1/catalog", InstallDir = Path.Combine(Root, "app"),
                StateRootDir = Path.Combine(Root, "state"), LogDir = Path.Combine(Root, "logs"),
                Security = new LauncherSecurityConfig
                {
                    CredentialName = "fixture", TrustedSigningKeys = [new() { KeyId = "fixture", PublicKeyPath = publicKey }]
                }
            };
            Update = new PortableLauncherUpdate(Root, Platform, "general");
        }

        public HttpClient Client(string? failure, CancellationTokenSource cancel)
        {
            const string releasePath = "/releases/ue-dt-launcher/prod/stable/2.0.0/windows-x64/";
            const string entry = "UeDtLauncher.exe";
            const string developer = "UeDtLauncher.Developer.exe";
            const string descriptor = "launcher-build.json";
            var commit = new string('a', 40);
            var info = Version + "+" + commit;
            var files = new Dictionary<string, byte[]>
            {
                [entry] = [1], [developer] = [2],
                [descriptor] = JsonSerializer.SerializeToUtf8Bytes(new LauncherPayloadBuild(Version, commit, info, info), JsonFiles.Options)
            };
            var manifest = Json(new LauncherManifest
            {
                AppId = PortableLauncherUpdate.Project, Platform = Platform, Version = Version, EntryPoint = entry,
                BaseUrl = Origin + releasePath + "files",
                Files = files.Select(file => new ManifestFile
                {
                    Path = file.Key, Size = file.Value.Length, Sha256 = Convert.ToHexString(SHA256.HashData(file.Value))
                }).ToList()
            });
            var catalog = Json(new DistributionCatalog
            {
                SchemaVersion = 2, IssuedAtUtc = DateTimeOffset.UtcNow.ToString("O"), ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1).ToString("O"),
                SelectionPolicy = CatalogRecommendation.ExplicitPolicy, Sequence = 2,
                Projects = [new DistributionProject
                {
                    ProjectId = PortableLauncherUpdate.Project,
                    Releases = [new DistributionRelease
                    {
                        Version = Version, Environment = "prod", Channel = "stable", Platform = Platform, IsLatest = true,
                        AllowedClientProfiles = ["general"], ManifestUrl = Origin + releasePath + "manifest.json",
                        ManifestSignatureUrl = Origin + releasePath + "manifest.json.sig"
                    }]
                }]
            });
            var envelope = new DistributionEnvelope(Convert.ToBase64String(Encoding.UTF8.GetBytes(catalog)),
                Sign(failure == "catalog-signature" ? "wrong catalog" : catalog));
            return new HttpClient(new MemoryHttp(path =>
            {
                if (path == "/api/v1/catalog") return new StringContent(Json(envelope));
                if (path == releasePath + "manifest.json") return new StringContent(manifest);
                if (path == releasePath + "manifest.json.sig") return new StringContent(Sign(failure == "manifest-signature" ? "wrong manifest" : manifest));
                var name = path[(path.LastIndexOf('/') + 1)..];
                if (name == entry && failure == "cancelled-download")
                {
                    cancel.Cancel();
                    cancel.Token.ThrowIfCancellationRequested();
                }
                return new ByteArrayContent(name == entry && failure == "file-hash" ? [7] : files[name]);
            }));
        }

        private string Sign(string value) => Json(new DetachedSignatureEnvelope
        {
            KeyId = "fixture", Signature = Convert.ToBase64String(_key.SignData(Encoding.UTF8.GetBytes(value), HashAlgorithmName.SHA256))
        });
        private static string Json<T>(T value) => JsonSerializer.Serialize(value, JsonFiles.Options);

        public void Dispose()
        {
            _key.Dispose();
            Directory.Delete(Root, recursive: true);
        }
    }

    private sealed class MemoryHttp(Func<string, HttpContent> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = send(request.RequestUri!.AbsolutePath) });
    }
}
