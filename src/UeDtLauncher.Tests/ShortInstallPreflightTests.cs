using System.Net;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text.Json;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class ShortInstallPreflightTests
{
    [Theory]
    [InlineData(259)]
    [InlineData(260)]
    [InlineData(261)]
    public async Task SignedManifestReportsLongPathsBeforeRequestingPayload(int length)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("uedt-r14-4-");
        try
        {
            var configPath = Path.Combine(root.FullName, "settings", "launcher.json");
            var config = new LauncherConfig
            {
                ProjectId = "demo", TargetPlatform = "windows-x64",
                InstallDir = Path.Combine(root.FullName, "사용자-" + new string('길', 44)),
                StateRootDir = Path.Combine(root.FullName, "state"),
                ManifestUrl = "https://updates.example.com/manifest",
                ManifestSignatureUrl = "https://updates.example.com/signature",
                ManifestPublicKeyPath = Path.Combine(root.FullName, "public.pem"),
                RequireSignedManifests = true, LaunchAfterUpdate = false
            };
            LauncherPaths.ResolveInPlace(config, configPath);
            using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(config.ManifestPublicKeyPath, signer.ExportSubjectPublicKeyInfoPem());
            var entry = new string('d', length - config.InstallDir.Length - 30) + "/" + new string('f', 24) + ".bin";
            Assert.Equal(length, SafePath.ResolveInside(config.InstallDir, entry).Length);
            var payload = "data"u8.ToArray();
            var manifest = new LauncherManifest
            {
                AppId = "demo", Version = "1.0.0", Platform = config.TargetPlatform, EntryPoint = entry,
                BaseUrl = "https://updates.example.com/",
                Files = [new() { Path = entry, Url = "file", Size = payload.Length, Sha256 = Convert.ToHexString(SHA256.HashData(payload)) }]
            };
            var json = JsonSerializer.Serialize(manifest, JsonFiles.Options);
            var signature = ManifestSignatureVerifier.Sign(json, signer.ExportPkcs8PrivateKeyPem());
            using var transport = new ManifestTransport(json, signature, payload);
            using var http = new HttpClient(transport);
            using var engine = new LauncherEngine(config, null, null, echoToConsole: false, httpClient: http);
            if (length == 259)
            {
                using var prepared = await engine.PrepareAsync();
                Assert.True(prepared.HasLiveChanges);
                Assert.Equal(1, transport.PayloadRequests);
                return;
            }
            var error = await Assert.ThrowsAsync<InstallPathLengthException>(() => engine.PrepareAsync());
            Assert.Equal(0, transport.PayloadRequests);
            Assert.Contains($"{length}자", error.Cause);
            // Reflection also lets the exact test run against 1.2.3. The engine used to
            // discard the signed manifest when it failed, leaving no safe UI continuation.
            var verified = typeof(InstallPathLengthException).GetProperty("VerifiedManifest",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.Equal(json, Assert.IsType<ManifestDocument>(verified?.GetValue(error)).Json);
        }
        finally { root.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LongFileNameInstallsWithOrWithoutCacheAndChecksLatestWithoutDownloading(bool useCache)
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("uedt-short-scratch-");
        var entry = new string('a', 210) + ".bin";
        var folder = Guid.NewGuid().ToString("N")[..7];
        // The CI authority fixture deliberately places TEMP in a deep directory.
        var app = new[] { Path.GetTempPath(),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) }
            .Where(Path.IsPathFullyQualified).Select(parent => Path.Combine(parent, folder))
            .First(candidate => Path.Combine(candidate, entry).Length <= 259);
        var ownsApp = false;
        try
        {
            ownsApp = CreateDirectory(app, IntPtr.Zero);
            Assert.True(ownsApp, $"Could not reserve a short test directory ({Marshal.GetLastPInvokeError()}).");
            var config = new LauncherConfig
            {
                ProjectId = "demo", TargetPlatform = "windows-x64", InstallDir = app,
                StateRootDir = Path.Combine(root.FullName, "state"),
                ManifestUrl = "https://updates.example.com/manifest", ManifestSignatureUrl = "https://updates.example.com/signature",
                ManifestPublicKeyPath = Path.Combine(root.FullName, "public.pem"), RequireSignedManifests = true, LaunchAfterUpdate = false,
                SelectedRelease = new("demo", "prod", "stable", "windows-x64", "1.0.0")
            };
            config.Performance.ResumeCacheBytes = useCache ? 1024 : 0;
            LauncherPaths.ResolveInPlace(config, Path.Combine(root.FullName, "launcher.json"));
            using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(config.ManifestPublicKeyPath, signer.ExportSubjectPublicKeyInfoPem());
            Assert.InRange(Path.Combine(config.InstallDir, entry).Length, 214, 259);
            var payload = "scratch fixture"u8.ToArray();
            var file = new ManifestFile { Path = entry, Url = "file", Size = payload.Length,
                Sha256 = Convert.ToHexString(SHA256.HashData(payload)) };
            var manifest = new LauncherManifest { AppId = "demo", Version = "1.0.0", Platform = config.TargetPlatform,
                EntryPoint = entry, BaseUrl = "https://updates.example.com/", Files = [file] };
            var json = JsonSerializer.Serialize(manifest, JsonFiles.Options);
            if (useCache)
            {
                var seed = Path.Combine(root.FullName, "seed.bin");
                await File.WriteAllBytesAsync(seed, payload);
                await ResumeCache.Open(config, new(manifest, json, true))!.StoreAsync(file, seed, CancellationToken.None);
            }
            using var transport = new ManifestTransport(json, ManifestSignatureVerifier.Sign(json, signer.ExportPkcs8PrivateKeyPem()), payload);
            using var http = new HttpClient(transport);
            using var engine = new LauncherEngine(config, null, null, echoToConsole: false, httpClient: http);
            await engine.RunAsync();
            Assert.Equal(payload, await File.ReadAllBytesAsync(Path.Combine(app, entry)));
            Assert.Equal(useCache ? 0 : 1, transport.PayloadRequests);
            await engine.RunAsync();
            Assert.Equal(useCache ? 0 : 1, transport.PayloadRequests);
        }
        finally
        {
            if (ownsApp) Directory.Delete(app, recursive: true);
            root.Delete(recursive: true);
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateDirectory(string path, IntPtr security);

    private sealed class ManifestTransport(string manifest, string signature, byte[] payload) : HttpMessageHandler
    {
        internal int PayloadRequests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var route = request.RequestUri!.AbsolutePath;
            if (route == "/file") PayloadRequests++;
            HttpContent content = route switch
            {
                "/manifest" => new StringContent(manifest),
                "/signature" => new StringContent(signature),
                "/file" => new ByteArrayContent(payload),
                _ => throw new InvalidOperationException(route)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
