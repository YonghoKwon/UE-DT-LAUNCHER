using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;
using Xunit.Abstractions;

namespace UeDtLauncher.Tests;

// Linux uninstall changes the process working directory while applying the plan.
[CollectionDefinition("Portable resume removal", DisableParallelization = true)]
public sealed class PortableResumeRemovalCollection;

[Collection("Portable resume removal")]
public sealed class PortableResumeUninstallTests(ITestOutputHelper output)
{
    private sealed record Transfer(string Manifest, string Signature, byte[] Bytes, bool Stop);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task PlansEnginePartialForInterruptedDownload(bool update, bool relocate)
    {
        if (OperatingSystem.IsLinux() && LinuxFileAccess.EffectiveUserId == 0) return;
        using var fixture = new Fixture(update || relocate);
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = SimpleFolderTests.Certificate();
        const string bearer = "local-resume-fixture";
        const string pfxPassword = "test-certificate";
        var serverCertificate = fixture.WriteServerCertificate(certificate, pfxPassword);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0,
            listener => listener.UseHttps(serverCertificate, pfxPassword)));
        await using var server = builder.Build();
        Transfer? transfer = null;
        var catalog = "";
        bool Authorized(HttpContext context) => context.Request.Headers.Authorization == $"Bearer {bearer}";
        server.MapGet("/api/v1/catalog", (HttpContext context) => Authorized(context)
            ? Results.Text(catalog, "application/json") : Results.Unauthorized());
        server.MapGet("/manifest.json", (HttpContext context) => Authorized(context)
            ? Results.Text(Volatile.Read(ref transfer)!.Manifest) : Results.Unauthorized());
        server.MapGet("/manifest.json.sig", (HttpContext context) => Authorized(context)
            ? Results.Text(Volatile.Read(ref transfer)!.Signature) : Results.Unauthorized());
        server.MapGet("/files/app.bin", async (HttpContext context) =>
        {
            if (!Authorized(context)) { context.Response.StatusCode = 401; return; }
            var item = Volatile.Read(ref transfer)!;
            context.Response.ContentLength = item.Bytes.Length;
            await context.Response.Body.WriteAsync(item.Bytes.AsMemory(0, item.Stop ? 8192 : item.Bytes.Length),
                context.RequestAborted);
            if (!item.Stop) return;
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });
        await server.StartAsync();
        var origin = Assert.Single(server.Urls);
        await fixture.Register(signer, certificate, origin, bearer);
        var catalogBytes = JsonSerializer.SerializeToUtf8Bytes(new DistributionCatalog
        {
            SchemaVersion = 2, Sequence = 1, IssuedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1).ToString("O"),
            Projects = [new() { ProjectId = "fixture", Releases = [new()
            {
                Version = "1.0.0", Platform = fixture.Config.TargetPlatform, IsLatest = true,
                ManifestUrl = origin + "/manifest.json", ManifestSignatureUrl = origin + "/manifest.json.sig"
            }] }]
        }, JsonFiles.Options);
        var signature = JsonSerializer.Serialize(new DetachedSignatureEnvelope
        {
            KeyId = "resume-fixture", Signature = Convert.ToBase64String(signer.SignData(catalogBytes, HashAlgorithmName.SHA256))
        }, JsonFiles.Options);
        catalog = JsonSerializer.Serialize(new DistributionEnvelope(Convert.ToBase64String(catalogBytes), signature), JsonFiles.Options);
        var layout = SimpleInstallLayout.Find(fixture.Config, "fixture", fixture.Config.TargetPlatform)!;
        var cache = Path.Combine(layout.StateDirectory, "resume-cache");
        if (update) await Download("1.0.0", stop: false);
        await Download(update ? "2.0.0" : "1.0.0", stop: true);
        var partial = Assert.Single(Directory.GetFiles(cache, "*.partial", SearchOption.AllDirectories));
        Assert.True(partial.Length >= 400);
        Assert.InRange(new FileInfo(partial).Length, 1, 65535);
        output.WriteLine($"Engine partial: {partial.Length} characters, {new FileInfo(partial).Length} bytes.");
        if (relocate)
        {
            var connected = fixture.Plan();
            Assert.True(Assert.Single(connected.Entries, entry => entry.Path == partial).Remove);
            Assert.DoesNotContain(connected.Entries, entry => entry.Path == cache && entry.NeedsLauncherFileReview);

            var original = File.ReadAllBytes(partial);
            await SimpleFolderTests.ExpectCommand(["install-location", "set", fixture.Config.InstallDir, "--layout", "versioned",
                "--config", fixture.Configuration]);
            var revised = await JsonFiles.ReadAsync<LauncherConfig>(fixture.Configuration);
            Assert.Null(SimpleInstallLayout.Find(revised, "fixture", revised.TargetPlatform, configPath: fixture.Configuration));
            var moved = fixture.Plan();
            Assert.Empty(moved.Blocks);
            var kept = Assert.Single(moved.Entries, entry => entry.Path == cache);
            Assert.False(kept.Remove);
            Assert.True(kept.NeedsLauncherFileReview);
            Assert.DoesNotContain(moved.Entries, entry => SafePath.IsInside(cache, entry.Path, SafePath.FileSystemComparison) &&
                entry.Path != cache);
            Assert.Equal(0, fixture.Execute(moved));
            Assert.Equal(original, File.ReadAllBytes(partial));
            return;
        }

        var installed = Path.Combine(layout.Root, "app.bin");
        var installRecord = SimpleInstallLayout.StatePath(layout.Root);
        var originalRecord = update ? File.ReadAllBytes(installRecord) : null;
        Assert.Equal(update, File.Exists(installed));

        var owner = RuntimeIdentities.Current().Owner;
        var release = new ReleaseSelection("fixture", "prod", "stable", fixture.Config.TargetPlatform, "2.1.0");
        var wrongTrack = AddUnverified(release with { Channel = "beta" }, owner);
        var wrongOwner = AddUnverified(release, owner + "-other");
        var wrongDigest = AddUnverified(release, owner, directoryDigest: new string('a', 64));
        var wrongPartition = AddUnverified(release, owner, partition: new string('e', 64));
        var unboundCache = Path.Combine(Path.GetDirectoryName(layout.StateDirectory)!, Guid.NewGuid().ToString("N"), "resume-cache");
        var unbound = AddUnverified(release, owner, cacheRoot: unboundCache);

        var plan = fixture.Plan();
        Assert.Empty(plan.Blocks);
        Assert.Contains(plan.Entries, entry => entry.Path == partial && entry.Remove);
        Assert.Contains(plan.Entries, entry => entry.Path == unboundCache && !entry.Remove && entry.NeedsLauncherFileReview);
        foreach (var path in new[] { wrongTrack, wrongOwner, wrongDigest, wrongPartition })
        {
            Assert.Contains(plan.Entries, entry => entry.Path == Path.GetDirectoryName(path) && !entry.Remove);
            Assert.DoesNotContain(plan.Entries, entry => entry.Path == path && entry.Remove);
        }
        Assert.Equal(0, fixture.Execute(plan));
        Assert.False(File.Exists(partial));
        Assert.False(Directory.Exists(Path.GetDirectoryName(partial)));
        Assert.All(new[] { wrongTrack, wrongOwner, wrongDigest, wrongPartition }, path => Assert.True(File.Exists(path)));
        Assert.True(File.Exists(unbound));
        if (update)
        {
            Assert.Equal(originalRecord, File.ReadAllBytes(installRecord));
            Assert.Equal("1.0.0", layout.ReadInstallation(layout.Root)!.Release.Version);
            Assert.All(File.ReadAllBytes(installed), value => Assert.Equal(1, value));
        }

        string AddUnverified(ReleaseSelection selection, string claimedOwner, string? directoryDigest = null,
            string? partition = null, string? cacheRoot = null)
        {
            var releaseHash = partition ?? ResumeCache.Digest(claimedOwner + "\0" + selection.ReleaseId);
            var manifestHash = new string('f', 64);
            var directory = Directory.CreateDirectory(Path.Combine(cacheRoot ?? cache, "v3", releaseHash, directoryDigest ?? manifestHash));
            File.WriteAllText(Path.Combine(directory.FullName, "resume.json"), JsonSerializer.Serialize(
                new ResumeRecord(3, selection.ReleaseId, manifestHash, claimedOwner, "", 65536), JsonFiles.Options));
            var file = Path.Combine(directory.FullName, new string('b', 64) + ".partial");
            File.WriteAllText(file, "preserve");
            return file;
        }

        async Task Download(string version, bool stop)
        {
            var engineConfig = await LauncherPaths.LoadResolvedAsync(fixture.Configuration, readOnly: true);
            engineConfig.CatalogAuthenticated = true;
            var selection = new ReleaseSelection("fixture", "prod", "stable", engineConfig.TargetPlatform, version);
            VersionedReleasePaths.Bind(engineConfig, selection);
            var payload = Enumerable.Repeat((byte)(version[0] - '0'), 65536).ToArray();
            var manifest = new LauncherManifest
            {
                AppId = "fixture", Version = version, Platform = engineConfig.TargetPlatform, EntryPoint = "app.bin",
                Channel = "stable", BaseUrl = origin + "/files/",
                Files = [new() { Path = "app.bin", Url = "app.bin", Size = payload.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(payload)) }]
            };
            var json = JsonSerializer.Serialize(manifest, JsonFiles.Options);
            Volatile.Write(ref transfer, new(json, ManifestSignatureVerifier.Sign(json, signer.ExportPkcs8PrivateKeyPem()), payload, stop));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var engine = new LauncherEngine(engineConfig, echoToConsole: false);
            if (stop)
            {
                var partition = ResumeCache.Digest(RuntimeIdentities.Current().Owner + "\0" + selection.ReleaseId);
                var partial = Path.Combine(cache, "v3", partition, ResumeCache.Digest(json), ResumeCache.Digest("app.bin") + ".partial");
                var installing = engine.RunAsync(deadline.Token);
                try
                {
                    while (!installing.IsCompleted && (!File.Exists(partial) || new FileInfo(partial).Length == 0))
                        await Task.Delay(25, deadline.Token);
                    if (installing.IsCompleted) await installing;
                    Assert.True(new FileInfo(partial).Length > 0);
                }
                finally { deadline.Cancel(); }
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installing);
            }
            else
            {
                await engine.RunAsync(deadline.Token);
                Assert.True(engine.InstallationCommitted);
            }
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string root;
        private readonly string launcher;
        private readonly string executable;
        private readonly WindowsUninstallAccount? account;
        private const string DataOverride = "UE_DT_AGENT_DATA_ROOT";
        private readonly string? previousDataRoot = Environment.GetEnvironmentVariable(DataOverride);
        internal LauncherConfig Config { get; }
        internal string Configuration { get; }

        internal Fixture(bool explicitTrack)
        {
            var home = OperatingSystem.IsLinux() ? LinuxFileAccess.AccountHome() :
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            root = Directory.CreateDirectory(Path.Combine(home, "uedt-resume-proof-" + Guid.NewGuid().ToString("N"))).FullName;
            launcher = Directory.CreateDirectory(Path.Combine(root, "launcher")).FullName;
            executable = Path.Combine(launcher, OperatingSystem.IsWindows() ? "UeDtLauncher.exe" : "UeDtLauncher");
            if (OperatingSystem.IsWindows())
            {
                account = new(Path.Combine(root, "registrations"), Path.Combine(root, "receipts"), "general", "", "", "");
                Directory.CreateDirectory(account.DataRoot);
            }
            Configuration = account?.ConfigurationFor(launcher) ?? Path.Combine(launcher, "launcher.config.json");
            Config = new LauncherConfig
            {
                SchemaVersion = 3, ClientProfile = "general", ProjectId = "fixture",
                ManifestPublicKeyPath = Path.Combine(root, "build.pub"),
                RequireSignedManifests = true, LaunchAfterUpdate = false,
                InstallDir = Path.Combine(root, "apps"),
                PortableShortInstallRoot = explicitTrack ? null : Path.Combine(root, "short"),
                StateRootDir = Path.Combine(root, "profiles", new string('e', 64), ".state", new string('s', 64)),
                LogDir = Path.Combine(root, "logs"),
                Security = new LauncherSecurityConfig { CredentialName = "fixture-resume-pc" }
            };
            if (explicitTrack)
                Config.PortableInstallLocations = new()
                {
                    [PortableInstallLocations.TrackSimpleKey("fixture", "prod", "stable", Config.TargetPlatform)] =
                        new(Path.Combine(root, "simple"), Guid.NewGuid().ToString("N"))
                };
        }

        internal async Task Register(ECDsa signer, X509Certificate2 certificate, string origin, string bearer)
        {
            Environment.SetEnvironmentVariable(DataOverride, Path.Combine(root, "credential-store"));
            CredentialStore.Save(Config.Security.CredentialName!, bearer);
            Config.DistributionServerUrl = origin;
            Config.ManifestUrl = origin + "/manifest.json";
            Config.ManifestSignatureUrl = origin + "/manifest.json.sig";
            Config.Security.CustomCaCertificatePath = Path.Combine(root, "loopback.cer");
            Config.Security.TrustedSigningKeys = [new() { KeyId = "resume-fixture", PublicKeyPath = Config.ManifestPublicKeyPath! }];
            File.WriteAllBytes(Config.Security.CustomCaCertificatePath, certificate.Export(X509ContentType.Cert));
            File.WriteAllText(executable, "fixture launcher");
            File.WriteAllText(Config.ManifestPublicKeyPath!, signer.ExportSubjectPublicKeyInfoPem());
            await JsonFiles.WriteAsync(Configuration, Config);
            if (OperatingSystem.IsLinux())
            {
                File.WriteAllText(Path.Combine(launcher, ".linux-enrollment-launcher.sha256"),
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(executable))));
                await JsonFiles.WriteAsync(Path.Combine(launcher, ".linux-enrollment.json"), new
                {
                    schema = 1, config = Configuration, pcName = Config.Security.CredentialName, requests = (string?)null,
                    profile = Convert.ToBase64String("fixture profile"u8.ToArray())
                });
            }
        }

        internal string WriteServerCertificate(X509Certificate2 certificate, string password)
        {
            var path = Path.Combine(root, "loopback.pfx");
            File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, password));
            return path;
        }

        internal UninstallPlan Plan() => new PortableUninstall(Configuration, executable, new(false, false), account).Read(default);

        internal int Execute(UninstallPlan plan)
        {
            var workingDirectory = Directory.GetCurrentDirectory();
            try { return PortableUninstall.Start(plan, default, account); }
            finally { if (OperatingSystem.IsLinux()) Directory.SetCurrentDirectory(workingDirectory); }
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(DataOverride, previousDataRoot);
            Directory.Delete(root, recursive: true);
        }
    }
}
