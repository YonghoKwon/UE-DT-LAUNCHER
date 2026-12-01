using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection("Device authentication settings")]
public sealed class PortableInstallReinstallationTests
{
    [Fact]
    public void RelocationBindsOnlyTheSelectedPortableWindowsRelease()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "uedt-relocation-paths");
        var release = new ReleaseSelection("demo", "prod", "stable", "windows-x64", "1.0.0");
        var generation = Guid.NewGuid().ToString("N");
        var config = new LauncherConfig { StateRootDir = Path.Combine(root, "state"),
            VersionedInstallRoot = Path.Combine(root, "original") };
        var destination = SafePath.ResolveInside(Path.Combine(root, "new"), release.ReleaseId);
        PortableInstallLocations.Set(config, release.ReleaseId, new(destination, generation));

        VersionedReleasePaths.Bind(config, release);
        Assert.Equal(destination, config.InstallDir);
        Assert.Equal(SafePath.ResolveInside(config.StateRootDir, release.ReleaseId + "/loc/" + generation + "/install-state.json"),
            config.InstallStatePath);

        foreach (var other in new[] { release with { Version = "2.0.0" }, release with { ProjectId = "other" },
                     release with { Platform = "linux-x64" } })
        {
            VersionedReleasePaths.Bind(config, other);
            Assert.Equal(SafePath.ResolveInside(config.VersionedInstallRoot, other.ReleaseId), config.InstallDir);
            Assert.Equal(SafePath.ResolveInside(config.StateRootDir, other.ReleaseId + "/install-state.json"), config.InstallStatePath);
        }

        config.DeploymentMode = "managed-agent";
        VersionedReleasePaths.Bind(config, release);
        Assert.Equal(SafePath.ResolveInside(config.VersionedInstallRoot, release.ReleaseId), config.InstallDir);
    }

    [Fact]
    public void RebindingALegacyProjectUsesTheOriginalGlobalPathForOtherProjects()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "uedt-legacy-projects");
        var path = Path.Combine(root, "launcher.json");
        var config = new LauncherConfig { ProjectId = "a", InstallDir = "global" };
        var destination = Path.Combine(root, "relocated");
        PortableInstallLocations.Set(config, PortableInstallLocations.LegacyKey("a", "windows-x64"),
            new(destination, Guid.NewGuid().ToString("N")));

        LauncherPaths.ResolveInPlace(config, path);
        Assert.Equal(destination, config.InstallDir);
        config.ProjectId = "b";
        LauncherPaths.ResolveInPlace(config, path);
        Assert.Equal(Path.Combine(root, "global"), config.InstallDir);
        LauncherPaths.ResolveInPlace(config, path, "project-b");
        Assert.Equal(Path.Combine(root, "project-b"), config.InstallDir);
        config.ProjectId = "a";
        LauncherPaths.ResolveInPlace(config, path);
        Assert.Equal(destination, config.InstallDir);
    }

    [Theory]
    [InlineData("target-installed")]
    [InlineData("before-activation")]
    public async Task InterruptedReinstallKeepsOriginalAndCanActivateTheVerifiedTarget(string interruptAt)
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("ulr-");
        var root = directory.FullName;
        const string overrideName = "UE_DT_AGENT_DATA_ROOT";
        const string credentialName = "reinstall-test";
        const string tokenValue = "isolated-test-credential";
        var priorRoot = Environment.GetEnvironmentVariable(overrideName);
        var priorHook = PortableInstallLocation.ReinstallBoundary.Value;
        using var certificate = TestCertificate();
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pfx = Path.Combine(root, "test.pfx");
        await File.WriteAllBytesAsync(pfx, certificate.Export(X509ContentType.Pfx, "test-certificate"));
        var server = WebApplication.CreateBuilder();
        server.Logging.ClearProviders();
        server.WebHost.ConfigureKestrel(options =>
            options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(pfx, "test-certificate")));
        await using var app = server.Build();
        var payload = "test payload"u8.ToArray();
        string manifest = "", signature = "";
        bool allow = true;
        IResult Authorize(HttpContext http, Func<IResult> value) => allow && http.Request.Headers.Authorization == $"Bearer {tokenValue}"
            ? value() : Results.Unauthorized();
        app.MapGet("/manifest.json", (HttpContext http) => Authorize(http, () => Results.Text(manifest, "application/json")));
        app.MapGet("/manifest.sig", (HttpContext http) => Authorize(http, () => Results.Text(signature)));
        app.MapGet("/game.exe", (HttpContext http) => Authorize(http, () => Results.Bytes(payload)));

        try
        {
            Environment.SetEnvironmentVariable(overrideName, Path.Combine(root, "credentials"));
            CredentialStore.Save(credentialName, tokenValue);
            await app.StartAsync();
            var origin = Assert.Single(app.Urls);
            manifest = JsonSerializer.Serialize(new LauncherManifest
            {
                AppId = "demo", Version = "1.0.0", Platform = "windows-x64", EntryPoint = "game.exe",
                Files = [new() { Path = "game.exe", Url = origin + "/game.exe", Size = payload.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(payload)) }]
            }, JsonFiles.Options);
            signature = Convert.ToBase64String(signer.SignData(System.Text.Encoding.UTF8.GetBytes(manifest), HashAlgorithmName.SHA256));
            var configPath = Path.Combine(root, "launcher.json");
            var certificatePath = Path.Combine(root, "test.cer");
            var publicKeyPath = Path.Combine(root, "manifest.pem");
            await File.WriteAllBytesAsync(certificatePath, certificate.Export(X509ContentType.Cert));
            await File.WriteAllTextAsync(publicKeyPath, signer.ExportSubjectPublicKeyInfoPem());
            await JsonFiles.WriteAsync(configPath, new LauncherConfig
            {
                ProjectId = "demo", SchemaVersion = 3, ManifestUrl = origin + "/manifest.json",
                ManifestSignatureUrl = origin + "/manifest.sig", ManifestPublicKeyPath = publicKeyPath, RequireSignedManifests = true,
                Security = new() { CustomCaCertificatePath = certificatePath, CredentialName = credentialName },
                InstallDir = "original", LaunchAfterUpdate = false
            });

            var source = await LauncherPaths.LoadResolvedAsync(configPath);
            using (var engine = new LauncherEngine(source, echoToConsole: false)) await engine.RunAsync();
            using (RuntimeServiceState.Lock(source)) RuntimeServiceState.RequireSelection(source, "1.0.0");
            var servicePath = RuntimeServiceState.SnapshotPath(source);
            var originalService = await File.ReadAllBytesAsync(servicePath);
            var originalBytes = await File.ReadAllBytesAsync(configPath);
            var originalRuntime = await File.ReadAllBytesAsync(RuntimeStore.RecordPath(source));
            var context = new LauncherUiOperationContext(false, "demo", "prod", "stable", "windows-x64", "latest", null, null);
            var choice = Directory.CreateDirectory(Path.Combine(root, "new location")).FullName;
            var change = await PortableInstallLocation.ReadAsync(configPath, source, context, CancellationToken.None);

            using (RuntimeServiceState.Lock(source)) RuntimeServiceState.RecordFailure(source, backup: null);
            await Assert.ThrowsAsync<RuntimeBlockedException>(() => change.PrepareReinstallAsync(choice, CancellationToken.None));
            await File.WriteAllBytesAsync(servicePath, originalService);
            await File.WriteAllTextAsync(UpdateTransactionManager.JournalPath(source), "unfinished");
            await Assert.ThrowsAsync<InvalidOperationException>(() => change.PrepareReinstallAsync(choice, CancellationToken.None));
            File.Delete(UpdateTransactionManager.JournalPath(source));
            var actor = RuntimeIdentities.Current();
            var registry = new OperationRegistry(Path.Combine(source.StateRootDir, "operations"));
            var operationId = Guid.NewGuid().ToString("N");
            using (registry.Begin(operationId, actor, selection: null))
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => change.PrepareReinstallAsync(choice, CancellationToken.None));
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() => change.PrepareReinstallAsync(choice, CancellationToken.None));
            registry.Discard(operationId, actor);
            var ticket = RuntimeStore.Begin(source, actor, Environment.ProcessPath!);
            await Assert.ThrowsAsync<RuntimeBlockedException>(() => change.PrepareReinstallAsync(choice, CancellationToken.None));
            RuntimeStore.AbortBeforeStart(source, ticket, actor);
            originalRuntime = await File.ReadAllBytesAsync(RuntimeStore.RecordPath(source));
            var plan = await change.PrepareReinstallAsync(choice, CancellationToken.None);
            PortableInstallLocation.ReinstallBoundary.Value = stage =>
            {
                if (stage == interruptAt) throw new IOException("simulated interruption");
            };
            await Assert.ThrowsAsync<IOException>(() => change.ReinstallAsync(plan, _ => { }, CancellationToken.None));
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));
            Assert.Equal(source.InstallDir, (await LauncherPaths.LoadResolvedAsync(configPath)).InstallDir);
            Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(source.InstallDir, "game.exe")));
            Assert.Equal(originalRuntime, await File.ReadAllBytesAsync(RuntimeStore.RecordPath(source)));
            Assert.Equal(originalService, await File.ReadAllBytesAsync(servicePath));
            RuntimeServiceState.RequireLaunch(source, serviceStart: false);

            PortableInstallLocation.ReinstallBoundary.Value = priorHook;
            var retry = await change.PrepareReinstallAsync(choice, CancellationToken.None);
            Assert.True(retry.Resuming);
            Assert.Equal(plan.Intent.Generation, retry.Intent.Generation);
            Assert.Equal(0, retry.Destination.PayloadBytes);
            PortableInstallLocation.ValidateDestination(retry.Destination, _ => 0, resuming: true);
            allow = false;
            var forbidden = await Assert.ThrowsAsync<HttpRequestException>(() =>
                change.ReinstallAsync(retry, _ => { }, CancellationToken.None));
            Assert.Equal(HttpStatusCode.Unauthorized, forbidden.StatusCode);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));
            allow = true;
            retry = await change.PrepareReinstallAsync(choice, CancellationToken.None);
            await change.ReinstallAsync(retry, _ => { }, CancellationToken.None);
            var active = await LauncherPaths.LoadResolvedAsync(configPath);
            Assert.Equal(choice, active.InstallDir);
            Assert.NotEqual(source.InstallStatePath, active.InstallStatePath);
            Assert.NotEqual(RuntimeStore.InstallationId(source), RuntimeStore.InstallationId(active));
            Assert.Equal(RuntimeState.Quiescent, RuntimeStore.Observe(active).State);
            Assert.Equal("new-install", RuntimeStore.Read(active)?.Origin);
            Assert.NotEqual(servicePath, RuntimeServiceState.SnapshotPath(active));
            Assert.Equal(RuntimeStore.InstallationId(active), RuntimeServiceState.Read(active)?.InstallationId);
            RuntimeServiceState.RequireLaunch(active, serviceStart: false);
            var activeTicket = RuntimeStore.Begin(active, actor, Environment.ProcessPath!);
            RuntimeStore.AbortBeforeStart(active, activeTicket, actor);
            Assert.Equal(originalService, await File.ReadAllBytesAsync(servicePath));
            Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(active.InstallDir, "game.exe")));
            Assert.Equal(new[] { "game.exe" }, Directory.GetFiles(active.InstallDir).Select(Path.GetFileName));
            Assert.Equal(originalRuntime, await File.ReadAllBytesAsync(RuntimeStore.RecordPath(source)));
            Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(source.InstallDir, "game.exe")));
        }
        finally
        {
            PortableInstallLocation.ReinstallBoundary.Value = priorHook;
            Environment.SetEnvironmentVariable(overrideName, priorRoot);
            await app.StopAsync();
            directory.Delete(recursive: true);
        }
    }

    private static X509Certificate2 TestCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
    }
}
