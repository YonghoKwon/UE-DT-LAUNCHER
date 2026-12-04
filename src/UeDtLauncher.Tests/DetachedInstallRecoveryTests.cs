using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class DetachedInstallRecoveryTests
{
    [Theory]
    [InlineData("before-owner", false)]
    [InlineData("owner", true)]
    [InlineData("manifest", true)]
    [InlineData("signature", true)]
    [InlineData("receipt-draft", true)]
    [InlineData("fresh", false)]
    [InlineData("stage", false)]
    [InlineData("unrelated", false)]
    public async Task UnpublishedPreparationRequiresAnOldOwnerAndOnlyKnownProofFiles(string boundary, bool removed)
    {
        using var directory = new TempDirectory();
        var live = Path.Combine(directory.Path, "live");
        var state = Path.Combine(directory.Path, "state");
        var release = new ReleaseSelection("demo", "prod", "stable",
            OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64", "2.0.0");
        var layout = new SimpleInstallLayout(live, Guid.NewGuid().ToString("N"), state);
        var config = new LauncherConfig { InstallDir = live, StateRootDir = state, SelectedRelease = release };
        Directory.CreateDirectory(live);
        var active = Path.Combine(live, "active.txt");
        await File.WriteAllTextAsync(active, "keep active");
        const string attempt = "ffffffffffffffffffffffffffffffff";
        // Earlier unknown attempts may not prevent recovery of later attempts.
        for (var i = 0; i < 70; i++)
            Directory.CreateDirectory(layout.DetachedStagePaths(i.ToString("x32")).State);
        var paths = layout.DetachedStagePaths(attempt);
        Directory.CreateDirectory(paths.State);
        if (boundary != "before-owner")
            await JsonFiles.WriteAsync(Path.Combine(paths.State, "preparation-owner.json"), new
            {
                Attempt = attempt, layout.Generation,
                CreatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(boundary == "fresh" ? 0 : -10)
            });
        if (boundary is "manifest" or "signature" or "receipt-draft")
            await File.WriteAllTextAsync(Path.Combine(paths.State, "preparation-manifest.json"), "interrupted proof");
        if (boundary is "signature" or "receipt-draft")
            await File.WriteAllTextAsync(Path.Combine(paths.State, "preparation-manifest.sig"), "interrupted signature");
        if (boundary == "receipt-draft")
            await File.WriteAllTextAsync(Path.Combine(paths.State, "preparation.pending"), "interrupted receipt");
        if (boundary == "stage") Directory.CreateDirectory(paths.Install);
        if (boundary == "unrelated") await File.WriteAllTextAsync(Path.Combine(paths.State, "unrelated.txt"), "keep");

        using var http = new HttpClient(new UnexpectedNetwork());
        await layout.RecoverDetachedWorkAsync(config, release, new(new LauncherManifest(), "current", true), http,
            _ => { }, CancellationToken.None);

        Assert.Equal(removed, !Directory.Exists(paths.State));
        Assert.Equal("keep active", await File.ReadAllTextAsync(active));
        Assert.Equal(removed ? 70 : 71, Directory.EnumerateDirectories(Path.GetDirectoryName(paths.State)!).Count());
    }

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
