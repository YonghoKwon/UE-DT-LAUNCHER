using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;

namespace UeDtLauncher.Tests;

public class PreparedUpdateTests
{
    [Fact]
    public async Task Prepare_DownloadsToStaging_WithoutChangingLiveInstall()
    {
        using var temp = new TempDirectory();
        var original = Encoding.UTF8.GetBytes("old");
        var updated = Encoding.UTF8.GetBytes("new-version");
        var installFile = Path.Combine(temp.InstallDir, "app.bin");
        Directory.CreateDirectory(temp.InstallDir);
        await File.WriteAllBytesAsync(installFile, original);
        await JsonFiles.WriteAsync(temp.Config.InstalledManifestPath, Manifest("0.9.0", original));

        using var http = CreateHttpClient(Manifest("1.0.0", updated), updated);
        using var engine = new LauncherEngine(temp.Config, null, null, echoToConsole: false, httpClient: http);
        RuntimeTestSupport.Stopped(temp.Config);
        using var prepared = await engine.PrepareAsync();

        Assert.True(prepared.HasLiveChanges);
        Assert.Equal(original, await File.ReadAllBytesAsync(installFile));
        Assert.True(File.Exists(Path.Combine(temp.Config.StagingDir, "app.bin")));
        Assert.False(File.Exists(temp.Config.InstallStatePath));
    }

    [Fact]
    public async Task CancelAfterCommitPreservesInstallAndReportsNoLaunchSuccess()
    {
        using var temp = new TempDirectory();
        using var cancellation = new CancellationTokenSource();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var payload = Encoding.UTF8.GetBytes("new-version");
        var original = Encoding.UTF8.GetBytes("old");
        using var http = CreateHttpClient(Manifest("1.0.0", payload), payload);
        Directory.CreateDirectory(temp.InstallDir);
        await File.WriteAllBytesAsync(Path.Combine(temp.InstallDir, "app.bin"), original);
        await JsonFiles.WriteAsync(temp.Config.InstalledManifestPath, Manifest("0.9.0", original));
        RuntimeTestSupport.Stopped(temp.Config);
        temp.Config.LaunchAfterUpdate = true;
        temp.Config.MaxBackupCount = 0;
        LauncherEngine? current = null;
        using var engine = new LauncherEngine(temp.Config, progress =>
        {
            if (progress.Stage == "Backup" && current!.InstallationCommitted) cancellation.Cancel();
        }, null, echoToConsole: false, httpClient: http);
        current = engine;
        var launchObserved = false;
        engine.SupervisorStarted = supervisor =>
        {
            launchObserved = true;
            supervisor.Dispose();
        };

        await engine.RunAsync(cancellation.Token);

        Assert.True(engine.InstallationCommitted);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.False(launchObserved);
        Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(temp.InstallDir, "app.bin")));
        Assert.Equal(130, Program.WritePortableRunResult(output, error, temp.Config.LaunchAfterUpdate, launchObserved,
            cancellation.IsCancellationRequested, "launcher.log"));
        Assert.Empty(output.ToString());
        Assert.StartsWith("CANCELLED ", error.ToString());
    }

    [Fact]
    public void MissedObservationIsAWarningWhileEarlyExitRemainsAFailure()
    {
        var attempt = Guid.NewGuid().ToString("N");
        var early = new RuntimeFamilyResult(12, 0, 1, "fixture");
        var warning = RuntimeLauncher.ValidateCompletedLaunch(early with { ExitObservationLate = true }, attempt, "attempt.log");
        Assert.NotNull(warning);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, Program.WritePortableRunResult(output, error, launchRequested: true, launchObserved: true,
            userCancelled: false, "launcher.log", warning));
        Assert.Empty(output.ToString());
        var line = Assert.Single(error.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith("WARN ", line);
        Assert.Contains($"attempt={attempt} log=attempt.log", line);
        var failed = Assert.Throws<RuntimeLaunchFailedException>(() =>
            RuntimeLauncher.ValidateCompletedLaunch(early, attempt, "attempt.log"));
        Assert.StartsWith("FAIL ", failed.FormatResult());
    }

    [Fact]
    public async Task Commit_AppliesPreviouslyPreparedFilesAndState()
    {
        using var temp = new TempDirectory();
        var original = Encoding.UTF8.GetBytes("old");
        var updated = Encoding.UTF8.GetBytes("new-version");
        var installFile = Path.Combine(temp.InstallDir, "app.bin");
        Directory.CreateDirectory(temp.InstallDir);
        await File.WriteAllBytesAsync(installFile, original);
        await JsonFiles.WriteAsync(temp.Config.InstalledManifestPath, Manifest("0.9.0", original));

        using var http = CreateHttpClient(Manifest("1.0.0", updated), updated);
        using var engine = new LauncherEngine(temp.Config, null, null, echoToConsole: false, httpClient: http);
        RuntimeTestSupport.Stopped(temp.Config);
        using var prepared = await engine.PrepareAsync();
        var backupRoot = await engine.CommitPreparedAsync(prepared);

        Assert.NotNull(backupRoot);
        Assert.Equal(updated, await File.ReadAllBytesAsync(installFile));
        var state = await JsonFiles.ReadAsync<InstallState>(temp.Config.InstallStatePath);
        Assert.Equal("1.0.0", state.Version);
    }

    private static HttpClient CreateHttpClient(LauncherManifest manifest, byte[] payload)
    {
        var manifestJson = JsonSerializer.Serialize(manifest, JsonFiles.Options);
        return new HttpClient(new StubHandler(request =>
        {
            var content = request.RequestUri!.AbsolutePath.EndsWith("manifest.json", StringComparison.Ordinal)
                ? new StringContent(manifestJson, Encoding.UTF8, "application/json")
                : new ByteArrayContent(payload);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }));
    }

    private static LauncherManifest Manifest(string version, byte[] payload) => new()
    {
        AppId = "test-app",
        Version = version,
        Platform = "test-platform",
        EntryPoint = "app.bin",
        BaseUrl = "https://updates.example.com/files/",
        Files =
        {
            new ManifestFile
            {
                Path = "app.bin",
                Sha256 = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant(),
                Size = payload.Length,
                Url = "app.bin"
            }
        }
    };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responseFactory(request));
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "uedt-prepared-update-tests",
                Guid.NewGuid().ToString("N"));
            InstallDir = System.IO.Path.Combine(Path, "app");
            var stateDir = System.IO.Path.Combine(Path, "state");
            Config = new LauncherConfig
            {
                ManifestUrl = "https://updates.example.com/manifest.json",
                ProjectId = "test-project",
                TargetPlatform = "test-platform",
                InstallDir = InstallDir,
                StagingDir = System.IO.Path.Combine(stateDir, "staging"),
                BackupDir = System.IO.Path.Combine(stateDir, "backups"),
                InstalledManifestPath = System.IO.Path.Combine(stateDir, "installed-manifest.json"),
                InstallStatePath = System.IO.Path.Combine(stateDir, "install-state.json"),
                AppPidPath = System.IO.Path.Combine(stateDir, "app.pid"),
                LaunchAfterUpdate = false,
                MaxRetryCount = 1
            };
        }

        public string Path { get; }
        public string InstallDir { get; }
        public LauncherConfig Config { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
        }
    }
}
