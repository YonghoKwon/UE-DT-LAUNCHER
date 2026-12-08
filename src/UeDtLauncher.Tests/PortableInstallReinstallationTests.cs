using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.Extensions.Logging;
using UeDtLauncher.Distribution;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection("Device authentication settings")]
public sealed class PortableInstallReinstallationTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AdoptionPublicationCannotReplaceAFileCreatedAfterTheEmptyCheck(bool preexisting)
    {
        if (!OperatingSystem.IsLinux()) return;
        var work = Directory.CreateTempSubdirectory("uedt-adoption-rename-");
        try
        {
            var stage = work.CreateSubdirectory("stage");
            File.WriteAllText(Path.Combine(stage.FullName, "version.txt"), "signed payload");
            var target = Path.Combine(work.FullName, "target");
            if (preexisting) Directory.CreateDirectory(target);
            Assert.False(Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any());

            Directory.CreateDirectory(target);
            var file = Path.Combine(target, "version.txt");
            File.WriteAllText(file, "operator data");
            Assert.Throws<IOException>(() =>
            {
                if (OperatingSystem.IsLinux())
                    LinuxFileAccess.PublishDirectory(stage.FullName, target, replaceEmpty: preexisting);
            });
            Assert.Equal("operator data", File.ReadAllText(file));
            Assert.Equal("signed payload", File.ReadAllText(Path.Combine(stage.FullName, "version.txt")));
        }
        finally { work.Delete(recursive: true); }
    }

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
    [InlineData("adopt-after-publish", true, false, true)]
    [InlineData("adopt-kill-download", true, false, true)]
    [InlineData("adopt-kill-verify", true, false, true)]
    [InlineData("adopt-kill-before-configuration", true, false, true)]
    [InlineData("adopt-operator-file", true, false, true)]
    [InlineData("adopt-before-publish-file", true, false, true)]
    [InlineData("adopt-mid-publish-collision", true, false, true)]
    [InlineData(null, true, true, true)]
    [InlineData(null, true, true, true, "profile")]
    [InlineData(null, true, true, true, "streaming")]
    [InlineData(null, true, true, true, "profile", true)]
    [InlineData(null, true, true, true, "streaming", true)]
    public async Task SignedRelocationKeepsOriginalAndCanActivateTheVerifiedTarget(string? interruptAt, bool catalog,
        bool update, bool simpleSelection, string? windowsLayout = null, bool verifyLongRelocation = false)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        if (interruptAt?.StartsWith("adopt-", StringComparison.Ordinal) == true && !OperatingSystem.IsLinux()) return;
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var directory = Directory.CreateTempSubdirectory("ulr-");
        var root = directory.FullName;
        var longPathFixture = windowsLayout is not null;
        const string assetPrefix = "Sample/Content/환경/대시보드/합성_윈도우_이동_검증/";
        const string assetSuffix = "/상태_미리보기_Example.uasset";
        var asset = assetPrefix + new string('가', 132 - assetPrefix.Length - assetSuffix.Length) + assetSuffix;
        if (longPathFixture)
            Assert.All(asset.Split('/'), component => Assert.InRange(Encoding.UTF8.GetByteCount(component), 1, 255));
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
        var offeredPayload = payload;
        var corruptAsset = false;
        string manifest = "", signature = "";
        byte[] catalogJson = [];
        string catalogSignature = "";
        DevicePublicKey? device = null;
        DeviceAuthenticationState? authentication = null;
        bool allow = true;
        string Sign(byte[] data) => JsonSerializer.Serialize(new DetachedSignatureEnvelope
        {
            KeyId = keyId, Signature = Convert.ToBase64String(signer.SignData(data, HashAlgorithmName.SHA256))
        }, JsonFiles.Options);
        IResult Authorize(HttpContext http, Func<RequestSignatureContext?, IResult> response)
        {
            if (!allow) return Results.Unauthorized();
            if (!simpleSelection) return http.Request.Headers.Authorization == $"Bearer {tokenValue}"
                ? response(null) : Results.Unauthorized();
            if (device is null || authentication is null) return Results.Unauthorized();
            var request = http.Request;
            string? range = request.Headers.Range;
            var target = RequestSignatures.Target(new Uri(request.GetEncodedUrl()));
            var proof = RequestSignatures.Parse(request.Headers["Signature-Input"].ToString(), request.Method, target, range is not null);
            var challenge = request.Headers[RequestSignatures.ChallengeHeader].ToString();
            if (proof.KeyId != device.KeyId || !authentication.TryValidate(challenge, proof.KeyId, out var deadline) ||
                !RequestSignatures.Verify(proof, challenge, range, request.Headers["Signature"].ToString(), device.PublicKeyPem) ||
                authentication.Consume(proof.KeyId, proof.Nonce, deadline) is not null)
                return Results.Unauthorized();
            return response(proof);
        }
        app.MapGet("/api/v1/auth/challenge", (HttpContext http) =>
            device is { } key && authentication is not null && http.Request.Query["keyId"] == key.KeyId
                ? Results.Json(new AuthChallenge(authentication.Issue(key.KeyId)), JsonFiles.Options) : Results.Unauthorized());
        app.MapGet("/manifest.json", (HttpContext http) => Authorize(http, _ => Results.Text(manifest, "application/json")));
        app.MapGet("/manifest.sig", (HttpContext http) => Authorize(http, _ => Results.Text(signature)));
        app.MapGet("/game.exe", (HttpContext http) => Authorize(http, _ => Results.Bytes(offeredPayload)));
        app.MapGet("/asset", (HttpContext http) => Authorize(http, _ =>
            Results.Bytes(corruptAsset ? new byte[offeredPayload.Length] : offeredPayload)));
        app.MapGet("/api/v1/catalog", (HttpContext http) => Authorize(http, proof =>
        {
            CatalogRequestBinding? binding = null;
            if (proof is not null)
            {
                var hash = Convert.ToHexString(SHA256.HashData(catalogJson)).ToLowerInvariant();
                binding = new(proof.KeyId, proof.Nonce, proof.Method, proof.TargetUri, hash, Sign(RequestSignatures.BindingBytes(proof, hash)));
            }
            return Results.Json(new DistributionEnvelope(Convert.ToBase64String(catalogJson), catalogSignature, binding), JsonFiles.Options);
        }));

        try
        {
            Environment.SetEnvironmentVariable(overrideName, Path.Combine(root, "credentials"));
            if (simpleSelection) device = DeviceCredentials.Generate(credentialName, "reinstall-test-device");
            else CredentialStore.Save(credentialName, tokenValue);
            await app.StartAsync();
            var origin = Assert.Single(app.Urls);
            if (simpleSelection) authentication = new DeviceAuthenticationState(origin);
            void Publish(string version, int sequence)
            {
                offeredPayload = simpleSelection && version != "1.0.0" ? "different payload for v1.1.0"u8.ToArray() : payload;
                var sha256 = Convert.ToHexString(SHA256.HashData(offeredPayload));
                List<ManifestFile> files = [new() { Path = "game.exe", Url = origin + "/game.exe", Size = offeredPayload.Length,
                    Sha256 = sha256, Executable = true }];
                if (longPathFixture)
                    files.Add(new() { Path = asset, Url = origin + "/asset", Size = offeredPayload.Length, Sha256 = sha256 });
                manifest = JsonSerializer.Serialize(new LauncherManifest
                {
                    AppId = "demo", Version = version, Platform = platform, EntryPoint = "game.exe",
                    Files = files
                }, JsonFiles.Options);
                var manifestBytes = Encoding.UTF8.GetBytes(manifest);
                signature = simpleSelection ? Sign(manifestBytes) : Convert.ToBase64String(signer.SignData(manifestBytes, HashAlgorithmName.SHA256));
                if (!catalog) return;
                catalogJson = JsonSerializer.SerializeToUtf8Bytes(new DistributionCatalog
                {
                    SchemaVersion = 2, Sequence = sequence, IssuedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                    ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1).ToString("O"),
                    Projects = [new() { ProjectId = "demo", Releases = [new()
                    {
                        Version = version, IsLatest = true, Platform = platform,
                        ManifestUrl = origin + "/manifest.json", ManifestSignatureUrl = origin + "/manifest.sig"
                    }] }]
                }, JsonFiles.Options);
                catalogSignature = Sign(catalogJson);
            }
            Publish("1.0.0", 1);
            var profile = Path.Combine(root, "LocalAppData", "SampleLauncher", "Windows");
            var launcherFolder = windowsLayout switch
            {
                "profile" => profile,
                "streaming" => Path.Combine(root, "remote", "Streaming", "Launcher", "SampleLauncher", "windows"),
                _ => root
            };
            var configPath = Path.Combine(Directory.CreateDirectory(launcherFolder).FullName, "launcher.json");
            var viaSeparateDirectory = OperatingSystem.IsLinux() && catalog && !longPathFixture;
            var storedConfig = viaSeparateDirectory
                ? Path.Combine(Directory.CreateDirectory(Path.Combine(root, "settings")).FullName, "launcher.json")
                : configPath;
            var certificatePath = Path.Combine(root, "test.cer");
            var publicKeyPath = Path.Combine(root, "manifest.pem");
            await File.WriteAllBytesAsync(certificatePath, certificate.Export(X509ContentType.Cert));
            await File.WriteAllTextAsync(publicKeyPath, signer.ExportSubjectPublicKeyInfoPem());
            var registeredConfig = simpleSelection
                ? LauncherConfigurationTemplates.Distribution(new(ServerUrl: origin, ProjectId: "demo", Platform: platform,
                    DeploymentMode: "portable", CredentialName: credentialName, SigningKeyId: keyId, PublicKeyPath: publicKeyPath))
                : new LauncherConfig
            {
                ProjectId = "demo", SchemaVersion = 3, ManifestUrl = origin + "/manifest.json",
                ManifestSignatureUrl = origin + "/manifest.sig", ManifestPublicKeyPath = publicKeyPath, RequireSignedManifests = true,
                DistributionServerUrl = catalog ? origin : null,
                Security = new() { CustomCaCertificatePath = certificatePath, CredentialName = credentialName,
                    TrustedSigningKeys = [new() { KeyId = keyId, PublicKeyPath = publicKeyPath }] },
                InstallDir = "original",
                ServiceMode = new() { AutoRestartApp = false }
            };
            registeredConfig.Security.CustomCaCertificatePath = certificatePath;
            if (simpleSelection)
            {
                var historical = JsonSerializer.SerializeToNode(registeredConfig, JsonFiles.Options)!.AsObject();
                // Published General 1.1.0 uses the same registration factory and omits this later optional field.
                historical["security"]!.AsObject().Remove("sevenZipExecutablePath");
                historical.Remove("portableShortInstallRoot");
                historical["installDir"] = "app";
                if (longPathFixture)
                {
                    historical["installDir"] = Path.Combine(root, "a");
                    historical["stateRootDir"] = Path.Combine(profile, ".state");
                    // Force writes through the manifest-relative download scratch path.
                    historical["performance"]!.AsObject()["resumeCacheBytes"] = 0;
                }
                await JsonFiles.WriteAsync(storedConfig, historical);
            }
            else
            {
                registeredConfig.LaunchAfterUpdate = false;
                await JsonFiles.WriteAsync(storedConfig, registeredConfig);
            }
            if (viaSeparateDirectory) File.CreateSymbolicLink(configPath, storedConfig);

            if (!simpleSelection)
            {
                var initial = Directory.CreateDirectory(Path.Combine(root, "first location")).FullName;
                Assert.Equal(0, await Program.MainAsync(["install-location", "set", initial, "--config", configPath]));
                Assert.Equal(0, await Program.MainAsync(["install-location", "show", "--config", configPath]));
            }
            var source = await LauncherPaths.LoadResolvedAsync(configPath);
            if (viaSeparateDirectory) Assert.Equal(Path.Combine(root, ".state"), source.StateRootDir);
            source.LaunchAfterUpdate = false;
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
            if (interruptAt?.StartsWith("adopt-kill-", StringComparison.Ordinal) == true)
            {
                if (!OperatingSystem.IsLinux()) return;
                var boundary = interruptAt["adopt-kill-".Length..];
                var destination = Path.Combine(root, "interrupted-simple");
                Directory.CreateDirectory(destination);
                var launcherArgs = new[] { "install-location", "adopt", destination, "--config", configPath, "--apply" };
                var folder = new DirectoryInfo(AppContext.BaseDirectory);
                while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "UeDtLauncher.sln"))) folder = folder.Parent;
                Assert.NotNull(folder);
                var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
                var executable = Path.Combine(folder.FullName, "tools", "LauncherUpdateTrialFixture", "bin",
                    configuration, "net8.0", "LauncherUpdateTrialFixture");
                var start = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false };
                start.ArgumentList.Add("--kill-adoption-at");
                start.ArgumentList.Add(boundary);
                foreach (var argument in launcherArgs) start.ArgumentList.Add(argument);
                using var child = System.Diagnostics.Process.Start(start)!;
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try { await child.WaitForExitAsync(deadline.Token); }
                finally { if (!child.HasExited) child.Kill(); }
                Assert.Equal(137, child.ExitCode);
                Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));
                var previousWork = Assert.Single(Directory.EnumerateDirectories(destination, ".uedt-adopt-*"));
                Assert.Equal(boundary == "before-configuration", File.Exists(Path.Combine(destination, "game.exe")));
                var paths = PortableInstallLocation.InterruptedAdoptionPaths(source, configPath, destination, "simple", configuredDestination: false);
                Assert.NotEmpty(paths);
                Assert.Equal(1, await Program.MainAsync(launcherArgs));
                Assert.True(Directory.Exists(previousWork));
                Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));
                foreach (var path in paths)
                {
                    var backup = path != destination && SafePath.IsInside(destination, path, StringComparison.Ordinal)
                        ? Path.Combine(root, Path.GetFileName(path) + ".operator-backup")
                        : path + ".operator-backup";
                    Directory.Move(path, backup);
                }
                Directory.CreateDirectory(destination);
                var downloads = 0;
                var observer = PortableInstallLocation.AdoptionBoundary.Value;
                try
                {
                    PortableInstallLocation.AdoptionBoundary.Value = (phase, _) =>
                    {
                        if (phase == "download") downloads++;
                    };
                    var retryCode = await Program.MainAsync(launcherArgs);
                    var logs = retryCode == 0 ? "" : string.Join(Environment.NewLine, Directory.EnumerateFiles(source.LogDir, "*.log")
                        .SelectMany(path => File.ReadLines(path).TakeLast(12)));
                    Assert.True(retryCode == 0, logs);
                }
                finally { PortableInstallLocation.AdoptionBoundary.Value = observer; }
                Assert.True(downloads > 0);
                Assert.False(Directory.Exists(previousWork));
                Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(destination, "game.exe")));
                var activatedBytes = await File.ReadAllBytesAsync(configPath);
                Assert.False(originalBytes.AsSpan().SequenceEqual(activatedBytes));
                Assert.Equal(0, await Program.MainAsync(["doctor", "--verify-install", "--config", configPath]));
                return;
            }
            if (interruptAt is "adopt-before-publish-file" or "adopt-mid-publish-collision")
            {
                var destination = Directory.CreateDirectory(Path.Combine(root, "publication-collision")).FullName;
                var userFile = Path.Combine(destination, "game.exe");
                var hook = PortableInstallLocation.AdoptionBoundary.Value;
                var phaseToChange = interruptAt == "adopt-before-publish-file" ? "before-publish" : "moved";
                var injected = false;
                try
                {
                    PortableInstallLocation.AdoptionBoundary.Value = (phase, _) =>
                    {
                        if (phase != phaseToChange || injected) return;
                        File.WriteAllText(userFile, "operator data");
                        injected = true;
                    };
                    Assert.Equal(1, await Program.MainAsync(["install-location", "adopt", destination,
                        "--config", configPath, "--apply"]));
                }
                finally { PortableInstallLocation.AdoptionBoundary.Value = hook; }
                Assert.True(injected);
                Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));
                Assert.Equal("operator data", await File.ReadAllTextAsync(userFile));
                Assert.False(Directory.Exists(Path.Combine(destination, ".uedt-simple")));
                if (phaseToChange == "moved")
                {
                    var work = Assert.Single(Directory.EnumerateDirectories(destination, ".uedt-adopt-*"));
                    Assert.True(Directory.Exists(Path.Combine(work, "payload", ".uedt-simple")));
                }
                return;
            }
            if (interruptAt is "adopt-after-publish" or "adopt-operator-file")
            {
                if (!OperatingSystem.IsLinux()) return;
                var replacePayload = interruptAt == "adopt-operator-file";
                foreach (var layout in new[] { "simple", "versioned" })
                {
                    var destination = Path.Combine(root, "adoption-" + layout);
                    LinuxFileAccess.Identity? identity = null;
                    if (layout == "versioned")
                    {
                        Directory.CreateDirectory(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                        identity = LinuxFileAccess.InspectDirectory(destination);
                    }
                    var published = false;
                    var installedFile = layout == "simple" ? Path.Combine(destination, "game.exe") :
                        SafePath.ResolveInside(destination, source.SelectedRelease!.ReleaseId + "/game.exe");
                    var hook = PortableInstallLocation.AdoptionBoundary.Value;
                    try
                    {
                        PortableInstallLocation.AdoptionBoundary.Value = (phase, _) =>
                        {
                            if (phase != (replacePayload ? "published" : "before-configuration")) return;
                            published = File.Exists(installedFile);
                            if (replacePayload)
                            {
                                var replacement = installedFile + ".operator";
                                File.WriteAllText(replacement, "operator data");
                                File.Move(replacement, installedFile, overwrite: true);
                            }
                            else throw new IOException("Injected configuration publication failure.");
                        };
                        Assert.Equal(1, await Program.MainAsync(["install-location", "adopt", destination,
                            "--config", configPath, "--layout", layout, "--apply"]));
                    }
                    finally { PortableInstallLocation.AdoptionBoundary.Value = hook; }
                    Assert.True(published);
                    Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));
                    Assert.Equal(originalRuntime, await File.ReadAllBytesAsync(RuntimeStore.RecordPath(source)));
                    Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(source.InstallDir, "game.exe")));
                    if (replacePayload)
                    {
                        Assert.Equal("operator data", await File.ReadAllTextAsync(installedFile));
                        Assert.Equal(1, await Program.MainAsync(["install-location", "adopt", destination,
                            "--config", configPath, "--layout", layout, "--apply"]));
                        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));
                        Assert.Equal("operator data", await File.ReadAllTextAsync(installedFile));
                        return;
                    }
                    Assert.False(File.Exists(installedFile));
                    if (layout == "versioned")
                    {
                        var work = Assert.Single(Directory.EnumerateFileSystemEntries(destination));
                        Assert.True(LinuxAdoptionPath.IsWorkName(Path.GetFileName(work)));
                        Assert.Equal(identity!.Value.Inode, LinuxFileAccess.InspectDirectory(destination).Inode);
                        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(destination));
                    }
                }
                return;
            }
            if (simpleSelection)
            {
                var oldContext = new LauncherUiOperationContext(false, "demo", "prod", "stable", platform, "latest", null,
                    source.SelectedRelease);
                var oldDisplay = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                Assert.Equal((3, "request-signature-v1", "portable", longPathFixture ? Path.Combine(root, "a") : "app", ".state", "logs"),
                    (oldDisplay.SchemaVersion, oldDisplay.Security.AuthenticationMode, oldDisplay.DeploymentMode,
                        oldDisplay.InstallDir, longPathFixture ? Path.GetFileName(oldDisplay.StateRootDir) : oldDisplay.StateRootDir,
                        oldDisplay.LogDir));
                if (longPathFixture) Assert.Equal(Path.Combine(profile, ".state"), source.StateRootDir);
                var oldChange = await PortableInstallLocation.ReadAsync(configPath, oldDisplay, oldContext, CancellationToken.None);
                var oldActor = RuntimeIdentities.Current();
                var oldRegistry = new OperationRegistry(Path.Combine(source.StateRootDir, "operations"));
                OperationStatus Interrupted()
                {
                    var id = Guid.NewGuid().ToString("N");
                    using (var operation = oldRegistry.Begin(id, oldActor, source.SelectedRelease))
                    {
                        operation.Bind(source.SelectedRelease, ResumeCache.Digest(manifest));
                        operation.Phase("Downloading");
                    }
                    return oldRegistry.Inspect(id, oldActor);
                }
                var normal = Interrupted();
                var completed = await oldChange.ResolveBlockedOperationAsync(normal, resume: true, _ => { }, null,
                    (_, _) => Task.FromResult(false), CancellationToken.None);
                Assert.Equal(LauncherUiCompletion.Completed, completed?.Completion);
                Assert.Equal("Discarded", oldRegistry.Inspect(normal.Id, oldActor).Phase);

                var interruptedRecord = Interrupted();
                var failure = new AgentOperationException("file-access-denied", "resume-follow-up-fixture", "Injected post-commit failure");
                var outcome = await oldChange.ResolveBlockedOperationAsync(interruptedRecord, resume: true, progress =>
                {
                    if (progress.Stage == "Complete") throw failure;
                }, null,
                    (_, _) => Task.FromResult(false), CancellationToken.None);
                Assert.Equal("Discarded", oldRegistry.Inspect(interruptedRecord.Id, oldActor).Phase);
                Assert.Equal(LauncherUiCompletion.CommittedRefreshRequired, outcome?.Completion);
                Assert.Same(failure, outcome?.FollowUpFailure?.Error);
                var (uiError, guidance) = MainWindow.RelocationResumeFollowUp(outcome!.FollowUpFailure);
                Assert.Equal("resume-follow-up-fixture", uiError.SupportId);
                Assert.Contains("설치 작업을 완료했습니다.", guidance);
                Assert.Contains("지원 ID: resume-follow-up-fixture", guidance);

                var unarchived = Interrupted();
                var archiveCollision = Directory.CreateDirectory(Path.Combine(source.StateRootDir, "operations", "archive",
                    unarchived.Id + ".json")).FullName;
                var archiveWarning = await oldChange.ResolveBlockedOperationAsync(unarchived, resume: true, _ => { }, null,
                    (_, _) => Task.FromResult(false), CancellationToken.None);
                Assert.Equal(LauncherUiCompletion.CommittedRefreshRequired, archiveWarning?.Completion);
                Assert.Equal("OperationArchive", archiveWarning?.FollowUpFailure?.Stage);
                Assert.Contains("이전 작업 기록을 정리하지 못했습니다.", MainWindow.RelocationResumeFollowUp(archiveWarning!.FollowUpFailure).Message);
                Assert.Equal(unarchived, oldRegistry.Inspect(unarchived.Id, oldActor));
                Directory.Delete(archiveCollision);
                await oldChange.ResolveBlockedOperationAsync(unarchived, resume: false, _ => { }, null,
                    (_, _) => Task.FromResult(false), CancellationToken.None);

                Publish("1.1.0", 2);
                var recommended = source.SelectedRelease! with { Version = "1.1.0" };
                var simpleChange = await PortableInstallLocation.ReadAsync(configPath, oldDisplay,
                    oldContext with { Selection = recommended }, CancellationToken.None);
                var logConflict = Assert.Throws<InstallPathConflictException>(() => simpleChange.PreflightSimpleFolder(source.LogDir));
                Assert.Equal("로그 폴더", logConflict.Label);
                Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));

                if (Environment.GetEnvironmentVariable("UE_DT_TEST_RELOCATION_DESTINATION_ROOT") is { } volume)
                    separateDestination = Directory.CreateDirectory(Path.Combine(volume, "uedt-r4-relocation-" + Guid.NewGuid().ToString("N")));
                var nextChoice = Directory.CreateDirectory(Path.Combine(separateDestination?.FullName ?? root, "next-choice")).FullName;
                if (verifyLongRelocation)
                {
                    Assert.Equal(132, asset.Length);
                    var relocationChoice = Directory.CreateDirectory(Path.Combine(separateDestination?.FullName ?? root, "v")).FullName;
                    simpleChange.PreflightReinstallFolder(relocationChoice, source.SelectedRelease);
                    var move = await simpleChange.PrepareReinstallAsync(relocationChoice, CancellationToken.None, source.SelectedRelease);
                    if (OperatingSystem.IsWindows())
                    {
                        Assert.True(SafePath.ResolveInside(move.Destination.InstallDirectory, asset).Length <= 259);
                        Assert.True((SafePath.ResolveInside(move.Target.StagingDir, asset) + ".download-" + new string('0', 32)).Length > 259);
                    }
                    PortableInstallLocation.ReinstallBoundary.Value = stage =>
                    {
                        if (stage == "target-installed") throw new IOException("simulated interruption");
                    };
                    var interruptedMove = await Assert.ThrowsAsync<IOException>(() =>
                        simpleChange.ReinstallAsync(move, _ => { }, CancellationToken.None));
                    Assert.Equal("simulated interruption", interruptedMove.Message);
                    Assert.Equal(originalBytes, await File.ReadAllBytesAsync(configPath));
                    Assert.Equal(originalRuntime, await File.ReadAllBytesAsync(RuntimeStore.RecordPath(source)));
                    Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(source.InstallDir, asset)));
                    PortableInstallLocation.ReinstallBoundary.Value = priorHook;
                    var resume = await simpleChange.PrepareReinstallAsync(relocationChoice, CancellationToken.None, source.SelectedRelease);
                    Assert.True(resume.Resuming);
                    await simpleChange.ReinstallAsync(resume, _ => { }, CancellationToken.None);
                    Assert.Equal(offeredPayload, await File.ReadAllBytesAsync(Path.Combine(move.Target.InstallDir, asset)));
                    var activated = await LauncherPaths.LoadResolvedAsync(configPath);
                    VersionedReleasePaths.Bind(activated, recommended);
                    Assert.Equal(move.Target.InstallDir, activated.InstallDir);
                    Assert.Equal(originalRuntime, await File.ReadAllBytesAsync(RuntimeStore.RecordPath(source)));
                    Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(source.InstallDir, asset)));
                    return;
                }
                var newFolder = Directory.CreateDirectory(Path.Combine(nextChoice + ".previous", "new simple folder")).FullName;
                simpleChange.PreflightSimpleFolder(newFolder);
                await simpleChange.SetSimpleLayoutAsync(newFolder, simple: true, CancellationToken.None);
                Assert.Empty(Directory.GetFileSystemEntries(newFolder));
                var simpleConfig = await LauncherPaths.LoadResolvedAsync(configPath);
                simpleConfig.LaunchAfterUpdate = false;
                using (var http = SecureHttpClientFactory.Create(simpleConfig)) await CatalogResolver.ResolveAsync(simpleConfig, http);
                Assert.Equal(recommended, simpleConfig.SelectedRelease);
                if (longPathFixture)
                {
                    corruptAsset = true;
                    using var failed = new LauncherEngine(simpleConfig, echoToConsole: false);
                    var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() => failed.RunAsync());
                    Assert.Contains("SHA-256 mismatch", Assert.IsType<IOException>(rejected.InnerException).Message);
                    Assert.Empty(Directory.GetFileSystemEntries(newFolder));
                    Assert.False(Directory.Exists(newFolder + ".previous"));
                    Assert.Equal(originalRuntime, await File.ReadAllBytesAsync(RuntimeStore.RecordPath(source)));
                    Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(source.InstallDir, asset)));
                    corruptAsset = false;
                }
                using (var engine = new LauncherEngine(simpleConfig, echoToConsole: false)) await engine.RunAsync();
                Assert.Equal(newFolder, simpleConfig.InstallDir);
                Assert.NotEqual(payload, offeredPayload);
                Assert.Equal(offeredPayload, await File.ReadAllBytesAsync(Path.Combine(newFolder, "game.exe")));
                Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(source.InstallDir, "game.exe")));
                if (longPathFixture)
                {
                    Assert.Equal(132, asset.Length);
                    if (OperatingSystem.IsWindows())
                    {
                        var stage = simpleConfig.SimpleLayout!.CreateDetachedStage(simpleConfig, new string('0', 32));
                        Assert.True(SafePath.ResolveInside(newFolder, asset).Length <= 259);
                        Assert.True((SafePath.ResolveInside(stage.StagingDir, asset) + ".download-" + new string('0', 32)).Length > 259);
                    }
                    Assert.Equal(offeredPayload, await File.ReadAllBytesAsync(Path.Combine(newFolder, asset)));
                    Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(source.InstallDir, asset)));
                }

                var previous = Directory.CreateDirectory(newFolder + ".previous").FullName;
                var marker = Path.Combine(previous, "backup-marker.txt");
                await File.WriteAllTextAsync(marker, "preserved backup");
                var nested = Directory.CreateDirectory(Path.Combine(previous, "empty")).FullName;
                var stored = await File.ReadAllBytesAsync(configPath);
                var simpleDisplay = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                var reselect = await PortableInstallLocation.ReadAsync(configPath, simpleDisplay,
                    oldContext with { Selection = recommended }, CancellationToken.None);
                await ExpectOverlap(nested, "기존 직전 보관 폴더", previous, candidateIsPrevious: false);
                await ExpectOverlap(previous, "기존 직전 보관 폴더", previous, candidateIsPrevious: false);
                await ExpectOverlap(nextChoice, "선택한 버전의 설치 폴더", newFolder, candidateIsPrevious: true);

                async Task ExpectOverlap(string candidate, string label, string protectedPath, bool candidateIsPrevious)
                {
                    var preflightError = Assert.Throws<InstallPathConflictException>(() => reselect.PreflightSimpleFolder(candidate));
                    var saveError = await Assert.ThrowsAsync<InstallPathConflictException>(() =>
                        reselect.SetSimpleLayoutAsync(candidate, simple: true, CancellationToken.None));
                    foreach (var error in new[] { preflightError, saveError })
                    {
                        Assert.Equal(label, error.Label);
                        Assert.Equal(protectedPath, error.ProtectedPath);
                        Assert.Equal(candidateIsPrevious, error.Previous);
                    }
                }
                Assert.Equal(stored, await File.ReadAllBytesAsync(configPath));
                Assert.Equal("preserved backup", await File.ReadAllTextAsync(marker));
                Assert.Empty(Directory.GetFileSystemEntries(nested));
                return;
            }
            if (update) Publish("2.0.0", 2);
            var selection = update ? source.SelectedRelease! with { Version = "2.0.0" } : source.SelectedRelease;
            var context = new LauncherUiOperationContext(false, "demo", "prod", "stable", platform, "latest", null, selection);
            var choice = Directory.CreateDirectory(Path.Combine(root, "new location")).FullName;
            if (!catalog)
            {
                var protectedRoot = Directory.CreateDirectory(Path.Combine(root, "other project")).FullName;
                var nested = Directory.CreateDirectory(Path.Combine(protectedRoot, "empty")).FullName;
                var direct = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                PortableInstallLocations.Set(direct, PortableInstallLocations.LegacyKey("other", platform),
                    new(protectedRoot, Guid.NewGuid().ToString("N")));
                await JsonFiles.WriteAsync(configPath, direct);
                var guarded = await PortableInstallLocation.ReadAsync(configPath, direct, context, CancellationToken.None);
                var protectedConfig = await File.ReadAllBytesAsync(configPath);
                Assert.Throws<InstallPathConflictException>(() => guarded.PreflightReinstallFolder(nested, null));
                await Assert.ThrowsAsync<InstallPathConflictException>(() => guarded.PrepareReinstallAsync(nested, CancellationToken.None));
                Assert.Equal(protectedConfig, await File.ReadAllBytesAsync(configPath));
                Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(source.InstallDir, "game.exe")));
                Assert.Empty(Directory.EnumerateFileSystemEntries(nested));
                await File.WriteAllBytesAsync(configPath, originalBytes);
            }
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
            authentication?.Dispose();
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
