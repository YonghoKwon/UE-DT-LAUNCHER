using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class LegacyAppRemovalVerificationTests
{
    [Theory]
    [InlineData(10, 20, false)]
    [InlineData(20, 10, true)]
    public async Task UsesTheInstalledProjectsTrustSequenceWithoutUpdatingEitherFile(long defaultSequence, long selectedSequence, bool allowed)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        await using var server = builder.Build();
        server.Urls.Add("http://127.0.0.1:0");
        var sequence = 15L;
        var omitVersion = false;
        var unavailable = false;
        var origin = "";
        var rawManifest = "";
        var manifestSignature = "";
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        server.MapGet("/api/v1/catalog", () => unavailable ? Results.StatusCode(503) : Results.Text(SignedCatalog()));
        server.MapGet("/manifest", () => rawManifest);
        server.MapGet("/signature", () => manifestSignature);
        await server.StartAsync();
        origin = server.Urls.Single();

        var config = fixture.Settings();
        config.DistributionServerUrl = origin;
        config.ProjectId = "project-a";
        config.Environment = "dev";
        config.RequireSignedManifests = true;
        config.Security.CredentialName = null;
        config.Security.RequireHttps = false;
        config.ManifestPublicKeyPath = Path.Combine(fixture.Path, "public.pem");
        config.Security.TrustedSigningKeys = [new() { KeyId = "fixture-signer", PublicKeyPath = config.ManifestPublicKeyPath }];
        await File.WriteAllTextAsync(config.ManifestPublicKeyPath, signer.ExportSubjectPublicKeyInfoPem());
        await JsonFiles.WriteAsync(fixture.Configuration, config);

        var release = new ReleaseSelection("project-b", "dev", "stable", "windows-x64", "1.0.0");
        var app = Directory.CreateDirectory(SafePath.ResolveInside(config.InstallDir, release.ReleaseId)).FullName;
        var payload = Path.Combine(app, "demo.exe");
        await File.WriteAllTextAsync(payload, "fixture payload");
        var manifest = new LauncherManifest
        {
            AppId = release.ProjectId, Platform = release.Platform, Channel = release.Channel, Version = release.Version,
            EntryPoint = "demo.exe", Files = [new() { Path = "demo.exe", Size = new FileInfo(payload).Length,
                Sha256 = await Hashing.Sha256FileAsync(payload) }]
        };
        rawManifest = JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonFiles.Options) { WriteIndented = false });
        manifestSignature = ManifestSignatureVerifier.Sign(rawManifest, signer.ExportPkcs8PrivateKeyPem());
        var metadata = SafePath.ResolveInside(config.StateRootDir, release.ReleaseId);
        await JsonFiles.WriteAsync(Path.Combine(metadata, "installed-manifest.json"), manifest);
        await JsonFiles.WriteAsync(Path.Combine(metadata, "install-state.json"), new InstallState
        {
            Version = release.Version, Platform = release.Platform, Channel = release.Channel, Environment = release.Environment,
            ManifestSha256 = ResumeCache.Digest(rawManifest)
        });

        var first = await WriteTrust(config.ProjectId!, defaultSequence);
        var second = await WriteTrust(release.ProjectId, selectedSequence);
        var firstBefore = await File.ReadAllBytesAsync(first);
        var secondBefore = await File.ReadAllBytesAsync(second);
        Assert.Equal(allowed, ReadTarget().Block is null);
        sequence = 25;
        omitVersion = true;
        Assert.Contains("관리자에게 해당 버전", ReadTarget().Block);
        unavailable = true;
        Assert.Contains("서버 연결", ReadTarget().Block);
        Assert.Equal(firstBefore, await File.ReadAllBytesAsync(first));
        Assert.Equal(secondBefore, await File.ReadAllBytesAsync(second));

        PortableUninstall.AppRemovalTarget ReadTarget() => Assert.Single(new PortableUninstall(fixture.Configuration,
            fixture.Executable, new(true, false), fixture.Account).ReadAppRemoval(release.ProjectId, app, default).Targets);

        async Task<string> WriteTrust(string project, long latest)
        {
            var state = LauncherPaths.For(config, fixture.Configuration, project, release.Platform);
            var path = Path.Combine(state.RootDir, "catalog-trust.json");
            await JsonFiles.WriteAsync(path, new CatalogTrustState
            { HighestSequenceByCatalog = new() { [origin + "/api/v1/catalog"] = latest } });
            return path;
        }

        string SignedCatalog()
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new DistributionCatalog
            {
                SchemaVersion = 2, Sequence = sequence, IssuedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1).ToString("O"),
                Projects = omitVersion ? [] : [new() { ProjectId = "project-b", Releases = [new()
                {
                    Environment = "dev", Platform = "windows-x64", Version = "1.0.0", IsLatest = true,
                    ManifestUrl = origin + "/manifest", ManifestSignatureUrl = origin + "/signature"
                }] }]
            }, JsonFiles.Options);
            var signature = JsonSerializer.Serialize(new DetachedSignatureEnvelope
            {
                KeyId = "fixture-signer", Signature = Convert.ToBase64String(signer.SignData(bytes, HashAlgorithmName.SHA256))
            }, JsonFiles.Options);
            return JsonSerializer.Serialize(new DistributionEnvelope(Convert.ToBase64String(bytes), signature), JsonFiles.Options);
        }
    }
}
