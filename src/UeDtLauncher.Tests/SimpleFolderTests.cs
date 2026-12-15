using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Avalonia.Headless;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection("Device authentication settings")]
public sealed class SimpleFolderTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestartRecoversAProcessInterruptedAfterDisplacingTheActiveFolder(bool incomingMoved)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var directory = Directory.CreateTempSubdirectory("uedt-simple-restart-");
        try
        {
            var layout = new SimpleInstallLayout(Path.Combine(directory.FullName, "root"), Guid.NewGuid().ToString("N"),
                Path.Combine(directory.FullName, "state"));
            var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
            var live = Guid.NewGuid().ToString("N");
            var previous = Guid.NewGuid().ToString("N");
            var attempt = Guid.NewGuid().ToString("N");
            var stage = SimpleFolderSwap.Stage(layout.Root, attempt);
            void Payload(string folder, string stamp, string version)
            {
                var metadata = Directory.CreateDirectory(Path.Combine(folder, SimpleInstallLayout.Metadata)).FullName;
                JsonFiles.WriteAsync(Path.Combine(metadata, "identity.json"), new SimpleInstallLayout.Installation(stamp,
                    layout.Generation, new("demo", "prod", "stable", platform, version), DateTimeOffset.UtcNow.ToString("O")))
                    .GetAwaiter().GetResult();
                File.WriteAllText(SimpleInstallLayout.ManifestPath(folder), "{}");
                File.WriteAllText(SimpleInstallLayout.StatePath(folder), "{}");
                File.WriteAllText(Path.Combine(folder, "payload.txt"), version);
            }
            Payload(layout.Root, live, "1.0.0");
            Payload(layout.Previous, previous, "0.9.0");
            Payload(stage, attempt, "2.0.0");
            RuntimeStatePersistence.WriteSnapshot(layout.JournalPath, new
            {
                Attempt = attempt, Incoming = attempt, HadLive = true, Live = live, HadPrevious = true,
                Previous = previous, Rollback = false, Committed = false
            });
            Directory.Move(layout.Previous, layout.Root + ".previous-" + attempt);
            Directory.Move(layout.Root, layout.Previous);
            if (incomingMoved) Directory.Move(stage, layout.Root);

            Assert.False(SimpleFolderSwap.Recover(layout));
            Assert.Equal("1.0.0", File.ReadAllText(Path.Combine(layout.Root, "payload.txt")));
            Assert.Equal("0.9.0", File.ReadAllText(Path.Combine(layout.Previous, "payload.txt")));
            Assert.Equal("2.0.0", File.ReadAllText(Path.Combine(stage, "payload.txt")));
            Assert.False(File.Exists(layout.JournalPath));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("simple")]
    [InlineData("damaged-simple")]
    [InlineData("empty-marker")]
    [InlineData("backup-only-marker")]
    [InlineData("unreadable-marker")]
    [InlineData("nested-same-track")]
    [InlineData("backup-directory")]
    [InlineData("default-state")]
    [InlineData("relocated-state")]
    [InlineData("damaged-state")]
    public void SwapRechecksLiveContentsImmediatelyBeforeMoveWithoutTopologyReservations(string evidence)
    {
        var fixture = Directory.CreateTempSubdirectory("uedt-swap-guard-");
        var originalFault = SimpleFolderSwap.Fault.Value;
        FileStream? recordLock = null;
        try
        {
            var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
            var stable = new ReleaseSelection("demo", "prod", "stable", platform, "1.0.0");
            var beta = stable with { Channel = "beta" };
            var config = new LauncherConfig { StateRootDir = Path.Combine(fixture.FullName, "state"), SelectedRelease = stable };
            var layout = new SimpleInstallLayout(Path.Combine(fixture.FullName, "live"), Guid.NewGuid().ToString("N"), config.StateRootDir);
            var attempt = Guid.NewGuid().ToString("N");
            var stage = SimpleFolderSwap.Stage(layout.Root, attempt);
            Mark(layout, layout.Root, stable, Guid.NewGuid().ToString("N"));
            Mark(layout, layout.Previous, stable with { Version = "0.9.0" }, Guid.NewGuid().ToString("N"));
            Mark(layout, stage, stable with { Version = "2.0.0" }, attempt);

            var foreign = SafePath.ResolveInside(layout.Root, beta.ReleaseId);
            var foreignPayload = Path.Combine(foreign, "game.bin");
            var marker = Path.Combine(foreign, evidence == "backup-directory" ? BackupManager.MetaDirName : SimpleInstallLayout.Metadata);
            SimpleFolderSwap.Fault.Value = phase =>
            {
                if (phase != "previous-displaced") return;
                Assert.False(Directory.Exists(layout.Previous));
                Directory.CreateDirectory(foreign);
                File.WriteAllText(foreignPayload, "keep beta");
                if (evidence is "empty-marker" or "backup-only-marker" or "backup-directory")
                {
                    Directory.CreateDirectory(marker);
                    if (evidence == "backup-only-marker") File.WriteAllText(Path.Combine(marker, "identity.json.bak"), "old marker");
                }
                else if (evidence is "simple" or "damaged-simple" or "unreadable-marker" or "nested-same-track")
                {
                    if (evidence == "nested-same-track") Mark(layout, foreign, stable, Guid.NewGuid().ToString("N"));
                    else Mark(layout with { Generation = Guid.NewGuid().ToString("N") }, foreign, beta, Guid.NewGuid().ToString("N"));
                    var identity = Path.Combine(marker, "identity.json");
                    if (evidence == "damaged-simple") File.WriteAllText(identity, "{");
                    if (evidence == "unreadable-marker")
                    {
                        recordLock = File.Open(identity, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                        Assert.ThrowsAny<IOException>(() => File.ReadAllText(identity));
                    }
                }
                else
                {
                    var stateDir = SafePath.ResolveInside(config.StateRootDir,
                        evidence == "default-state" ? beta.ReleaseId : $"{beta.ReleaseId}/loc/{Guid.NewGuid():N}");
                    Directory.CreateDirectory(stateDir);
                    RuntimeStatePersistence.WriteSnapshot(Path.Combine(stateDir, "runtime-state.json"), new RuntimeRecord
                    {
                        InstallationId = RuntimeStore.InstallationId(new LauncherConfig { InstallDir = foreign }),
                        State = RuntimeState.Quiescent, Origin = "new-install"
                    });
                    JsonFiles.WriteAsync(Path.Combine(stateDir, "install-state.json"), new InstallState
                    {
                        Version = beta.Version, Environment = beta.Environment, Channel = beta.Channel,
                        Platform = beta.Platform, ManifestSha256 = new string('0', 64)
                    }).GetAwaiter().GetResult();
                    var manifest = Path.Combine(stateDir, "installed-manifest.json");
                    JsonFiles.WriteAsync(manifest, new LauncherManifest
                    {
                        AppId = beta.ProjectId, Channel = beta.Channel, Version = beta.Version, Platform = beta.Platform,
                        EntryPoint = "game.bin",
                        Files = [new ManifestFile { Path = "game.bin", Size = new FileInfo(foreignPayload).Length,
                            Sha256 = Hashing.Sha256FileAsync(foreignPayload).GetAwaiter().GetResult() }]
                    }).GetAwaiter().GetResult();
                    if (evidence == "damaged-state") File.WriteAllText(manifest, "{");
                }
            };

            var error = Assert.Throws<InstallPathConflictException>(() =>
                SimpleFolderSwap.Apply(layout, attempt, attempt, rollback: false, CancellationToken.None, config: config));
            Assert.Equal(layout.Root, error.Candidate);
            Assert.Equal(foreign, error.ProtectedPath);
            Assert.Equal("keep beta", File.ReadAllText(foreignPayload));
            if (evidence is not ("default-state" or "relocated-state" or "damaged-state"))
            {
                Assert.Contains(marker, error.Message);
                Assert.Contains(marker, LauncherUiError.From(error).Message);
                using var cli = new StringWriter();
                CliErrors.Write(cli, error);
                Assert.Contains(marker, cli.ToString());
                Assert.True(Directory.Exists(marker));
            }
            if (evidence == "empty-marker") Assert.Empty(Directory.EnumerateFileSystemEntries(marker));
            if (evidence == "backup-only-marker") Assert.Equal("old marker", File.ReadAllText(Path.Combine(marker, "identity.json.bak")));
            Assert.Equal("1.0.0", layout.ReadInstallation(layout.Root)!.Release.Version);
            Assert.Equal("0.9.0", layout.ReadInstallation(layout.Previous)!.Release.Version);
            Assert.Equal("2.0.0", layout.ReadInstallation(stage)!.Release.Version);
            Assert.False(File.Exists(layout.JournalPath));
        }
        finally
        {
            recordLock?.Dispose();
            SimpleFolderSwap.Fault.Value = originalFault;
            fixture.Delete(recursive: true);
        }

        static void Mark(SimpleInstallLayout layout, string path, ReleaseSelection release, string attempt)
        {
            Directory.CreateDirectory(path);
            var payload = Path.Combine(path, "game.bin");
            if (!File.Exists(payload)) File.WriteAllText(payload, release.Version);
            var manifest = JsonSerializer.Serialize(new LauncherManifest
            {
                AppId = release.ProjectId, Channel = release.Channel, Version = release.Version, Platform = release.Platform,
                EntryPoint = "game.bin",
                Files = [new ManifestFile { Path = "game.bin", Size = new FileInfo(payload).Length,
                    Sha256 = Hashing.Sha256FileAsync(payload).GetAwaiter().GetResult() }]
            }, JsonFiles.Options);
            layout.MarkStage(new LauncherConfig { InstallDir = path, SelectedRelease = release }, attempt, manifest, new InstallState(),
                new Dictionary<string, string>());
        }
    }

    [Theory]
    [InlineData(212, 255)]
    [InlineData(213, 256)]
    [InlineData(214, 257)]
    public async Task PreflightIncludesTheLongestSwapName(int folderLength, int preservedLength)
    {
        var root = Directory.CreateTempSubdirectory("uedt-swap-length-");
        try
        {
            var path = Path.Combine(root.FullName, new string('a', folderLength));
            var cfgPath = Path.Combine(root.FullName, "launcher.json");
            var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
            var config = new LauncherConfig { ProjectId = "demo" };
            await JsonFiles.WriteAsync(cfgPath, config);
            var original = await File.ReadAllBytesAsync(cfgPath);
            var context = new LauncherUiOperationContext(false, "demo", "prod", "stable", platform, "latest", null, null);
            var location = await PortableInstallLocation.ReadAsync(cfgPath, config, context, CancellationToken.None);
            Directory.CreateDirectory(path);
            Assert.InRange(Path.GetFileName(SimpleFolderSwap.Stage(path, new string('0', 32))).Length, 1, 255);
            if (preservedLength == 255)
                location.PreflightSimpleFolder(path);
            else
            {
                var error = Assert.Throws<InstallPathLengthException>(() => location.PreflightSimpleFolder(path));
                var unit = OperatingSystem.IsWindows() ? "자" : "바이트";
                Assert.Contains($"보존 임시 폴더 이름이 {preservedLength}{unit}로 한도 255{unit}", error.Message);
            }
            Assert.Equal(original, await File.ReadAllBytesAsync(cfgPath));
            Assert.Empty(Directory.EnumerateFileSystemEntries(path));
            Assert.False(Directory.Exists(SimpleInstallLayout.PreviousPath(path)));
            Assert.False(File.Exists(SingleInstanceLock.LockPathFor(path)));
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(260, false, false)]
    [InlineData(248, false, false)]
    [InlineData(0, true, true)]
    [InlineData(0, true, false)]
    public async Task SignedInstallUsesTheSameFolderAndPreservesTheOldPayloadAcrossRecoveryAndRollback(
        int rejectedLength, bool shortLayout, bool reselectDefault)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        if (rejectedLength != 0 && !OperatingSystem.IsWindows()) return;
        using var certificate = Certificate();
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var root = Directory.CreateTempSubdirectory("uedt-simple-");
        var oldDataRoot = Environment.GetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT");
        var oldFault = SimpleFolderSwap.Fault.Value;
        const string credential = "simple-fixture";
        const string secret = "fixture-only-token";
        const string keyId = "simple-public";
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var configPath = Path.Combine(root.FullName, "launcher.json");
        var destinationBase = Directory.CreateDirectory(Path.Combine(root.FullName, "DT App")).FullName;
        var destination = shortLayout ? Path.Combine(destinationBase, "demo", platform) : destinationBase;
        var other = Directory.CreateDirectory(Path.Combine(root.FullName, "Another simple folder")).FullName;
        string[] SwapDirectories(string suffix) => Directory.GetDirectories(Path.GetDirectoryName(destination)!, Path.GetFileName(destination) + suffix);
        var certificatePath = Path.Combine(root.FullName, "tls.cer");
        var signerPath = Path.Combine(root.FullName, "release.pem");
        var pfx = Path.Combine(root.FullName, "tls.pfx");
        await File.WriteAllBytesAsync(pfx, certificate.Export(X509ContentType.Pfx, "test-certificate"));
        await File.WriteAllBytesAsync(certificatePath, certificate.Export(X509ContentType.Cert));
        await File.WriteAllTextAsync(signerPath, signer.ExportSubjectPublicKeyInfoPem());
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0,
            listen => listen.UseHttps(pfx, "test-certificate")));
        await using var server = builder.Build();
        var payloads = new Dictionary<string, byte[]> { ["1.0.0"] = "version-one"u8.ToArray(),
            ["2.0.0"] = "version-two"u8.ToArray(), ["3.0.0"] = "version-three"u8.ToArray() };
        var manifests = new Dictionary<string, string>();
        var response = "";
        var requiredBytes = "second signed file"u8.ToArray();
        var recordNamedContent = "{\"sample\":true}"u8.ToArray();
        string[] recordPaths = shortLayout && !reselectDefault
            ? ["Data/install-state.json", "Data/installed-manifest.json", "Data/deeper/cache/install-state.json",
                "Data/deeper/cache/installed-manifest.json", "Data/sample/config/identity.json",
                "Data/sample/config/install-state.json", "Data/sample/config/installed-manifest.json",
                "Data/cache/.uedt-simple", "Data/cache/.uedt-meta"]
            : [];
        int rejectRequired = 0, v2EntryReads = 0, v2RequiredReads = 0;
        Action? putUnmanagedWorkFile = null;
        Action? beforeNextSecondManifest = null;
        IResult Auth(HttpContext context, Func<IResult> reply) =>
            context.Request.Headers.Authorization == $"Bearer {secret}" ? reply() : Results.Unauthorized();
        server.MapGet("/api/v1/catalog", (HttpContext context) => Auth(context, () => Results.Text(response, "application/json")));
        server.MapGet("/manifest/{version}", (HttpContext context, string version) =>
            Auth(context, () =>
            {
                if (version == "2.0.0") Interlocked.Exchange(ref beforeNextSecondManifest, null)?.Invoke();
                return Results.Text(manifests[version], "application/json");
            }));
        server.MapGet("/signature/{version}", (HttpContext context, string version) =>
            Auth(context, () => Results.Text(Sign(Encoding.UTF8.GetBytes(manifests[version])))));
        server.MapGet("/files/{version}/game.exe", (HttpContext context, string version) =>
            Auth(context, () =>
            {
                if (version == "2.0.0") Interlocked.Increment(ref v2EntryReads);
                return Results.Bytes(payloads[version]);
            }));
        server.MapGet("/files/2.0.0/required.txt", (HttpContext context) => Auth(context, () =>
        {
            Interlocked.Increment(ref v2RequiredReads);
            if (Volatile.Read(ref rejectRequired) == 0) return Results.Bytes(requiredBytes);
            Interlocked.Exchange(ref putUnmanagedWorkFile, null)?.Invoke();
            return Results.StatusCode((int)HttpStatusCode.Forbidden);
        }));
        server.MapGet("/files/record-named-content", (HttpContext context) => Auth(context, () => Results.Bytes(recordNamedContent)));
        string Sign(byte[] data) => Convert.ToBase64String(signer.SignData(data, HashAlgorithmName.SHA256));

        try
        {
            Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", Path.Combine(root.FullName, "credentials"));
            CredentialStore.Save(credential, secret);
            await server.StartAsync();
            var origin = Assert.Single(server.Urls);
            foreach (var (version, payload) in payloads)
            {
                var files = new List<ManifestFile>
                {
                    new() { Path = "game.exe", Url = $"{origin}/files/{version}/game.exe", Size = payload.Length,
                        Executable = true, Sha256 = Convert.ToHexString(SHA256.HashData(payload)) }
                };
                if (version == "2.0.0") files.Add(new()
                {
                    Path = "required.txt", Url = $"{origin}/files/2.0.0/required.txt", Size = requiredBytes.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(requiredBytes))
                });
                files.AddRange(recordPaths.Select(path => new ManifestFile
                {
                    Path = path, Url = $"{origin}/files/record-named-content", Size = recordNamedContent.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(recordNamedContent))
                }));
                manifests[version] = JsonSerializer.Serialize(new LauncherManifest
                {
                    AppId = "demo", Platform = platform, Version = version, EntryPoint = "game.exe",
                    Files = files
                }, JsonFiles.Options);
            }
            var betaManifest = JsonSerializer.Deserialize<LauncherManifest>(manifests["1.0.0"], JsonFiles.Options)!;
            betaManifest.Channel = "beta";
            manifests["beta"] = JsonSerializer.Serialize(betaManifest, JsonFiles.Options);
            void Recommend(string version, int sequence)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new DistributionCatalog
                {
                    SchemaVersion = 2, Sequence = sequence, IssuedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                    ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1).ToString("O"),
                    Projects = [new() { ProjectId = "demo", Releases = payloads.Keys.Select(item => new DistributionRelease
                    {
                        Version = item, Platform = platform, IsLatest = item == version,
                        ManifestUrl = $"{origin}/manifest/{item}", ManifestSignatureUrl = $"{origin}/signature/{item}"
                    }).Append(new()
                    {
                        Channel = "beta", Version = "1.0.0", Platform = platform, IsLatest = true,
                        ManifestUrl = $"{origin}/manifest/beta", ManifestSignatureUrl = $"{origin}/signature/beta"
                    }).ToList() }]
                }, JsonFiles.Options);
                var signature = JsonSerializer.Serialize(new DetachedSignatureEnvelope { KeyId = keyId, Signature = Sign(bytes) },
                    JsonFiles.Options);
                response = JsonSerializer.Serialize(new DistributionEnvelope(Convert.ToBase64String(bytes), signature), JsonFiles.Options);
            }
            Recommend("1.0.0", 1);
            await JsonFiles.WriteAsync(configPath, new LauncherConfig
            {
                SchemaVersion = 3, ProjectId = "demo", TargetPlatform = platform, DistributionServerUrl = origin,
                Projects = [new() { ProjectId = "demo", DisplayName = "Demo" }],
                RequireSignedManifests = true, ManifestPublicKeyPath = signerPath, LaunchAfterUpdate = false, InstallDir = "versioned",
                PortableShortInstallRoot = shortLayout ? (reselectDefault ? destinationBase : "default-apps") : null,
                Performance = new() { DownloadConcurrency = 1 },
                Security = new() { CredentialName = credential, CustomCaCertificatePath = certificatePath,
                    TrustedSigningKeys = [new() { KeyId = keyId, PublicKeyPath = signerPath }] }
            });
            await ExpectCommand(["install-location", "set", destinationBase, "--layout", shortLayout ? "short" : "simple", "--config", configPath]);
            if (shortLayout)
            {
                var stored = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                var pinned = PortableInstallLocations.ShortKey("demo", "prod", "stable", platform);
                Assert.Equal(destination, Assert.IsType<PortableInstallLocationOverride>(
                    PortableInstallLocations.Find(stored, pinned, platform)).InstallDirectory);
            }
            else
            {
                // Exercise the shipped project-wide setting for updates and cross-track compatibility.
                var stored = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                var scoped = PortableInstallLocations.TrackSimpleKey("demo", "prod", "stable", platform);
                var location = stored.PortableInstallLocations![scoped];
                stored.PortableInstallLocations.Remove(scoped);
                stored.PortableInstallLocations.Add(PortableInstallLocations.SimpleKey("demo", platform), location);
                await JsonFiles.WriteAsync(configPath, stored);
            }
            Assert.Equal(0, await Program.MainAsync(["install-location", "show", "--config", configPath]));

            async Task<LauncherConfig> Current()
            {
                var config = await LauncherPaths.LoadResolvedAsync(configPath);
                using var http = SecureHttpClientFactory.Create(config);
                await CatalogResolver.ResolveAsync(config, http);
                return config;
            }
            async Task Install(LauncherConfig config)
            {
                LauncherProgress? received = null;
                using var engine = new LauncherEngine(config, progress =>
                {
                    if (progress.Stage == "DownloadProgress") received = progress;
                }, echoToConsole: false);
                await engine.RunAsync();
                if (received is not null)
                {
                    Assert.NotNull(received.Performance);
                    Assert.Equal(received.FileCount, received.FileIndex);
                    Assert.Equal(received.TotalBytes, received.BytesDownloaded);
                }
            }
            var first = await Current();
            await Install(first);
            var initialInventory = InstalledAppInventory.Read(configPath);
            var initialFolder = Assert.Single(initialInventory.Folders);
            Assert.Equal(InstalledAppStatus.Confirmed, initialFolder.Status);
            Assert.False(initialFolder.Previous);
            Assert.Equal(0, Program.InstalledAppsExitCode(initialInventory));
            var firstPath = Path.Combine(destination, "game.exe");
            Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(firstPath));
            await AssertRecordContent(destination);
            Assert.Equal(destination, first.InstallDir);
            Assert.NotNull(first.SimpleLayout);
            if (rejectedLength != 0)
            {
                var before = await File.ReadAllBytesAsync(configPath);
                var existingState = await File.ReadAllBytesAsync(first.InstallStatePath);
                var previousBefore = Directory.Exists(first.SimpleLayout!.Previous);
                Assert.Empty(Directory.EnumerateFileSystemEntries(first.SimpleLayout.Previous));
                var path = rejectedLength == 260
                    ? new string('a', rejectedLength - destination.Length - 1 - ".uasset".Length) + ".uasset"
                    : new string('a', rejectedLength - destination.Length - 1) + "/ui.uasset";
                var recommendedManifest = JsonSerializer.Deserialize<LauncherManifest>(manifests["2.0.0"], JsonFiles.Options)!;
                recommendedManifest.Files.Add(new ManifestFile
                {
                    Path = path, Url = $"{origin}/files/2.0.0/required.txt", Size = requiredBytes.Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(requiredBytes))
                });
                manifests["2.0.0"] = JsonSerializer.Serialize(recommendedManifest, JsonFiles.Options);
                Recommend("2.0.0", 2);
                var next = await Current();
                var error = await Assert.ThrowsAsync<InstallPathLengthException>(() => Install(next));
                var length = rejectedLength == 260 ? "설치 파일 경로가 260자로 한도 259자" : "설치 폴더 경로가 248자로 한도 247자";
                var friendly = LauncherUiError.From(error);
                Assert.Equal("install-path-too-long", friendly.Code);
                Assert.Contains(length, friendly.Message);
                Assert.Contains(Path.GetFileName(path), friendly.Message);
                Assert.Contains(SafePath.ResolveInside(destination, path), friendly.Message);
                Assert.Contains("단계 설치", friendly.Message);
                using var cli = new StringWriter();
                var supportId = CliErrors.Write(cli, error);
                Assert.Contains(length, cli.ToString());
                Assert.Contains(SafePath.ResolveInside(destination, path), cli.ToString());
                Assert.Contains(supportId, cli.ToString());
                Assert.Equal(0, Volatile.Read(ref v2EntryReads));
                Assert.Equal(before, await File.ReadAllBytesAsync(configPath));
                Assert.Equal(existingState, await File.ReadAllBytesAsync(first.InstallStatePath));
                Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(firstPath));
                Assert.Equal(previousBefore, Directory.Exists(first.SimpleLayout.Previous));
                Assert.Empty(Directory.EnumerateFileSystemEntries(first.SimpleLayout.Previous));
                Assert.Empty(SwapDirectories(".stage-*"));
                return;
            }
            var removed = await Current();
            using (var http = SecureHttpClientFactory.Create(removed))
            {
                var manifest = await ManifestDownloader.DownloadAsync(removed, http);
                Assert.True((await ManagedProjectStatusInspector.InspectAsync(removed, manifest.Manifest)).IsInstalled);
            }
            removed.RepairMode = true;
            removed.SimpleSourceMatch = SimpleInstallSourceMatch.Exact;
            var parked = Path.Combine(root.FullName, "temporarily-moved-install");
            Directory.Move(destination, parked);
            try
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => Install(removed));
                Assert.False(Directory.Exists(destination));
                Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(Path.Combine(parked, "game.exe")));
            }
            finally { Directory.Move(parked, destination); }

            var beta = await LauncherPaths.LoadResolvedAsync(configPath);
            beta.Channel = "beta";
            beta.RequestedVersion = "1.0.0";
            beta.VersionPolicy = "exact";
            if (shortLayout) beta.PortableShortInstallRoot = destinationBase;
            using (var betaHttp = SecureHttpClientFactory.Create(beta))
            {
                await CatalogResolver.ResolveAsync(beta, betaHttp);
                Assert.Equal(first.SelectedRelease! with { Channel = "beta" }, beta.SelectedRelease);
                var remote = await ManifestDownloader.DownloadAsync(beta, betaHttp);
                var status = await ManagedProjectStatusInspector.InspectAsync(beta, remote.Manifest);
                if (shortLayout)
                {
                    Assert.False(status.IsInstalled);
                    Assert.Equal(Path.Combine(destinationBase, "demo", ".tracks", "prod", "beta", platform), beta.InstallDir);
                    Assert.NotEqual(first.SimpleLayout!.LockPath, beta.SimpleLayout!.LockPath);
                    await Install(beta);
                    Assert.Equal("beta", beta.SimpleLayout.ReadInstallation(beta.InstallDir)!.Release.Channel);
                    Assert.Equal("stable", first.SimpleLayout.ReadInstallation(destination)!.Release.Channel);
                }
                else
                {
                    Assert.Equal("1.0.0", status.InstalledVersion);
                    Assert.True(status.IsInstalled);
                    Assert.True(status.UpdateRequired);
                    Assert.Equal(0, status.ChangedFiles);
                    var live = first.SimpleLayout!.ReadInstallation(destination);
                    var previousExists = Directory.Exists(first.SimpleLayout.Previous);
                    var previousEntries = previousExists ? Directory.GetFileSystemEntries(first.SimpleLayout.Previous) : [];
                    var configBytes = await File.ReadAllBytesAsync(configPath);
                    beta.RepairMode = true;
                    beta.SimpleSourceMatch = SimpleInstallSourceMatch.Exact;
                    await Assert.ThrowsAsync<InvalidDataException>(() => Install(beta));
                    beta.SimpleSourceMatch = SimpleInstallSourceMatch.Default;
                    await Assert.ThrowsAsync<InvalidDataException>(() => Install(beta));
                    var actor = RuntimeIdentities.Current();
                    var registry = new OperationRegistry(Path.Combine(first.StateRootDir, "operations"));
                    var id = Guid.NewGuid().ToString("N");
                    using (var operation = registry.Begin(id, actor, beta.SelectedRelease))
                    {
                        operation.Bind(beta.SelectedRelease, ResumeCache.Digest(remote.Json));
                        operation.Finish(false, failed: true);
                    }
                    Assert.Equal(1, await Program.MainAsync(["operation", "resume", "--id", id, "--config", configPath]));
                    Assert.Equal(live, first.SimpleLayout.ReadInstallation(destination));
                    Assert.Equal("Failed", registry.Inspect(id, actor).Phase);
                    Assert.Equal(configBytes, await File.ReadAllBytesAsync(configPath));
                    Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(firstPath));
                    Assert.Equal(previousExists, Directory.Exists(first.SimpleLayout.Previous));
                    if (previousExists) Assert.Equal(previousEntries, Directory.GetFileSystemEntries(first.SimpleLayout.Previous));
                }
            }
            first.RuntimeData = new RuntimeDataOptions { Enabled = true, RootDirectory = Path.Combine(root.FullName, "runtime-user-data") };
            var requester = RuntimeIdentities.Current();
            var data = Assert.IsType<RuntimeDataPlan>(RuntimeDataPolicy.Plan(first, requester, Guid.NewGuid().ToString("N")));
            Assert.Equal(first.SelectedRelease!.ReleaseId, data.ReleaseId);
            Assert.Contains(first.InstallDir, data.ProtectedDirectories);
            if (OperatingSystem.IsLinux())
            {
                File.SetUnixFileMode(firstPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                await Install(await Current());
                Assert.NotEqual(0, (int)(File.GetUnixFileMode(firstPath) & UnixFileMode.UserExecute));
            }
            Recommend("2.0.0", 2);
            var second = await Current();
            Assert.Equal(first.InstallDir, second.InstallDir);
            Assert.Equal(RuntimeStore.RecordPath(first), RuntimeStore.RecordPath(second));
            Assert.Equal(LauncherPaths.UpdateLockPath(first), LauncherPaths.UpdateLockPath(second));
            var query = await ReadStatus(configPath);
            Assert.Equal("update-available", query.GetProperty("state").GetString());
            Assert.Equal("1.0.0", query.GetProperty("installedVersion").GetString());
            var ticket = RuntimeStore.Begin(first, requester, Environment.ProcessPath!);
            await Assert.ThrowsAsync<RuntimeBlockedException>(() => Install(second));
            RuntimeStore.AbortBeforeStart(first, ticket, requester);
            if (OperatingSystem.IsWindows() && rejectedLength == 0 && !shortLayout)
            {
                var preferencesPath = Path.Combine(root.FullName, "ui-preferences.json");
                const string saved = """{"hasSeenFirstRunGuide":true,"hasSeenTrayNotice":true,"autoUpdateInstalledPrograms":true,"autoApplyLauncherUpdate":true}""";
                await File.WriteAllTextAsync(preferencesPath, saved);
                var preferences = LauncherUiPreferences.Load(preferencesPath);
                Assert.True(preferences.AutoApplyLauncherUpdate);
                var beforeState = await File.ReadAllBytesAsync(first.InstallStatePath);
                var runtimePath = RuntimeStore.RecordPath(first);
                var beforeRuntime = await File.ReadAllBytesAsync(runtimePath);
                using var uiDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await HeadlessUnitTestSession.GetOrStartForAssembly(typeof(SimpleFolderTests).Assembly).Dispatch(async () =>
                {
                    var model = new LauncherDashboardViewModel(LauncherEdition.General)
                        { Config = await LauncherPaths.LoadResolvedAsync(configPath, readOnly: true) };
                    var window = new MainWindow(new(configPath, LauncherConfigSource.Explicit, true), model, preferences,
                        startServices: false, preferencesPath: preferencesPath);
                    window.EnableTray((config, target, token) =>
                        CatalogSnapshotService.LoadAsync(config, target, token, includeImages: false));
                    try
                    {
                        await window.PollStatusAsync();
                        Assert.True(window.TrayStatus.HasUpdate, DescribeTray());
                        await window.CheckTrayUpdatesAsync();
                        Assert.True(window.TrayStatus.HasUpdate, DescribeTray());
                        Assert.False(window.TrayStatus.CheckFailed);
                        return true;
                    }
                    finally { window.EndSession(); }

                    string DescribeTray() => $"{window.TrayStatus}; " +
                        string.Join(", ", window.TrayStatus.Projects.Select(project => project.ToString()));
                }, uiDeadline.Token);
                Assert.Equal(0, Volatile.Read(ref v2EntryReads));
                Assert.Equal(0, Volatile.Read(ref v2RequiredReads));
                Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(firstPath));
                Assert.Equal(beforeState, await File.ReadAllBytesAsync(first.InstallStatePath));
                Assert.Equal(beforeRuntime, await File.ReadAllBytesAsync(runtimePath));
                Assert.Equal(saved, await File.ReadAllTextAsync(preferencesPath));
                Assert.Empty(SwapDirectories(".stage-*"));
            }
            var notes = Path.Combine(destination, "operator-note.txt");
            await File.WriteAllTextAsync(notes, "my notes");

            var oldAttempt = Guid.NewGuid().ToString("N");
            var layout = second.SimpleLayout!;
            var oldStage = layout.DetachedStagePaths(oldAttempt);
            Directory.CreateDirectory(oldStage.Staging);
            await File.WriteAllBytesAsync(Path.Combine(oldStage.Staging, "game.exe"), payloads["1.0.0"]);
            await File.WriteAllTextAsync(Path.Combine(oldStage.State, "update.lock"), "");
            await JsonFiles.WriteAsync(Path.Combine(oldStage.State, "preparation.json"), new
            {
                Attempt = oldAttempt, layout.Generation, Release = first.SelectedRelease,
                ManifestHash = ResumeCache.Digest(manifests["1.0.0"])
            });
            second.ConfirmSimpleFiles = (paths, _) =>
            {
                Assert.Equal(["operator-note.txt"], paths);
                return Task.FromResult(false);
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() => Install(second));
            Assert.False(Directory.Exists(oldStage.State));
            Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(firstPath));
            Assert.Equal("my notes", await File.ReadAllTextAsync(notes));
            second.ConfirmSimpleFiles = (paths, _) =>
            {
                Assert.Equal(["operator-note.txt"], paths);
                return Task.FromResult(true);
            };
            var work = Path.Combine(second.SimpleLayout!.StateDirectory, "work");
            string? retainedWorkFile = null;
            string[] seenWhileFailing = [];
            putUnmanagedWorkFile = () =>
            {
                seenWhileFailing = Directory.GetFiles(work, "*", SearchOption.AllDirectories);
                var completed = seenWhileFailing.SingleOrDefault(path => Path.GetFileName(path) == "game.exe");
                if (completed is null) return;
                retainedWorkFile = Path.Combine(Path.GetDirectoryName(completed)!, "outside-work.txt");
                File.WriteAllText(retainedWorkFile, "unmanaged preparation file");
            };
            Volatile.Write(ref rejectRequired, 1);
            var failedTransfer = await Assert.ThrowsAsync<InvalidOperationException>(() => Install(second));
            Assert.True(retainedWorkFile is not null,
                $"{failedTransfer.Message} Files at the failed transfer: {string.Join(", ", seenWhileFailing)}");
            AssertNoWorkDebris();
            Assert.Equal(1, Volatile.Read(ref v2EntryReads));
            await Assert.ThrowsAsync<InvalidOperationException>(() => Install(second));
            AssertNoWorkDebris();
            Assert.Equal("unmanaged preparation file", await File.ReadAllTextAsync(retainedWorkFile));
            Assert.Equal(1, Volatile.Read(ref v2EntryReads));
            Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(firstPath));
            Volatile.Write(ref rejectRequired, 0);
            void AssertNoWorkDebris()
            {
                var debris = Directory.GetFiles(work, "*", SearchOption.AllDirectories);
                Assert.True(debris is [var only] && only == retainedWorkFile,
                    "Files left after cleanup: " + string.Join(", ", debris.Select(path => Path.GetRelativePath(work, path))));
            }

            var oldStages = SwapDirectories(".stage-*").ToHashSet();
            string? unexpected = null;
            foreach (var point in new[] { "previous-displaced", "live-preserved", "incoming-active" })
            {
                InstalledAppInventory? interruptedInventory = null;
                SimpleFolderSwap.Fault.Value = phase =>
                {
                    if (phase != point) return;
                    if (point == "incoming-active")
                        interruptedInventory = InstalledAppInventory.Read(configPath);
                    if (point == "live-preserved")
                    {
                        var stage = Assert.Single(SwapDirectories(".stage-*").Except(oldStages));
                        unexpected = Path.Combine(stage, "outside-work.txt");
                        File.WriteAllText(unexpected, "operator file arrived after staging");
                        oldStages.Add(stage);
                    }
                    throw new IOException("intentional interrupted swap");
                };
                await Assert.ThrowsAsync<IOException>(() => Install(second));
                if (point == "incoming-active")
                {
                    Assert.NotNull(interruptedInventory);
                    var interrupted = Assert.Single(interruptedInventory.Folders, item => item.Path == destination);
                    Assert.Equal(InstalledAppStatus.RecordUnverified, interrupted.Status);
                    Assert.Contains(second.SimpleLayout!.JournalPath, interrupted.BlockedPaths);
                    var recovered = InstalledAppInventory.Read(configPath);
                    Assert.Equal(InstalledAppStatus.Confirmed, Assert.Single(recovered.Folders, item => item.Path == destination).Status);
                }
                Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(firstPath));
                await AssertRecordContent(destination);
                Assert.Equal("my notes", await File.ReadAllTextAsync(notes));
                Assert.False(File.Exists(second.SimpleLayout!.JournalPath));
            }
            Assert.Equal("operator file arrived after staging", await File.ReadAllTextAsync(unexpected!));
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(unexpected!)!, "game.exe")));
            SimpleFolderSwap.Fault.Value = null;
            await Install(second);
            var updatedInventory = InstalledAppInventory.Read(configPath);
            Assert.Equal("2.0.0", Assert.Single(updatedInventory.Folders, item => item.Path == destination && !item.Previous).Version);
            var previousInventory = Assert.Single(updatedInventory.Folders, item => item.Previous);
            Assert.Equal("1.0.0", previousInventory.Version);
            Assert.Equal(InstalledAppStatus.Confirmed, previousInventory.Status);
            Assert.Equal(0, Program.InstalledAppsExitCode(updatedInventory));
            Assert.Equal(payloads["2.0.0"], await File.ReadAllBytesAsync(firstPath));
            await AssertRecordContent(destination);
            await AssertRecordContent(destination + ".previous");
            Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(destination + ".previous/game.exe"));
            Assert.Equal("my notes", await File.ReadAllTextAsync(destination + ".previous/operator-note.txt"));
            Assert.False(File.Exists(notes));
            var preview = Assert.IsType<RollbackPreview>(await BackupManager.ReadSelectionPreviewAsync(second));
            Assert.Equal("1.0.0", preview.RestoreVersion);
            var previousFolder = second.SimpleLayout!.Previous;
            var previousMarker = Path.Combine(previousFolder, SimpleInstallLayout.Metadata, "identity.json");
            var originalMarker = await File.ReadAllBytesAsync(previousMarker);
            var previous = second.SimpleLayout.ReadInstallation(previousFolder)!;
            await JsonFiles.WriteAsync(previousMarker, previous with { Release = previous.Release with { Channel = "beta" } });
            await Assert.ThrowsAsync<RollbackPreviewChangedException>(() => BackupManager.RestoreSelectionAsync(second, preview.BackupId,
                expectedFingerprint: preview.MetadataFingerprint));
            Assert.Equal(payloads["2.0.0"], await File.ReadAllBytesAsync(firstPath));
            await File.WriteAllBytesAsync(previousMarker, originalMarker);
            Assert.True(await BackupManager.RestoreSelectionAsync(second, preview.BackupId,
                expectedFingerprint: preview.MetadataFingerprint));
            Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(firstPath));
            Assert.Equal(payloads["2.0.0"], await File.ReadAllBytesAsync(destination + ".previous/game.exe"));
            Assert.Equal("my notes", await File.ReadAllTextAsync(notes));
            Recommend("1.0.0", 1);
            await Assert.ThrowsAsync<InvalidDataException>(Current);
            Recommend("2.0.0", 3);
            second = await Current();
            second.ConfirmSimpleFiles = (_, _) => Task.FromResult(true);
            await Install(second);
            Assert.Empty(SwapDirectories(".previous-*"));
            Assert.Empty(SwapDirectories(".preserved-*"));
            Recommend("3.0.0", 4);
            await Install(await Current());
            Assert.Empty(SwapDirectories(".previous-*"));
            var preserved = Assert.Single(SwapDirectories(".preserved-*"));
            Assert.Equal("my notes", await File.ReadAllTextAsync(Path.Combine(preserved, "operator-note.txt")));
            if (shortLayout)
            {
                var trackCase = root.CreateSubdirectory("track-change");
                var trackConfig = Path.Combine(trackCase.FullName, "launcher.json");
                var oldTrack = trackCase.CreateSubdirectory("old").FullName;
                var newTrack = trackCase.CreateSubdirectory("new").FullName;
                var versioned = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                versioned.VersionPolicy = "latest";
                versioned.RequestedVersion = null;
                versioned.PortableShortInstallRoot = null;
                versioned.PortableInstallLocations = null;
                await JsonFiles.WriteAsync(trackConfig, versioned);
                Recommend("1.0.0", 5);
                await ExpectCommand(["install-location", "set", oldTrack, "--layout", "versioned", "--config", trackConfig]);
                await ExpectCommand(["install-location", "set", newTrack, "--config", trackConfig]);
                await ExpectCommand(["run", "--no-launch", "--config", trackConfig]);
                Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(At("1.0.0")));
                Recommend("3.0.0", 6);
                await ExpectCommand(["run", "--no-launch", "--config", trackConfig]);
                Assert.Equal(payloads["3.0.0"], await File.ReadAllBytesAsync(At("3.0.0")));
                Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(At("1.0.0")));
                Assert.Empty(Directory.EnumerateFileSystemEntries(oldTrack));

                string At(string version) => Path.Combine(newTrack, "demo", "prod", "stable", version, platform, "game.exe");
            }
            if (shortLayout && !reselectDefault)
            {
                var review = root.CreateSubdirectory("location-review");
                var reviewConfig = Path.Combine(review.FullName, "launcher.json");
                var shared = review.CreateSubdirectory("shared").FullName;
                var separate = review.CreateSubdirectory("separate").FullName;
                var shortBase = review.CreateSubdirectory("short").FullName;
                var cfg = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
                cfg.PortableShortInstallRoot = null;
                cfg.PortableInstallLocations = new();
                var stableKey = PortableInstallLocations.TrackSimpleKey("demo", "prod", "stable", platform);
                var betaKey = PortableInstallLocations.TrackSimpleKey("demo", "prod", "beta", platform);
                var shortKey = PortableInstallLocations.ShortKey("demo", "prod", "stable", platform);
                var betaLocation = new PortableInstallLocationOverride(shared, Guid.NewGuid().ToString("N"));
                cfg.PortableInstallLocations[betaKey] = betaLocation;
                await JsonFiles.WriteAsync(reviewConfig, cfg);
                var before = await File.ReadAllBytesAsync(reviewConfig);
                Assert.Equal(1, await Program.MainAsync(["install-location", "set", shared, "--layout", "simple", "--config", reviewConfig]));
                Assert.Equal(before, await File.ReadAllBytesAsync(reviewConfig));
                foreach (var conflictingKey in new[] { stableKey, PortableInstallLocations.SimpleKey("demo", platform) })
                {
                    cfg.PortableInstallLocations[conflictingKey] = new(shared, Guid.NewGuid().ToString("N"));
                    await JsonFiles.WriteAsync(reviewConfig, cfg);
                    var blocked = await LauncherPaths.LoadResolvedAsync(reviewConfig);
                    using (var http = SecureHttpClientFactory.Create(blocked))
                        await Assert.ThrowsAsync<InstallPathConflictException>(() => CatalogResolver.ResolveAsync(blocked, http));
                    var repairMode = conflictingKey == stableKey ? "versioned" : "simple";
                    await ExpectCommand(["install-location", "set", separate, "--layout", repairMode, "--config", reviewConfig]);
                    var repaired = await JsonFiles.ReadAsync<LauncherConfig>(reviewConfig);
                    Assert.Equal(betaLocation, repaired.PortableInstallLocations![betaKey]);
                    if (repairMode == "versioned")
                    {
                        Assert.Equal(separate, repaired.PortableInstallLayouts![shortKey]);
                        Assert.Single(repaired.PortableInstallLocations);
                    }
                    else
                    {
                        Assert.Equal(separate, repaired.PortableInstallLocations[stableKey].InstallDirectory);
                        Assert.Equal(2, repaired.PortableInstallLocations.Count);
                    }
                    Assert.Empty(Directory.EnumerateFileSystemEntries(shared));
                    cfg.PortableInstallLocations.Remove(conflictingKey);
                }
                for (var i = 0; i < 62; i++)
                    cfg.PortableInstallLocations[PortableInstallLocations.SimpleKey($"unrelated-{i}", platform)] =
                        new(Path.Combine(review.FullName, $"unrelated-{i}"), Guid.NewGuid().ToString("N"));
                cfg.PortableInstallLocations[stableKey] = new(separate, Guid.NewGuid().ToString("N"));
                await JsonFiles.WriteAsync(reviewConfig, cfg);
                await ExpectCommand(["install-location", "set", shortBase, "--layout", "short", "--config", reviewConfig]);
                var converted = await JsonFiles.ReadAsync<LauncherConfig>(reviewConfig);
                Assert.Equal(64, converted.PortableInstallLocations!.Count);
                Assert.False(converted.PortableInstallLocations.ContainsKey(stableKey));
                Assert.True(converted.PortableInstallLocations.ContainsKey(shortKey));
                await ExpectCommand(["install-location", "set", separate, "--layout", "simple", "--config", reviewConfig]);
                converted = await JsonFiles.ReadAsync<LauncherConfig>(reviewConfig);
                Assert.Equal(64, converted.PortableInstallLocations!.Count);
                Assert.False(converted.PortableInstallLocations.ContainsKey(shortKey));
                Assert.Equal(separate, converted.PortableInstallLocations[stableKey].InstallDirectory);
                Assert.Equal(betaLocation, converted.PortableInstallLocations[betaKey]);

                cfg.PortableInstallLocations = null;
                cfg.PortableInstallLayouts = new()
                {
                    [PortableInstallLocations.ShortKey("demo", "prod", "beta", platform)] = shared
                };
                await JsonFiles.WriteAsync(reviewConfig, cfg);
                var unchanged = await File.ReadAllBytesAsync(reviewConfig);
                Assert.Equal(1, await Program.MainAsync(["install-location", "set", shared, "--layout", "simple", "--config", reviewConfig]));
                Assert.Equal(unchanged, await File.ReadAllBytesAsync(reviewConfig));
                cfg.PortableInstallLocations = new() { [stableKey] = new(shared, Guid.NewGuid().ToString("N")) };
                await JsonFiles.WriteAsync(reviewConfig, cfg);
                Assert.Empty(Directory.EnumerateFileSystemEntries(shared));
                Assert.Equal(1, await Program.MainAsync(["run", "--no-launch", "--config", reviewConfig]));
                Assert.Empty(Directory.EnumerateFileSystemEntries(shared));
                var betaTree = Path.Combine(shared, "demo");
                var installedBeta = Directory.CreateDirectory(Path.Combine(betaTree, "prod", "beta", "1.0.0", platform)).FullName;
                var foreignPayload = Path.Combine(installedBeta, "foreign.bin");
                await File.WriteAllTextAsync(foreignPayload, "keep installed beta");
                Assert.Equal(1, await Program.MainAsync(["run", "--no-launch", "--config", reviewConfig]));
                Assert.Equal("keep installed beta", await File.ReadAllTextAsync(foreignPayload));
                Directory.Delete(betaTree, recursive: true);
                await ExpectCommand(["install-location", "set", separate, "--layout", "simple", "--config", reviewConfig]);
                await ExpectCommand(["run", "--no-launch", "--config", reviewConfig]);
                Assert.Empty(Directory.EnumerateFileSystemEntries(shared));
                Assert.Equal(payloads["3.0.0"], await File.ReadAllBytesAsync(Path.Combine(separate, "game.exe")));

                var live = Path.Combine(review.FullName, "stable-live");
                var dormantBase = Path.Combine(live, "short-base");
                var stableLocation = new PortableInstallLocationOverride(live, Guid.NewGuid().ToString("N"));
                cfg.PortableInstallLayouts = null;
                cfg.PortableInstallLocations = new() { [stableKey] = stableLocation };
                cfg.VersionPolicy = "exact";
                cfg.RequestedVersion = "2.0.0";
                await JsonFiles.WriteAsync(reviewConfig, cfg);
                await ExpectCommand(["run", "--no-launch", "--config", reviewConfig]);

                cfg.PortableInstallLocations = null;
                cfg.PortableShortInstallRoot = dormantBase;
                cfg.Channel = "beta";
                cfg.RequestedVersion = "1.0.0";
                await JsonFiles.WriteAsync(reviewConfig, cfg);
                await ExpectCommand(["run", "--no-launch", "--config", reviewConfig]);
                var dormant = PortableInstallLocations.ShortPath(dormantBase, "demo", "prod", "beta", platform);
                var dormantState = await File.ReadAllBytesAsync(SimpleInstallLayout.StatePath(dormant));

                cfg.PortableInstallLocations = new() { [stableKey] = stableLocation };
                cfg.PortableInstallLayouts = new()
                {
                    [PortableInstallLocations.ShortKey("demo", "prod", "beta", platform)] = separate
                };
                cfg.Channel = "stable";
                cfg.RequestedVersion = "3.0.0";
                await JsonFiles.WriteAsync(reviewConfig, cfg);
                var update = await LauncherPaths.LoadResolvedAsync(reviewConfig);
                update.ConfirmSimpleFiles = (_, _) => Task.FromResult(true);
                using (var http = SecureHttpClientFactory.Create(update)) await CatalogResolver.ResolveAsync(update, http);
                var rejected = await Assert.ThrowsAsync<InstallPathConflictException>(() => Install(update));
                Assert.Equal(dormant, rejected.ProtectedPath);
                Assert.Equal(payloads["2.0.0"], await File.ReadAllBytesAsync(Path.Combine(live, "game.exe")));
                Assert.Equal(payloads["1.0.0"], await File.ReadAllBytesAsync(Path.Combine(dormant, "game.exe")));
                Assert.Equal(dormantState, await File.ReadAllBytesAsync(SimpleInstallLayout.StatePath(dormant)));
                Assert.False(Directory.Exists(SimpleInstallLayout.PreviousPath(live)));
                Assert.False(File.Exists(update.SimpleLayout!.JournalPath));
            }
            Assert.Equal(payloads["2.0.0"], await File.ReadAllBytesAsync(destination + ".previous/game.exe"));
            var exact = await JsonFiles.ReadAsync<LauncherConfig>(configPath);
            exact.VersionPolicy = "exact";
            exact.RequestedVersion = "2.0.0";
            await JsonFiles.WriteAsync(configPath, exact);
            Assert.Equal(0, await Program.MainAsync(["install-location", "set", other, "--move-installed", "--config", configPath]));
            var moved = shortLayout ? Path.Combine(other, "demo", platform) : other;
            Assert.Equal(moved, (await Current()).InstallDir);
            Assert.Equal(payloads["3.0.0"], await File.ReadAllBytesAsync(Path.Combine(moved, "game.exe")));
            Assert.Equal(payloads["3.0.0"], await File.ReadAllBytesAsync(firstPath));
            Assert.Equal("my notes", await File.ReadAllTextAsync(Path.Combine(preserved, "operator-note.txt")));
            if (OperatingSystem.IsWindows() && shortLayout && reselectDefault)
            {
                var update = await Current();
                update.ConfirmSimpleFiles = (_, _) => Task.FromResult(true);
                await Install(update);
                var retiredLayout = update.SimpleLayout!;
                var markerFile = Path.Combine(retiredLayout.Previous, "keep-after-removal.txt");
                await File.WriteAllTextAsync(markerFile, "preserved through update and rollback");
                var launcher = Path.Combine(root.CreateSubdirectory("removal-launcher").FullName, "UeDtLauncher.exe");
                var account = new WindowsUninstallAccount(root.CreateSubdirectory("removal-account").FullName,
                    Path.Combine(root.FullName, "removal-receipts"), "general", "", "", "");
                PortableUninstall Removal() => new(configPath, launcher, new(true, false), account);
                var plan = Removal().ReadAppRemoval("demo", retiredLayout.Previous, default);
                Assert.Null(Assert.Single(plan.Targets).Block);
                var removal = Removal().ApplyAppRemoval(plan, includeData: false);
                Assert.False(removal.Incomplete);
                var retained = Path.Combine(Assert.Single(removal.Folders), Path.GetFileName(markerFile));
                Assert.False(Directory.Exists(retiredLayout.Previous));
                Assert.Equal(payloads["2.0.0"], await File.ReadAllBytesAsync(Path.Combine(moved, "game.exe")));
                exact.RequestedVersion = "3.0.0";
                await JsonFiles.WriteAsync(configPath, exact);
                var third = await Current();
                await Install(third);
                var restore = Assert.IsType<RollbackPreview>(await BackupManager.ReadSelectionPreviewAsync(third));
                Assert.Equal("2.0.0", restore.RestoreVersion);
                Assert.True(await BackupManager.RestoreSelectionAsync(third, restore.BackupId,
                    expectedFingerprint: restore.MetadataFingerprint));
                Assert.Equal(payloads["2.0.0"], await File.ReadAllBytesAsync(Path.Combine(moved, "game.exe")));
                Assert.Equal("preserved through update and rollback", await File.ReadAllTextAsync(retained));
            }
            if (OperatingSystem.IsWindows() && rejectedLength == 0 && !shortLayout)
            {
                Recommend("2.0.0", 100);
                var current = await Current();
                var lateNote = Path.Combine(moved, "late-operator-note.txt");
                // Add the file on the staged manifest read, after the live inventory.
                beforeNextSecondManifest = () =>
                    beforeNextSecondManifest = () => File.WriteAllText(lateNote, "added while checking");
                var changed = await Assert.ThrowsAsync<IOException>(() => Install(current));
                Assert.Contains("파일 목록이 바뀌었습니다", changed.Message);
                Assert.Equal("added while checking", await File.ReadAllTextAsync(lateNote));
                Assert.Equal(payloads["3.0.0"], await File.ReadAllBytesAsync(Path.Combine(moved, "game.exe")));
                File.Delete(lateNote);
                var choice = new ReleaseSelection("demo", "prod", "stable", platform, "2.0.0");
                var update = new LauncherUiOperationContext(false, choice.ProjectId, choice.Environment, choice.Channel,
                    choice.Platform, "exact", choice.Version, choice);
                var manual = await LauncherUiOperations.ExecuteAsync(update,
                    await LauncherPaths.LoadResolvedAsync(configPath), repair: false, launch: false, _ => { }, logger: null);
                Assert.Equal(LauncherUiCompletion.Completed, manual.Completion);
                Assert.Equal(choice.Version, manual.Status.InstalledVersion);
                Assert.Null(manual.SupervisorExited);
                Assert.Equal(payloads["2.0.0"], await File.ReadAllBytesAsync(Path.Combine(moved, "game.exe")));
                Assert.Equal(payloads["3.0.0"], await File.ReadAllBytesAsync(Path.Combine(moved + ".previous", "game.exe")));
            }
        }
        finally
        {
            SimpleFolderSwap.Fault.Value = oldFault;
            Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", oldDataRoot);
            await server.StopAsync();
            root.Delete(recursive: true);
        }

        async Task AssertRecordContent(string folder)
        {
            foreach (var path in recordPaths)
                Assert.Equal(recordNamedContent, await File.ReadAllBytesAsync(SafePath.ResolveInside(folder, path)));
        }
    }

    internal static async Task ExpectCommand(string[] arguments)
    {
        var previous = Console.Error;
        using var errors = new StringWriter();
        try
        {
            Console.SetError(errors);
            Assert.True(await Program.MainAsync(arguments) == 0, errors.ToString());
        }
        finally { Console.SetError(previous); }
    }

    private static async Task<JsonElement> ReadStatus(string configPath)
    {
        var previous = Console.Out;
        using var output = new StringWriter();
        try
        {
            Console.SetOut(output);
            Assert.Equal(0, await Program.MainAsync(["status", "--format", "json", "--config", configPath]));
            using var document = JsonDocument.Parse(output.ToString());
            return document.RootElement.GetProperty("installation").Clone();
        }
        finally { Console.SetOut(previous); }
    }

    internal static X509Certificate2 Certificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
    }
}
