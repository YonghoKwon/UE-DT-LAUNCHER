using System.Net;
using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Avalonia.Headless;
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
    [InlineData("intent-written", true, true, false)]
    [InlineData("before-activation", true, true, false)]
    [InlineData(null, true, true, true)]
    [InlineData(null, true, true, true, "profile")]
    [InlineData(null, true, true, true, "streaming")]
    [InlineData(null, true, true, true, "profile", true)]
    [InlineData(null, true, true, true, "streaming", true)]
    [InlineData("short-install", true, false, true, "profile", true)]
    [InlineData("short-install-removal", true, false, true, "profile", true)]
    [InlineData("short-install-default-root", true, false, true, "profile", true)]
    [InlineData("short-install-simple", true, false, true, "profile", true)]
    [InlineData("short-install-runtime", true, false, true, "profile", true)]
    [InlineData("short-install-occupied", true, false, true, "profile", true)]
    [InlineData("short-install-unplaced-conflict", true, false, true, "profile", true)]
    [InlineData("short-install-replaced-conflict", true, false, true, "profile", true)]
    [InlineData("recommendation-changed", true, false, true, "profile", true)]
    public async Task SignedRelocationKeepsOriginalAndCanActivateTheVerifiedTarget(string? interruptAt, bool catalog,
        bool update, bool simpleSelection, string? windowsLayout = null, bool verifyLongRelocation = false)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var shortInstall = interruptAt is "short-install" or "short-install-removal" or "short-install-default-root" or "short-install-simple" or "short-install-runtime" or
            "short-install-occupied" or "short-install-unplaced-conflict" or "short-install-replaced-conflict" or "recommendation-changed";
        var launchShortInstall = interruptAt == "short-install-runtime";
        if (shortInstall && !OperatingSystem.IsWindows()) return;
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
        var runtimePayload = new Dictionary<string, byte[]>();
        if (launchShortInstall)
        {
            var buildDirectory = new DirectoryInfo(AppContext.BaseDirectory);
            var configuration = buildDirectory.Parent!.Name;
            var repo = buildDirectory.Parent.Parent!.Parent!.Parent!.Parent!.FullName;
            var bin = Path.Combine(repo, "tools", "SyntheticGuiApp", "bin", configuration, "net8.0");
            foreach (var name in new[] { "SyntheticGuiApp.exe", "SyntheticGuiApp.dll", "SyntheticGuiApp.runtimeconfig.json", "SyntheticGuiApp.deps.json" })
                runtimePayload.Add(name, File.ReadAllBytes(Path.Combine(bin, name)));
            runtimePayload.Add("version.txt", "1.0.0"u8.ToArray());
        }
        var offeredPayload = payload;
        var corruptAsset = false;
        string manifest = "", signature = "";
        byte[] catalogJson = [];
        string catalogSignature = "";
        DevicePublicKey? device = null;
        DeviceAuthenticationState? authentication = null;
        bool allow = true;
        int payloadRequests = 0;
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
        app.MapGet("/game.exe", (HttpContext http) => Authorize(http, _ =>
        {
            Interlocked.Increment(ref payloadRequests);
            return Results.Bytes(offeredPayload);
        }));
        app.MapGet("/asset", (HttpContext http) => Authorize(http, _ =>
        {
            Interlocked.Increment(ref payloadRequests);
            return Results.Bytes(corruptAsset ? new byte[offeredPayload.Length] : offeredPayload);
        }));
        app.MapGet("/runtime-payload/{name}", (HttpContext http, string name) => Authorize(http, _ => Results.Bytes(runtimePayload[name])));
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
            void Publish(string version, int sequence, byte[]? replacement = null)
            {
                offeredPayload = replacement ?? (simpleSelection && version != "1.0.0" ? "different payload for v1.1.0"u8.ToArray() : payload);
                var sha256 = Convert.ToHexString(SHA256.HashData(offeredPayload));
                List<ManifestFile> files = [new() { Path = "game.exe", Url = origin + "/game.exe", Size = offeredPayload.Length,
                    Sha256 = sha256, Executable = true }];
                if (longPathFixture)
                    files.Add(new() { Path = asset, Url = origin + "/asset", Size = offeredPayload.Length, Sha256 = sha256 });
                files.AddRange(runtimePayload.Select(item => new ManifestFile
                {
                    Path = item.Key, Url = origin + "/runtime-payload/" + item.Key, Size = item.Value.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(item.Value)), Executable = item.Key.EndsWith(".exe", StringComparison.Ordinal)
                }));
                manifest = JsonSerializer.Serialize(new LauncherManifest
                {
                    AppId = "demo", Version = version, Platform = platform, EntryPoint = launchShortInstall ? "SyntheticGuiApp.exe" : "game.exe",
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
                if (shortInstall)
                {
                    var useSimple = interruptAt is "short-install-simple" or "short-install-runtime";
                    var suffix = useSimple ? $"demo/{platform}" : new ReleaseSelection("demo", "prod", "stable", platform, "1.0.0").ReleaseId;
                    var baseLength = Path.Combine(root, suffix, asset).Length;
                    historical[useSimple ? "portableShortInstallRoot" : "installDir"] = Path.Combine(root, new string('길', 260 - baseLength));
                    if (interruptAt == "short-install-default-root")
                    {
                        historical["portableShortInstallRoot"] = Path.Combine(root, "v");
                        historical["portableInstallLayouts"] = JsonSerializer.SerializeToNode(new Dictionary<string, string>
                        {
                            [PortableInstallLocations.ShortKey("demo", "prod", "stable", platform)] = historical["installDir"]!.GetValue<string>()
                        });
                    }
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
            if (OperatingSystem.IsWindows() && shortInstall)
            {
                Assert.Equal([@"C:\short", @"D:\DT", @"C:\DT", @"E:\DT"],
                    PortableInstallLocation.ShortInstallRoots(@"C:\short", [@"C:\", @"E:\", @"D:\"]));
                Assert.Equal([@"C:\DT"], PortableInstallLocation.ShortInstallRoots(null, [@"C:\"]));
                var before = await File.ReadAllBytesAsync(configPath);
                var selected = source.SelectedRelease!;
                var shortContext = new LauncherUiOperationContext(false, "demo", "prod", "stable", platform, "latest", null, selected);
                var shortDisplay = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                using var failed = new LauncherEngine(source, echoToConsole: false);
                var error = await Assert.ThrowsAsync<InstallPathLengthException>(() => failed.RunAsync());
                Assert.Contains("261자", error.Cause);
                Assert.Equal(0, Volatile.Read(ref payloadRequests));
                var verified = Assert.IsType<ManifestDocument>(error.VerifiedManifest);
                var edit = await PortableInstallLocation.ReadAsync(configPath, shortDisplay, shortContext, CancellationToken.None);
                var old = Directory.CreateDirectory(Path.Combine(root, "1.1.x")).FullName;
                var sentinel = Path.Combine(old, "keep.txt");
                await File.WriteAllTextAsync(sentinel, "previous launcher and app");
                Assert.Throws<IOException>(() => edit.PrepareShortInstall(source, verified, old));
                var readOnly = Directory.CreateDirectory(Path.Combine(root, "d"));
                using (var identity = WindowsIdentity.GetCurrent())
                {
                    var originalAcl = readOnly.GetAccessControl();
                    var restricted = readOnly.GetAccessControl();
                    restricted.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.CreateDirectories, AccessControlType.Deny));
                    readOnly.SetAccessControl(restricted);
                    try { Assert.Throws<UnauthorizedAccessException>(() => edit.PrepareShortInstall(source, verified, readOnly.FullName)); }
                    finally { readOnly.SetAccessControl(originalAcl); }
                }
                var removalFixture = interruptAt == "short-install-removal";
                var destination = Path.Combine(root, "v");
                if (removalFixture)
                {
                    // Keep the fixture as short as the neighboring relocation case, even with CI's deep TEMP.
                    var parent = AppRemovalAclTests.InstallParentWithInheritedModify(root, "p");
                    destination = Assert.Single(PortableInstallLocation.ShortInstallRoots(null, [parent]));
                }
                var proposal = edit.PrepareShortInstall(source, verified, destination);
                Assert.False(Directory.Exists(proposal.Destination.Root));
                Assert.Throws<IOException>(() => PortableInstallLocation.ValidateDestination(proposal.Destination, _ => 0, allowNewRoot: true));
                if (interruptAt == "recommendation-changed")
                {
                    Publish("1.1.0", 2);
                    var changed = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                        edit.ConfirmShortInstallAsync(proposal, CancellationToken.None));
                    Assert.Contains("권장 배포가 바뀌었습니다", changed.Message);
                    Assert.Equal(before, await File.ReadAllBytesAsync(configPath));
                    Assert.Equal(0, Volatile.Read(ref payloadRequests));
                }
                else
                {
                    await AssertFixtureCliAsync(0, "install-location", "set", proposal.Destination.Root, "--new-install", "--config", configPath);
                    if (interruptAt is "short-install-occupied" or "short-install-unplaced-conflict" or "short-install-replaced-conflict")
                    {
                        var added = Path.Combine(Directory.CreateDirectory(proposal.Destination.InstallDirectory).FullName, "game.exe");
                        await File.WriteAllTextAsync(added, "user-owned file");
                        await AssertFixtureCliAsync(1, "run", "--no-launch", "--config", configPath);
                        Assert.Equal("user-owned file", await File.ReadAllTextAsync(added));
                        Assert.Equal(0, Volatile.Read(ref payloadRequests));
                        File.Delete(added);
                        var cancelled = await LauncherPaths.LoadResolvedAsync(configPath);
                        using var cancel = new CancellationTokenSource();
                        await Assert.ThrowsAsync<LauncherUiCancelledException>(() => new LauncherUiBackend().ExecuteAsync(shortContext,
                            cancelled, false, false, value => { if (value.Stage == "Download") cancel.Cancel(); }, null, cancel.Token));
                        Assert.Equal(0, Volatile.Read(ref payloadRequests));
                        await File.WriteAllTextAsync(added, "user-owned file");
                        await AssertFixtureCliAsync(1, "run", "--no-launch", "--config", configPath);
                        Assert.Equal("user-owned file", await File.ReadAllTextAsync(added));
                        Assert.Equal(0, Volatile.Read(ref payloadRequests));
                        File.Delete(added);

                        using (var http = SecureHttpClientFactory.Create(cancelled)) await CatalogResolver.ResolveAsync(cancelled, http);
                        var placed = SafePath.ResolveInside(cancelled.InstallDir, asset);
                        string[] transactionFiles = [asset, "game.exe"];
                        using (var lease = InstallationMutationLease.Acquire(cancelled))
                        {
                            var backup = BackupManager.CreateBackupRoot(cancelled.BackupDir);
                            await BackupManager.WriteBackupMetadataAsync(backup, new BackupInfo { AddedPaths = [.. transactionFiles] },
                                cancelled.InstalledManifestPath, cancelled.InstallStatePath);
                            var journal = await UpdateTransactionManager.BeginAsync(cancelled, backup, null, "1.0.0",
                                transactionFiles, CancellationToken.None, lease,
                                verified.Manifest.Files.Select(file => new FirstInstallFile(file.Path, file.Size, file.Sha256)).ToArray());
                            await journal.MarkApplyingAsync(CancellationToken.None);
                            Directory.CreateDirectory(Path.GetDirectoryName(placed)!);
                            await File.WriteAllBytesAsync(placed, offeredPayload);
                        }
                        if (interruptAt is "short-install-unplaced-conflict" or "short-install-replaced-conflict")
                        {
                            var replaced = interruptAt == "short-install-replaced-conflict";
                            var userFile = replaced ? placed : added;
                            var verifiedFile = replaced ? added : placed;
                            if (replaced) await File.WriteAllBytesAsync(added, offeredPayload);
                            await File.WriteAllTextAsync(userFile, "user file copied during interruption");
                            var journalPath = UpdateTransactionManager.JournalPath(cancelled);
                            var originalJournal = await File.ReadAllBytesAsync(journalPath);
                            var failure = await AssertFixtureCliAsync(1, "run", "--no-launch", "--config", configPath);
                            Assert.Contains(Path.GetFileName(userFile), failure);
                            Assert.Contains(cancelled.InstallDir, failure);
                            Assert.Contains("다른 폴더로 옮긴 뒤 다시 설치", failure);
                            Assert.Equal(0, Volatile.Read(ref payloadRequests));
                            Assert.Equal("user file copied during interruption", await File.ReadAllTextAsync(userFile));
                            Assert.Equal(offeredPayload, await File.ReadAllBytesAsync(verifiedFile));
                            Assert.Equal(originalJournal, await File.ReadAllBytesAsync(journalPath));
                            File.Move(userFile, Path.Combine(root, "user-file-kept"));
                        }
                        await AssertFixtureCliAsync(0, "run", "--no-launch", "--config", configPath);
                        Assert.False(File.Exists(UpdateTransactionManager.JournalPath(cancelled)));
                        Assert.Equal(offeredPayload, await File.ReadAllBytesAsync(placed));
                        Assert.Equal(2, Volatile.Read(ref payloadRequests));
                        Publish("1.0.0", 2, "revised signed payload"u8.ToArray());
                        await AssertFixtureCliAsync(0, "run", "--no-launch", "--config", configPath);
                        Assert.Equal(offeredPayload, await File.ReadAllBytesAsync(added));
                        Assert.Equal(4, Volatile.Read(ref payloadRequests));
                        return;
                    }
                    await AssertFixtureCliAsync(0, "run", "--no-launch", "--config", configPath);
                    var target = await LauncherPaths.LoadResolvedAsync(configPath);
                    target.LaunchAfterUpdate = false;
                    using (var http = SecureHttpClientFactory.Create(target)) await CatalogResolver.ResolveAsync(target, http);
                    Assert.Equal(proposal.Destination.InstallDirectory, target.InstallDir);
                    Assert.Equal(offeredPayload, await File.ReadAllBytesAsync(Path.Combine(target.InstallDir, asset)));
                    Assert.Equal(2, Volatile.Read(ref payloadRequests));
                    if (removalFixture)
                    {
                        var removalApp = target.InstallDir;
                        var userFile = Path.Combine(removalApp, "Saved", "Logs", "game.log");
                        var removalRoot = Directory.CreateDirectory(Path.Combine(root, "removal-launcher")).FullName;
                        var account = new WindowsUninstallAccount(Path.Combine(root, "removal-profile"),
                            Path.Combine(root, "removal-receipts"), "general", "", "", "");
                        PortableUninstall Removal() => new(configPath, Path.Combine(removalRoot, "UeDtLauncher.exe"), new(true, false), account);
                        Directory.CreateDirectory(Path.GetDirectoryName(userFile)!);
                        await File.WriteAllTextAsync(userFile, "test execution log");
                        var single = Removal().ReadAppRemoval("demo", removalApp, default);
                        Assert.Null(Assert.Single(single.Targets).Block);
                        Assert.False(Removal().ApplyAppRemoval(single, includeData: false).Incomplete);
                        Assert.False(File.Exists(Path.Combine(removalApp, "game.exe")));
                        Assert.Equal("test execution log", await File.ReadAllTextAsync(userFile));
                        await AssertFixtureCliAsync(0, "run", "--no-launch", "--config", configPath);
                        Assert.True(File.Exists(Path.Combine(removalApp, "game.exe")));
                        Assert.Equal("test execution log", await File.ReadAllTextAsync(userFile));
                        var checkedSingle = Removal().ReadAppRemoval("demo", removalApp, default);
                        Assert.False(Removal().ApplyAppRemoval(checkedSingle, includeData: true).Incomplete);
                        Assert.False(Directory.Exists(removalApp));
                        await AssertFixtureCliAsync(0, "run", "--no-launch", "--config", configPath);
                        Assert.True(File.Exists(Path.Combine(removalApp, "game.exe")));
                        var all = Removal().ReadAppRemoval("demo", selectedPath: null, default);
                        Assert.False(Removal().ApplyAppRemoval(all, includeData: true).Incomplete);
                        Assert.False(Directory.Exists(removalApp));
                        return;
                    }
                    if (launchShortInstall)
                    {
                        var exact = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                        exact.VersionPolicy = "exact";
                        exact.RequestedVersion = "1.0.0";
                        var exactConfig = Path.Combine(Path.GetDirectoryName(configPath)!, "exact-test.json");
                        await JsonFiles.WriteAsync(exactConfig, exact);
                        var show = Path.Combine(root, "location.txt");
                        await AssertFixtureCliAsync(0, "install-location", "show", "--config", exactConfig, "--output", show);
                        Assert.Contains(proposal.Destination.InstallDirectory, await File.ReadAllTextAsync(show));
                        await AssertRuntimeChildAsync(target, root);
                        return;
                    }
                    var otherTrack = selected with { Channel = "beta" };
                    VersionedReleasePaths.Bind(target, otherTrack);
                    var otherTrackPath = target.InstallDir;
                    var otherFile = Path.Combine(Directory.CreateDirectory(otherTrackPath).FullName, "other-track.txt");
                    await File.WriteAllTextAsync(otherFile, "other track stays here");

                    // A new launcher window reads the saved first-release location after restart.
                    var installedAsset = Path.Combine(proposal.Destination.InstallDirectory, asset);
                    var originalPayload = await File.ReadAllBytesAsync(installedAsset);
                    Publish("2.0.0", 2);
                    var next = await LauncherPaths.LoadResolvedAsync(configPath, readOnly: true);
                    using (var http = SecureHttpClientFactory.Create(next)) await CatalogResolver.ResolveAsync(next, http);
                    var nextSelection = Assert.IsType<ReleaseSelection>(next.SelectedRelease);
                    Assert.Equal("2.0.0", nextSelection.Version);
                    using var tooLong = new LauncherEngine(next, echoToConsole: false);
                    var nextError = await Assert.ThrowsAsync<InstallPathLengthException>(() => tooLong.RunAsync());
                    Assert.Equal(2, Volatile.Read(ref payloadRequests));
                    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    await HeadlessUnitTestSession.GetOrStartForAssembly(typeof(PortableInstallReinstallationTests).Assembly).Dispatch(async () =>
                    {
                        var settings = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                        settings.Projects = [new() { ProjectId = "demo", DisplayName = "합성 앱" }];
                        var model = new LauncherDashboardViewModel(LauncherEdition.General)
                        {
                            Config = settings,
                            Catalog = new() { Releases = [new() { ProjectId = "demo", Environment = "prod",
                                Channel = "stable", Platform = platform, Version = "2.0.0", IsLatest = true }] }
                        };
                        var window = new MainWindow(new(configPath, LauncherConfigSource.Explicit, true), model,
                            new(), startServices: false);
                        window.Show();
                        try
                        {
                            var remembered = await window.ChooseShortInstallAsync(shortContext with { Selection = nextSelection },
                                next, nextError, deadline.Token);
                            Assert.NotNull(remembered);
                            Assert.Empty(window.OwnedWindows);
                            Assert.Equal(proposal.Destination.Root, remembered.Destination.Root);
                            Assert.NotEqual(proposal.Destination.InstallDirectory, remembered.Destination.InstallDirectory);
                            return true;
                        }
                        finally { window.Close(); }
                    }, deadline.Token);

                    var nextTarget = await LauncherPaths.LoadResolvedAsync(configPath);
                    nextTarget.LaunchAfterUpdate = false;
                    using (var http = SecureHttpClientFactory.Create(nextTarget)) await CatalogResolver.ResolveAsync(nextTarget, http);
                    using var nextInstall = new LauncherEngine(nextTarget, echoToConsole: false);
                    await nextInstall.RunAsync();
                    Assert.Equal(originalPayload, await File.ReadAllBytesAsync(installedAsset));
                    Assert.Equal(offeredPayload, await File.ReadAllBytesAsync(Path.Combine(nextTarget.InstallDir, asset)));
                    Assert.Equal(4, Volatile.Read(ref payloadRequests));
                    VersionedReleasePaths.Bind(nextTarget, otherTrack);
                    Assert.Equal(otherTrackPath, nextTarget.InstallDir);
                    Assert.Equal("other track stays here", await File.ReadAllTextAsync(otherFile));
                }
                Assert.Equal("previous launcher and app", await File.ReadAllTextAsync(sentinel));
                return;
            }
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
            if (OperatingSystem.IsWindows() && update)
            {
                var windowsAccount = new WindowsUninstallAccount(Path.Combine(root, "removal-profile"),
                    Path.Combine(root, "removal-receipts"), "general", "", "", "");
                var removal = new PortableUninstall(configPath, Path.Combine(root, "UeDtLauncher.exe"), new(true, false), windowsAccount);
                var blocked = removal.ReadAppRemoval("demo", source.InstallDir, default);
                Assert.Contains("reinstall.json", Assert.Single(blocked.Targets).Block);
            }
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
            if (interruptAt == "intent-written")
            {
                Assert.True(retry.Destination.PayloadBytes > 0);
                Assert.Throws<IOException>(() => PortableInstallLocation.ValidateDestination(retry.Destination, _ => 0, resuming: true));
                PortableInstallLocation.ValidateDestination(retry.Destination, _ => long.MaxValue, resuming: true);
            }
            else
            {
                Assert.Equal(0, retry.Destination.PayloadBytes);
                PortableInstallLocation.ValidateDestination(retry.Destination, _ => 0, resuming: true);
            }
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
                if (OperatingSystem.IsWindows())
                    Assert.True((await JsonFiles.ReadAsync<PortableInstallLocation.ReinstallIntent>(plan.Journal)).Activated);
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
            if (OperatingSystem.IsWindows() && interruptAt == "before-activation" && update)
            {
                var first = await JsonFiles.ReadAsync<PortableInstallLocation.ReinstallIntent>(plan.Journal);
                await JsonFiles.WriteAsync(plan.Journal, first with { Activated = false });
                Assert.DoesNotContain("activated", await File.ReadAllTextAsync(plan.Journal));
                var displayConfig = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                var nextChange = await PortableInstallLocation.ReadAsync(configPath, displayConfig, context, CancellationToken.None);
                var nextRoot = Directory.CreateDirectory(Path.Combine(root, "third location")).FullName;
                var next = await nextChange.PrepareReinstallAsync(nextRoot, CancellationToken.None);
                PortableInstallLocation.ReinstallBoundary.Value = stage =>
                {
                    if (stage == "history-recorded") throw new IOException("simulated interruption after history checkpoint");
                };
                await Assert.ThrowsAsync<IOException>(() => nextChange.ReinstallAsync(next, _ => { }, CancellationToken.None));
                Assert.True((await JsonFiles.ReadAsync<PortableInstallLocation.ReinstallIntent>(plan.Journal)).Activated);
                var afterInterruption = await LauncherPaths.LoadResolvedAsync(configPath);
                VersionedReleasePaths.Bind(afterInterruption, selection!);
                Assert.Equal(active.InstallDir, afterInterruption.InstallDir);
                PortableInstallLocation.ReinstallBoundary.Value = priorHook;
                next = await nextChange.PrepareReinstallAsync(nextRoot, CancellationToken.None);
                Assert.True(next.Resuming);
                await nextChange.ReinstallAsync(next, _ => { }, CancellationToken.None);
                var movedAgain = await LauncherPaths.LoadResolvedAsync(configPath);
                VersionedReleasePaths.Bind(movedAgain, selection!);
                Assert.Equal(next.Destination.InstallDirectory, movedAgain.InstallDir);
                var account = new WindowsUninstallAccount(Path.Combine(root, "removal-profile"), Path.Combine(root, "removal-receipts"),
                    "general", "", "", "");
                var removal = new PortableUninstall(configPath, Path.Combine(root, "UeDtLauncher.exe"), new(true, false), account);
                Assert.Null(Assert.Single(removal.ReadAppRemoval("demo", source.InstallDir, default).Targets).Block);
                Assert.Null(Assert.Single(removal.ReadAppRemoval("demo", selectedPath: null, default).Targets,
                    target => SafePath.FileSystemComparer.Equals(target.App.Path, source.InstallDir)).Block);
                Assert.DoesNotContain(removal.Read(default).Blocks, block => block.Contains("reinstall.json", StringComparison.Ordinal));
            }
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

    private static async Task<string> AssertFixtureCliAsync(int expected, params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "UeDtLauncher.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var launcher = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var output = launcher.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = launcher.StandardError.ReadToEndAsync(timeout.Token);
        await launcher.WaitForExitAsync(timeout.Token);
        var details = await output + await error;
        Assert.True(expected == launcher.ExitCode, $"Expected exit {expected}, got {launcher.ExitCode}\n{details}");
        return details;
    }

    private static async Task AssertRuntimeChildAsync(LauncherConfig installed, string root)
    {
        var control = Directory.CreateDirectory(Path.Combine(root, "runtime-control")).FullName;
        installed.LaunchArguments = ["--control-root", control, "--smoke", "--watchdog-ms", "8000"];
        var executable = Path.Combine(AppContext.BaseDirectory, "UeDtLauncher.exe");
        var ticket = RuntimeStore.Begin(installed, RuntimeIdentities.Current(), executable);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        start.ArgumentList.Add("runtime-host");
        using var host = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var request = new RuntimeHostSession(installed, ticket, null, installed.SelectedRelease);
        await host.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request, JsonFiles.Options).ReplaceLineEndings(""));
        host.StandardInput.Close();
        var first = await host.StandardOutput.ReadLineAsync(timeout.Token);
        Assert.Contains("\"state\":\"started\"", first);
        string? marker;
        while ((marker = Directory.EnumerateFiles(control, "*.started.json").SingleOrDefault()) is null)
            await Task.Delay(20, timeout.Token);
        var attempt = Path.GetFileName(marker).Split('.')[0];
        Assert.True(Guid.TryParseExact(attempt, "N", out _));
        await File.WriteAllTextAsync(Path.Combine(control, "release-" + attempt), "finish", timeout.Token);
        var completed = await host.StandardOutput.ReadLineAsync(timeout.Token);
        Assert.Contains("\"state\":\"completed\"", completed);
        await host.WaitForExitAsync(timeout.Token);
        Assert.Equal(0, host.ExitCode);
        using var ended = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(control, attempt + ".ended.json"), timeout.Token));
        Assert.Equal("requested", ended.RootElement.GetProperty("reason").GetString());
        Assert.Equal(RuntimeState.Quiescent, RuntimeStore.Observe(installed).State);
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
