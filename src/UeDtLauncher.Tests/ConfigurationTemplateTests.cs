using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class ConfigurationTemplateTests
{
    [Theory]
    [InlineData("general")]
    [InlineData("developer")]
    public void DistributionTemplateUsesExplicitSignedHttpAndManagedLinuxPaths(string profile)
    {
        var config = LauncherConfigurationTemplates.Distribution(new(Profile: profile, Platform: "linux-x64"));
        Assert.Equal(3, config.SchemaVersion); Assert.Equal("request-signature-v1", config.Security.AuthenticationMode);
        Assert.False(config.Security.RequireHttps); Assert.True(config.RequireSignedManifests);
        Assert.Equal("/var/lib/ue-dt-launcher/apps", config.InstallDir); Assert.Equal("/api/v1/catalog", new Uri(config.CatalogUrl!).AbsolutePath);
        Assert.Null(config.ServiceMode); LauncherConfigValidator.Validate(config);
    }

    [Fact]
    public void ExistingHttpsBearerModeIsAvailable_ButHttpBearerIsNot()
    {
        var config = LauncherConfigurationTemplates.Distribution(new(ServerUrl: "https://updates.example.com", AuthenticationMode: "bearer", DeploymentMode: "portable"));
        Assert.Equal(2, config.SchemaVersion); Assert.True(config.Security.RequireHttps);
        Assert.Throws<ArgumentException>(() => LauncherConfigurationTemplates.Distribution(new(AuthenticationMode: "bearer")));
        Assert.Throws<ArgumentException>(() => LauncherConfigurationTemplates.Distribution(new(ServerUrl: "http://user:password@localhost")));
    }

    [Fact]
    public void NewPortableConfigurationBindsShortPathsByProjectPlatformAndTrack()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var config = LauncherConfigurationTemplates.Distribution(new(DeploymentMode: "portable", Platform: platform));
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        LauncherPaths.ResolveInPlace(config, Path.Combine(root, "launcher.json"));
        var stable = new ReleaseSelection("demo", "prod", "stable", platform, "1.0.0");
        VersionedReleasePaths.Bind(config, stable);
        Assert.Equal(Path.Combine(root, "app", "demo", platform), config.InstallDir);
        var stableLock = LauncherPaths.UpdateLockPath(config);
        VersionedReleasePaths.Bind(config, stable with { Version = "2.0.0" });
        Assert.Equal(stableLock, LauncherPaths.UpdateLockPath(config));
        VersionedReleasePaths.Bind(config, stable with { ProjectId = "demo-two" });
        Assert.Equal(Path.Combine(root, "app", "demo-two", platform), config.InstallDir);
        VersionedReleasePaths.Bind(config, stable with { Environment = "dev", Channel = "beta" });
        Assert.Equal(Path.Combine(root, "app", "demo", ".tracks", "dev", "beta", platform), config.InstallDir);
        Assert.NotEqual(stableLock, LauncherPaths.UpdateLockPath(config));

        var key = PortableInstallLocations.ShortKey(stable.ProjectId, stable.Environment, stable.Channel, platform);
        config.PortableInstallLayouts = new() { [key] = Path.Combine(root, "versioned") };
        VersionedReleasePaths.Bind(config, stable);
        Assert.Null(config.SimpleLayout);
        Assert.Equal(Path.Combine(root, "versioned", "demo", "prod", "stable", "1.0.0", platform), config.InstallDir);
        VersionedReleasePaths.Bind(config, stable with { Environment = "dev", Channel = "beta" });
        Assert.True(config.SimpleLayout!.IsShort);

        var legacySimple = Path.Combine(root, "legacy-simple");
        var beta = stable with { Environment = "dev", Channel = "beta" };
        var betaBase = Path.Combine(root, "beta");
        var betaDirectory = PortableInstallLocations.ShortPath(betaBase, beta.ProjectId, beta.Environment, beta.Channel, platform);
        var betaSimpleKey = PortableInstallLocations.TrackSimpleKey(beta.ProjectId, beta.Environment, beta.Channel, platform);
        var betaSimple = Path.Combine(root, "beta-simple");
        PortableInstallLocations.Set(config, betaSimpleKey, new(betaSimple, Guid.NewGuid().ToString("N")));
        config.PortableInstallLayouts = null;
        VersionedReleasePaths.Bind(config, stable);
        Assert.Equal(Path.Combine(root, "app", "demo", platform), config.InstallDir);
        VersionedReleasePaths.Bind(config, beta);
        Assert.Equal(betaSimple, config.InstallDir);
        Assert.True(config.SimpleLayout!.IsTrackScoped);
        Assert.False(config.SimpleLayout.IsShort);
        config.PortableInstallLocations!.Remove(betaSimpleKey);
        config.PortableInstallLayouts = new() { [key] = Path.Combine(root, "versioned") };
        PortableInstallLocations.Set(config, PortableInstallLocations.SimpleKey(stable.ProjectId, platform),
            new(legacySimple, Guid.NewGuid().ToString("N")));
        PortableInstallLocations.Set(config, PortableInstallLocations.ShortKey(beta.ProjectId, beta.Environment, beta.Channel, platform),
            new(betaDirectory, Guid.NewGuid().ToString("N")));
        VersionedReleasePaths.Bind(config, stable);
        Assert.Null(config.SimpleLayout);
        Assert.Equal(Path.Combine(root, "versioned", "demo", "prod", "stable", "1.0.0", platform), config.InstallDir);
        VersionedReleasePaths.Bind(config, beta);
        Assert.Equal(betaDirectory, config.InstallDir);
        Assert.True(config.SimpleLayout!.IsShort);
        config.PortableShortInstallRoot = null;
        VersionedReleasePaths.Bind(config, stable with { Channel = "dev" });
        Assert.Equal(legacySimple, config.InstallDir);
        Assert.False(config.SimpleLayout!.IsShort);
    }

    [Fact]
    public async Task MissingPublicKeyIsNotHealthy_EvenWithNoKeysToEnumerate()
    {
        var root = Path.Combine(Path.GetTempPath(), "uedt-template-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            var config = new LauncherConfig { SchemaVersion = 2, DeploymentMode = "portable", RequireSignedManifests = true, ManifestUrl = "https://example.com/manifest", Security = new() { CredentialName = "not-configured" } };
            var path = Path.Combine(root, "config.json"); await JsonFiles.WriteAsync(path, config);
            var report = await LauncherDoctor.RunAsync(path, false, agentContext: true);
            Assert.False(report.Healthy); Assert.Contains(report.Checks, c => c.Name == "signing-keys" && !c.Success);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SampleCommandDoesNotOverwriteExistingConfiguration()
    {
        var path = Path.Combine(Path.GetTempPath(), "uedt-sample-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await File.WriteAllTextAsync(path, "preserve-me");
            Assert.Equal(1, await UeDtLauncher.Program.MainAsync(["sample-config", "--output", path]));
            Assert.Equal("preserve-me", await File.ReadAllTextAsync(path));
            Assert.Equal(0, await UeDtLauncher.Program.MainAsync(["sample-config", "--output", path, "--platform", "linux-x64", "--force"]));
            var config = JsonSerializer.Deserialize<LauncherConfig>(await File.ReadAllTextAsync(path), JsonFiles.Options)!;
            Assert.Equal(3, config.SchemaVersion); Assert.Equal("managed-agent", config.DeploymentMode);
        }
        finally { File.Delete(path); }
    }
}
