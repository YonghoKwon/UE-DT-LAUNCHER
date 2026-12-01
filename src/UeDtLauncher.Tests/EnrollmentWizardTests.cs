using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection("Device authentication settings")]
public sealed class EnrollmentWizardTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "uedt-wizard-" + Guid.NewGuid().ToString("N"));
    private readonly string? originalRoot = Environment.GetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT");

    public EnrollmentWizardTests() => Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", root);

    [Fact]
    public async Task ReplacedSessionProfileIsRejectedBeforeNetworkOrPublication()
    {
        var input = await WriteSessionAsync("pc-a");
        var session = await JsonFiles.ReadAsync<EnrollmentSession>(input.Session);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var origin = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        await JsonFiles.WriteAsync(input.Session, session with { Profile = MakeProfile(origin) });
        var output = Path.Combine(root, "output", "launcher.json");

        await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.FinishAsync(input.Profile, input.Session, output));

        Assert.False(listener.Pending());
        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
    }

    [Fact]
    public async Task ExistingBearerNamePreventsKeyCreation()
    {
        var profile = Path.Combine(root, EnrollmentWizard.ProfileFileName);
        await JsonFiles.WriteAsync(profile, MakeProfile());
        CredentialStore.Save("existing", "fixture-token");
        var output = Path.Combine(root, "request");

        var failure = await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.PrepareAsync(profile, "existing", output));

        Assert.Contains("다른 PC 이름", failure.Message);
        Assert.Equal("fixture-token", CredentialStore.Read("existing"));
        Assert.False(File.Exists(DeviceCredentials.PathFor("existing")));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task DifferentSigningKeyIdGivesNextActionWithoutReplacingKey()
    {
        var profile = Path.Combine(root, EnrollmentWizard.ProfileFileName);
        await JsonFiles.WriteAsync(profile, MakeProfile());
        DeviceCredentials.Generate("existing", "operator-assigned");
        var path = DeviceCredentials.PathFor("existing");
        var original = File.ReadAllBytes(path);
        var output = Path.Combine(root, "request");

        var failure = await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.PrepareAsync(profile, "existing", output));

        Assert.Contains("다른 PC 이름", failure.Message);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task DifferentSessionsCannotReplaceEachOthersReport()
    {
        var first = await WriteSessionAsync("pc-a");
        var second = await WriteSessionAsync("pc-b");
        var output = Path.Combine(root, "launcher.json");
        var referenceFirst = await EnrollmentWizard.FinishAsync(first.Profile, first.Session, Path.Combine(root, "reference-a.json"));
        var referenceSecond = await EnrollmentWizard.FinishAsync(second.Profile, second.Session, Path.Combine(root, "reference-b.json"));
        var results = await Task.WhenAll(CompleteAsync(first), CompleteAsync(second));
        Assert.Single(results, result => result);

        var winner = results[0] ? first : second;
        var loser = results[0] ? second : first;
        var report = output + ".doctor.json";
        var owned = await File.ReadAllBytesAsync(report);
        Assert.False(await CompleteAsync(loser));
        Assert.Equal(owned, await File.ReadAllBytesAsync(report));
        using var document = JsonDocument.Parse(owned);
        using var reference = JsonDocument.Parse(await File.ReadAllBytesAsync((results[0] ? referenceFirst : referenceSecond).ReportPath));
        Assert.Equal(reference.RootElement.GetProperty("configurationSha256").GetString(),
            document.RootElement.GetProperty("configurationSha256").GetString());
        Assert.True(await CompleteAsync(winner));

        async Task<bool> CompleteAsync((string Profile, string Session) input)
        {
            try
            {
                var result = await EnrollmentWizard.FinishAsync(input.Profile, input.Session, output);
                Assert.False(result.Confirmed);
                return true;
            }
            catch (Exception error) when (error is CliArgumentException or IOException) { return false; }
        }
    }

    private async Task<(string Profile, string Session)> WriteSessionAsync(string name)
    {
        var directory = Path.Combine(root, name);
        var profilePath = Path.Combine(directory, EnrollmentWizard.ProfileFileName);
        var sessionPath = Path.Combine(directory, EnrollmentWizard.SessionFileName);
        var profile = MakeProfile();
        await JsonFiles.WriteAsync(profilePath, profile);
        var device = DeviceCredentials.Generate(name, name + "-key");
        var bundle = new DeviceEnrollmentBundle(1, name, device.KeyId, device.PublicKeyPem, "fixture", [], DateTimeOffset.UtcNow);
        await JsonFiles.WriteAsync(sessionPath, new EnrollmentSession(1, LauncherBuildInfo.Platform, profile, bundle));
        return (profilePath, sessionPath);
    }

    private static EnrollmentProfile MakeProfile(string origin = "http://127.0.0.1:1")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new(1, origin, "demo", "prod", "stable", "general", "release-1",
            key.ExportSubjectPublicKeyInfoPem(), EnrollmentWizard.Digest(key.ExportSubjectPublicKeyInfo()));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", originalRoot);
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
