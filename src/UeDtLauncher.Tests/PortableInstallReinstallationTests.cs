using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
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
    public void RelocationBindsOnlyTheSelectedPortableRelease()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var otherPlatform = OperatingSystem.IsWindows() ? "linux-x64" : "windows-x64";
        var root = Path.Combine(Path.GetTempPath(), "uedt-relocation-paths");
        var release = new ReleaseSelection("demo", "prod", "stable", platform, "1.0.0");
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
                     release with { Platform = otherPlatform } })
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
    [InlineData("target-installed", false, false, false)]
    [InlineData("before-activation", false, false, false)]
    [InlineData("target-installed", true, false, false)]
    [InlineData("before-activation", true, true, false)]
    [InlineData(null, true, true, true)]
    public async Task SignedRelocationKeepsOriginalAndCanActivateTheVerifiedTarget(string? interruptAt, bool catalog,
        bool update, bool simpleSelection)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var directory = Directory.CreateTempSubdirectory("ulr-");
        var root = directory.FullName;
        const string overrideName = "UE_DT_AGENT_DATA_ROOT";
        const string credentialName = "reinstall-test";
        const string tokenValue = "isolated-test-credential";
        const string keyId = "reinstall-signing-key";
        var priorRoot = Environment.GetEnvironmentVariable(overrideName);
        var priorHook = PortableInstallLocation.ReinstallBoundary.Value;
        DirectoryInfo? separateDestination = null;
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
        string manifest = "", signature = "", catalogResponse = "";
        bool allow = true;
        IResult Authorize(HttpContext http, Func<IResult> value) => allow && http.Request.Headers.Authorization == $"Bearer {tokenValue}"
            ? value() : Results.Unauthorized();
        app.MapGet("/manifest.json", (HttpContext http) => Authorize(http, () => Results.Text(manifest, "application/json")));
        app.MapGet("/manifest.sig", (HttpContext http) => Authorize(http, () => Results.Text(signature)));
        app.MapGet("/game.exe", (HttpContext http) => Authorize(http, () => Results.Bytes(payload)));
        app.MapGet("/api/v1/catalog", (HttpContext http) => Authorize(http, () => Results.Text(catalogResponse, "application/json")));

        try
        {
            Environment.SetEnvironmentVariable(overrideName, Path.Combine(root, "credentials"));
            CredentialStore.Save(credentialName, tokenValue);
            await app.StartAsync();
            var origin = Assert.Single(app.Urls);
            void Publish(string version, int sequence)
            {
                manifest = JsonSerializer.Serialize(new LauncherManifest
                {
                    AppId = "demo", Version = version, Platform = platform, EntryPoint = "game.exe",
                    Files = [new() { Path = "game.exe", Url = origin + "/game.exe", Size = payload.Length,
                        Sha256 = Convert.ToHexString(SHA256.HashData(payload)), Executable = true }]
                }, JsonFiles.Options);
                signature = Convert.ToBase64String(signer.SignData(Encoding.UTF8.GetBytes(manifest), HashAlgorithmName.SHA256));
                if (!catalog) return;
                var catalogJson = JsonSerializer.SerializeToUtf8Bytes(new DistributionCatalog
                {
                    SchemaVersion = 2, Sequence = sequence, IssuedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                    ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1).ToString("O"),
                    Projects = [new() { ProjectId = "demo", Releases = [new()
                    {
                        Version = version, IsLatest = true, Platform = platform,
                        ManifestUrl = origin + "/manifest.json", ManifestSignatureUrl = origin + "/manifest.sig"
                    }] }]
                }, JsonFiles.Options);
                var catalogSignature = JsonSerializer.Serialize(new DetachedSignatureEnvelope
                {
                    KeyId = keyId, Signature = Convert.ToBase64String(signer.SignData(catalogJson, HashAlgorithmName.SHA256))
                }, JsonFiles.Options);
                catalogResponse = JsonSerializer.Serialize(
                    new DistributionEnvelope(Convert.ToBase64String(catalogJson), catalogSignature), JsonFiles.Options);
            }
            Publish("1.0.0", 1);
            var configPath = Path.Combine(root, "launcher.json");
            var viaSeparateDirectory = OperatingSystem.IsLinux() && catalog;
            var storedConfig = viaSeparateDirectory
                ? Path.Combine(Directory.CreateDirectory(Path.Combine(root, "settings")).FullName, "launcher.json")
                : configPath;
            var certificatePath = Path.Combine(root, "test.cer");
            var publicKeyPath = Path.Combine(root, "manifest.pem");
            await File.WriteAllBytesAsync(certificatePath, certificate.Export(X509ContentType.Cert));
            await File.WriteAllTextAsync(publicKeyPath, signer.ExportSubjectPublicKeyInfoPem());
            await JsonFiles.WriteAsync(storedConfig, new LauncherConfig
            {
                ProjectId = "demo", SchemaVersion = 3, ManifestUrl = origin + "/manifest.json",
                ManifestSignatureUrl = origin + "/manifest.sig", ManifestPublicKeyPath = publicKeyPath, RequireSignedManifests = true,
                DistributionServerUrl = catalog ? origin : null,
                Security = new() { CustomCaCertificatePath = certificatePath, CredentialName = credentialName,
                    TrustedSigningKeys = [new() { KeyId = keyId, PublicKeyPath = publicKeyPath }] },
                InstallDir = simpleSelection ? "app" : "original", LaunchAfterUpdate = false,
                ServiceMode = new() { AutoRestartApp = false }
            });
            if (viaSeparateDirectory) File.CreateSymbolicLink(configPath, storedConfig);

            if (!simpleSelection)
            {
                var initial = Directory.CreateDirectory(Path.Combine(root, "first location")).FullName;
                Assert.Equal(0, await Program.MainAsync(["install-location", "set", initial, "--config", configPath]));
                Assert.Equal(0, await Program.MainAsync(["install-location", "show", "--config", configPath]));
            }
            var source = await LauncherPaths.LoadResolvedAsync(configPath);
            if (viaSeparateDirectory) Assert.Equal(Path.Combine(root, ".state"), source.StateRootDir);
            using (var http = SecureHttpClientFactory.Create(source)) await CatalogResolver.ResolveAsync(source, http);
            using (var engine = new LauncherEngine(source, echoToConsole: false)) await engine.RunAsync();
            if (!catalog)
            {
                using var serviceLock = RuntimeServiceState.Lock(source);
                RuntimeServiceState.RequireSelection(source, "1.0.0");
            }
            var servicePath = RuntimeServiceState.SnapshotPath(source);
            var originalService = catalog ? null : await File.ReadAllBytesAsync(servicePath);
            var originalBytes = await File.ReadAllBytesAsync(configPath);
            var originalRuntime = await File.ReadAllBytesAsync(RuntimeStore.RecordPath(source));
            if (simpleSelection)
            {
                var oldContext = new LauncherUiOperationContext(false, "demo", "prod", "stable", platform, "latest", null,
                    source.SelectedRelease);
                var oldDisplay = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                var oldChange = await PortableInstallLocation.ReadAsync(configPath, oldDisplay, oldContext, CancellationToken.None);
                var oldActor = RuntimeIdentities.Current();
                var oldRegistry = new OperationRegistry(Path.Combine(source.StateRootDir, "operations"));
                var id = Guid.NewGuid().ToString("N");
                using (var operation = oldRegistry.Begin(id, oldActor, source.SelectedRelease))
                {
                    operation.Bind(source.SelectedRelease, ResumeCache.Digest(manifest));
                    operation.Phase("Downloading");
                }
                var interruptedRecord = oldRegistry.Inspect(id, oldActor);
                await oldChange.ResolveBlockedOperationAsync(interruptedRecord, resume: true, _ => { }, null,
                    (_, _) => Task.FromResult(false), CancellationToken.None);
                Assert.Equal("Discarded", oldRegistry.Inspect(id, oldActor).Phase);

                Publish("1.1.0", 2);
                var recommended = source.SelectedRelease! with { Version = "1.1.0" };
                var simpleChange = await PortableInstallLocation.ReadAsync(configPath, oldDisplay,
                    oldContext with { Selection = recommended }, CancellationToken.None);
                var logConflict = Assert.Throws<InstallPathConflictException>(() => simpleChange.PreflightSimpleFolder(source.LogDir));
                Assert.Equal("로그 폴더", logConflict.Label);
                Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));

                if (Environment.GetEnvironmentVariable("UE_DT_TEST_RELOCATION_DESTINATION_ROOT") is { } volume)
                    separateDestination = Directory.CreateDirectory(Path.Combine(volume, "uedt-r4-relocation-" + Guid.NewGuid().ToString("N")));
                var newFolder = Directory.CreateDirectory(Path.Combine(separateDestination?.FullName ?? root, "new simple folder")).FullName;
                simpleChange.PreflightSimpleFolder(newFolder);
                await simpleChange.SetSimpleLayoutAsync(newFolder, simple: true, CancellationToken.None);
                Assert.Empty(Directory.GetFileSystemEntries(newFolder));
                var simpleConfig = await LauncherPaths.LoadResolvedAsync(configPath);
                using (var http = SecureHttpClientFactory.Create(simpleConfig)) await CatalogResolver.ResolveAsync(simpleConfig, http);
                Assert.Equal(recommended, simpleConfig.SelectedRelease);
                using (var engine = new LauncherEngine(simpleConfig, echoToConsole: false)) await engine.RunAsync();
                Assert.Equal(newFolder, simpleConfig.InstallDir);
                Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(newFolder, "game.exe")));
                Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(source.InstallDir, "game.exe")));
                return;
            }
            if (update) Publish("2.0.0", 2);
            var selection = update ? source.SelectedRelease! with { Version = "2.0.0" } : source.SelectedRelease;
            var context = new LauncherUiOperationContext(false, "demo", "prod", "stable", platform, "latest", null, selection);
            var choice = Directory.CreateDirectory(Path.Combine(root, "new location")).FullName;
            var display = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
            var change = await PortableInstallLocation.ReadAsync(configPath, display, context, CancellationToken.None);
            Task<PortableInstallLocation.ReinstallPlan> Prepare() =>
                change.PrepareReinstallAsync(choice, CancellationToken.None, update ? source.SelectedRelease : null);

            if (originalService is not null)
            {
                using (RuntimeServiceState.Lock(source)) RuntimeServiceState.RecordFailure(source, backup: null);
                await Assert.ThrowsAsync<RuntimeBlockedException>(Prepare);
                await File.WriteAllBytesAsync(servicePath, originalService);
            }
            await File.WriteAllTextAsync(UpdateTransactionManager.JournalPath(source), "unfinished");
            Assert.Equal(RelocationBlock.Transaction, (await Assert.ThrowsAsync<RelocationBlockedException>(Prepare)).Reason);
            File.Delete(UpdateTransactionManager.JournalPath(source));
            var actor = RuntimeIdentities.Current();
            var registry = new OperationRegistry(Path.Combine(source.StateRootDir, "operations"));
            var operationId = Guid.NewGuid().ToString("N");
            using (registry.Begin(operationId, actor, source.SelectedRelease))
            {
                var liveBlock = await Assert.ThrowsAsync<RelocationBlockedException>(Prepare);
                Assert.Equal(RelocationBlock.Running, liveBlock.Reason);
                Assert.Equal(operationId, liveBlock.Operation?.Id);
            }
            var interrupted = await Assert.ThrowsAsync<RelocationBlockedException>(Prepare);
            Assert.Equal(RelocationBlock.Interrupted, interrupted.Reason);
            Assert.Equal(operationId, interrupted.Operation?.Id);
            registry.Discard(operationId, actor);
            var ticket = RuntimeStore.Begin(source, actor, Environment.ProcessPath!);
            await Assert.ThrowsAsync<RuntimeBlockedException>(Prepare);
            RuntimeStore.AbortBeforeStart(source, ticket, actor);
            originalRuntime = await File.ReadAllBytesAsync(RuntimeStore.RecordPath(source));
            var plan = await Prepare();
            PortableInstallLocation.ReinstallBoundary.Value = stage =>
            {
                if (stage == interruptAt) throw new IOException("simulated interruption");
            };
            await Assert.ThrowsAsync<IOException>(() => change.ReinstallAsync(plan, _ => { }, CancellationToken.None));
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));
            var stillActive = await LauncherPaths.LoadResolvedAsync(configPath);
            if (source.SelectedRelease is { } originalRelease) VersionedReleasePaths.Bind(stillActive, originalRelease);
            Assert.Equal(source.InstallDir, stillActive.InstallDir);
            Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(source.InstallDir, "game.exe")));
            Assert.Equal(originalRuntime, await File.ReadAllBytesAsync(RuntimeStore.RecordPath(source)));
            if (catalog && !update)
            {
                Assert.False(File.Exists(servicePath));
                Assert.Equal(0, await ServiceRunner.RunOnceAsync(stillActive, CancellationToken.None));
                Assert.Equal(RuntimeStore.InstallationId(source), RuntimeServiceState.Read(stillActive)?.InstallationId);
                originalService = await File.ReadAllBytesAsync(servicePath);
            }
            else if (originalService is not null) Assert.Equal(originalService, await File.ReadAllBytesAsync(servicePath));
            RuntimeServiceState.RequireLaunch(source, serviceStart: false);

            PortableInstallLocation.ReinstallBoundary.Value = priorHook;
            var retry = await Prepare();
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
            if (update)
            {
                retry = await Prepare();
                Publish("3.0.0", 3);
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    change.ReinstallAsync(retry, _ => { }, CancellationToken.None));
                Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));
                Publish("2.0.0", 4);
                retry = await Prepare();
                await change.ReinstallAsync(retry, _ => { }, CancellationToken.None);
            }
            else
                Assert.Equal(0, await Program.MainAsync(["install-location", "set", choice, "--move-installed", "--config", configPath]));
            var active = await LauncherPaths.LoadResolvedAsync(configPath);
            if (viaSeparateDirectory)
            {
                Assert.Equal(storedConfig, new FileInfo(configPath).LinkTarget);
                Assert.Equal(Path.Combine(root, ".state"), active.StateRootDir);
                Assert.True((await JsonFiles.ReadAsync<LauncherConfig>(storedConfig)).PortableInstallLocations?.Count > 0);
            }
            if (selection is { } relocatedRelease) VersionedReleasePaths.Bind(active, relocatedRelease);
            Assert.Equal(plan.Destination.InstallDirectory, active.InstallDir);
            Assert.NotEqual(source.InstallStatePath, active.InstallStatePath);
            Assert.NotEqual(RuntimeStore.InstallationId(source), RuntimeStore.InstallationId(active));
            Assert.Equal(RuntimeState.Quiescent, RuntimeStore.Observe(active).State);
            Assert.Equal("new-install", RuntimeStore.Read(active)?.Origin);
            if (update)
            {
                Assert.Equal(servicePath, RuntimeServiceState.SnapshotPath(active));
                Assert.Null(RuntimeServiceState.Read(active));
                var retained = await LauncherPaths.LoadResolvedAsync(configPath);
                VersionedReleasePaths.Bind(retained, source.SelectedRelease!);
                Assert.Equal(source.InstallDir, retained.InstallDir);
                Assert.Equal(source.InstallStatePath, retained.InstallStatePath);
            }
            else
            {
                Assert.NotEqual(servicePath, RuntimeServiceState.SnapshotPath(active));
                Assert.Equal(RuntimeStore.InstallationId(active), RuntimeServiceState.Read(active)?.InstallationId);
            }
            RuntimeServiceState.RequireLaunch(active, serviceStart: false);
            var activeTicket = RuntimeStore.Begin(active, actor, Environment.ProcessPath!);
            RuntimeStore.AbortBeforeStart(active, activeTicket, actor);
            if (originalService is null) Assert.False(File.Exists(servicePath));
            else Assert.Equal(originalService, await File.ReadAllBytesAsync(servicePath));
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
            separateDestination?.Delete(recursive: true);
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
