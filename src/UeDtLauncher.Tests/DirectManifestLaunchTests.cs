using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection("Device authentication settings")]
public sealed class DirectManifestLaunchTests
{
    [AvaloniaTheory]
    [InlineData("2.0.0")]
    [InlineData("1.0.0")]
    [InlineData(null)]
    public async Task ExplicitLaunchChecksSignedDirectManifestAndCreatesTicketOffTheUiThread(string? replacementVersion)
    {
        var root = Directory.CreateTempSubdirectory("uedt-direct-launch-");
        const string rootOverride = "UE_DT_AGENT_DATA_ROOT";
        const string credentialName = "ux3-direct-launch";
        const string token = "test-only-direct-manifest-credential";
        var previousRoot = Environment.GetEnvironmentVariable(rootOverride);
        var previousBoundary = RuntimeLauncher.Boundary.Value;
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificateKey = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", certificateKey, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        const string pfxPassword = "fixture-only-tls";
        var pfxPath = Path.Combine(root.FullName, "fixture.pfx");
        await File.WriteAllBytesAsync(pfxPath, cert.Export(X509ContentType.Pfx, pfxPassword));

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
            options.Listen(IPAddress.Loopback, 0, listener => listener.UseHttps(pfxPath, pfxPassword)));
        await using var app = builder.Build();
        SignedManifest? response = null;
        app.MapGet("/manifest.json", (HttpContext http) => http.Request.Headers.Authorization == $"Bearer {token}"
            ? Results.Text(Volatile.Read(ref response)!.Json, "application/json") : Results.Unauthorized());
        app.MapGet("/manifest.sig", (HttpContext http) => http.Request.Headers.Authorization == $"Bearer {token}"
            ? Results.Text(Volatile.Read(ref response)!.Signature) : Results.Unauthorized());

        try
        {
            Environment.SetEnvironmentVariable(rootOverride, Path.Combine(root.FullName, "owned-credentials"));
            CredentialStore.Save(credentialName, token);
            await app.StartAsync();
            var origin = Assert.Single(app.Urls);
            var payload = "fixture installation A"u8.ToArray();
            var original = Manifest("1.0.0", payload, origin);
            Volatile.Write(ref response, Sign(original, signer));

            var config = new LauncherConfig
            {
                ProjectId = "demo",
                ManifestUrl = origin + "/manifest.json",
                ManifestSignatureUrl = origin + "/manifest.sig",
                ManifestPublicKeyPath = Path.Combine(root.FullName, "manifest.pem"),
                RequireSignedManifests = true,
                InstallDir = Path.Combine(root.FullName, "app"),
                Security = new()
                {
                    CredentialName = credentialName,
                    RequireHttps = true,
                    CustomCaCertificatePath = Path.Combine(root.FullName, "ca.cer")
                }
            };
            await File.WriteAllTextAsync(config.ManifestPublicKeyPath, signer.ExportSubjectPublicKeyInfoPem());
            await File.WriteAllBytesAsync(config.Security.CustomCaCertificatePath, cert.Export(X509ContentType.Cert));
            LauncherPaths.ResolveInPlace(config, Path.Combine(root.FullName, "launcher.json"));
            Directory.CreateDirectory(config.InstallDir);
            var entry = Path.Combine(config.InstallDir, "game.exe");
            await File.WriteAllBytesAsync(entry, payload);
            await JsonFiles.WriteAsync(config.InstalledManifestPath, original);
            RuntimeStore.Initialize(config);
            var before = await File.ReadAllBytesAsync(RuntimeStore.RecordPath(config));
            var context = new LauncherUiOperationContext(false, "demo", config.Environment, config.Channel,
                config.TargetPlatform, "latest", null, null);
            var installation = await LauncherUiOperations.CheckAsync(context, config, _ => { });
            Assert.Equal("1.0.0", installation.Status.InstalledVersion);
            Assert.False(installation.Status.UpdateRequired);

            if (replacementVersion is not null)
                Volatile.Write(ref response, Sign(Manifest(replacementVersion, "replacement B"u8.ToArray(), origin), signer));
            using var cancellation = new CancellationTokenSource();
            var stages = new List<string>();
            RuntimeLauncher.Boundary.Value = stage =>
            {
                Assert.False(Dispatcher.UIThread.CheckAccess());
                stages.Add(stage);
                if (stage == "ticket-created") cancellation.Cancel();
            };

            Assert.True(Dispatcher.UIThread.CheckAccess());
            if (replacementVersion is not null)
            {
                await Assert.ThrowsAsync<InvalidDataException>(() =>
                    LauncherUiOperations.LaunchInstalledAsync(context, installation, CancellationToken.None));
                Assert.Empty(stages);
                Assert.Equal(before, await File.ReadAllBytesAsync(RuntimeStore.RecordPath(config)));
            }
            else
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    LauncherUiOperations.LaunchInstalledAsync(context, installation, cancellation.Token));
                Assert.Equal(new[] { "authorized", "ticket-created", "before-host-start" }, stages);
                Assert.Equal(RuntimeState.Quiescent, RuntimeStore.Observe(config).State);
                Assert.Equal("launch-aborted", RuntimeStore.Read(config)?.Origin);
            }
            Assert.Equal("exact", config.VersionPolicy);
            Assert.Equal("1.0.0", config.RequestedVersion);
            Assert.Equal(payload, await File.ReadAllBytesAsync(entry));
        }
        finally
        {
            RuntimeLauncher.Boundary.Value = previousBoundary;
            Environment.SetEnvironmentVariable(rootOverride, previousRoot);
            await app.StopAsync();
            root.Delete(recursive: true);
        }
    }

    private static LauncherManifest Manifest(string version, byte[] payload, string origin) => new()
    {
        AppId = "demo", Version = version, EntryPoint = "game.exe",
        Files = [new()
        {
            Path = "game.exe", Url = origin + "/game.exe", Size = payload.Length,
            Sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant()
        }]
    };

    private static SignedManifest Sign(LauncherManifest manifest, ECDsa key)
    {
        var json = JsonSerializer.Serialize(manifest, JsonFiles.Options);
        return new(json, Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256)));
    }

    private sealed record SignedManifest(string Json, string Signature);
}
