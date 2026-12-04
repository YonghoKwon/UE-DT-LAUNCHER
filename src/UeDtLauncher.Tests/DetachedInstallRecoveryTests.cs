using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class DetachedInstallRecoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldPreparationRequiresSignedProofEvenWhenTheOldReleaseIsGone(bool tampered)
    {
        using var directory = new TempDirectory();
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var live = Path.Combine(directory.Path, "live");
        var state = Path.Combine(directory.Path, "state");
        var publicKey = Path.Combine(directory.Path, "public.pem");
        await File.WriteAllTextAsync(publicKey, signing.ExportSubjectPublicKeyInfoPem());
        var old = new ReleaseSelection("demo", "prod", "stable",
            OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64", "1.0.0");
        var current = old with { Version = "2.0.0" };
        var layout = new SimpleInstallLayout(live, Guid.NewGuid().ToString("N"), state) { IsShort = true };
        var config = new LauncherConfig
        {
            SchemaVersion = 2, ProjectId = current.ProjectId, TargetPlatform = current.Platform,
            InstallDir = live, StateRootDir = state, SelectedRelease = current, ManifestPublicKeyPath = publicKey
        };
        var payload = "verified file"u8.ToArray();
        var manifest = new LauncherManifest
        {
            AppId = old.ProjectId, Version = old.Version, Platform = old.Platform, EntryPoint = "game.exe",
            Files = [new() { Path = "game.exe", Size = payload.Length, Sha256 = Convert.ToHexString(SHA256.HashData(payload)) }]
        };
        var json = JsonSerializer.Serialize(manifest, JsonFiles.Options);
        var signature = Convert.ToBase64String(signing.SignData(System.Text.Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256));
        var attempt = Guid.NewGuid().ToString("N");
        var paths = layout.DetachedStagePaths(attempt);
        _ = layout.BeginDetachedWork(paths.State, attempt, old, new(manifest, json, true, signature));
        Directory.CreateDirectory(live);
        Directory.CreateDirectory(paths.Install);
        Directory.CreateDirectory(paths.Staging);
        var liveFile = Path.Combine(live, "game.exe");
        var stageFile = Path.Combine(paths.Install, "game.exe");
        var pendingFile = Path.Combine(paths.Staging, "game.exe");
        foreach (var file in new[] { liveFile, stageFile, pendingFile }) await File.WriteAllBytesAsync(file, payload);
        if (tampered) await File.WriteAllTextAsync(Path.Combine(paths.State, "preparation-manifest.sig"), "invalid");

        using var http = new HttpClient(new UnexpectedNetwork());
        await layout.RecoverDetachedWorkAsync(config, current, new(new LauncherManifest(), "current", true), http,
            _ => { }, CancellationToken.None);

        Assert.Equal(payload, await File.ReadAllBytesAsync(liveFile));
        Assert.Equal(tampered, Directory.Exists(paths.Install));
        Assert.Equal(tampered, Directory.Exists(paths.State));
        Assert.Equal(tampered, File.Exists(pendingFile));
    }

    private sealed class UnexpectedNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new Xunit.Sdk.XunitException("Archived preparation must be verified locally.");
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("detached-recovery-");
        internal string Path => directory.FullName;
        public void Dispose() => directory.Delete(recursive: true);
    }
}
