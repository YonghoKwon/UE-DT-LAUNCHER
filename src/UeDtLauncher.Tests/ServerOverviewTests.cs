using System.Security.Cryptography;
using System.Text.Json;
using UeDtLauncher.Distribution;
using UeDtLauncher.Distribution.Authority;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class ServerOverviewTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("server-overview-").FullName;
    private readonly DistributionSettings settings;
    private readonly IntakeStore store;
    private readonly string configPath;

    public ServerOverviewTests()
    {
        var config = Directory.CreateDirectory(Path.Combine(root, "config")).FullName;
        var keys = Directory.CreateDirectory(Path.Combine(root, "keys")).FullName;
        configPath = Path.Combine(config, "server.json");
        settings = new()
        {
            Root = Path.Combine(root, "store"), SigningKeyPath = Path.Combine(keys, "signing.pem"),
            PolicyPath = Path.Combine(config, "access-policy.json"), SigningKeyId = "test-key",
            AuthenticationMode = "request-signature-v1", HttpUploads = new() { Enabled = true },
            ReleaseRetention = new(1, 7, new Dictionary<string, ReleaseRetentionOverride> { ["other"] = new(0) })
        };
        Directory.CreateDirectory(settings.Root);
        store = new(settings);
    }

    [Fact]
    public async Task OverviewMatchesExistingReportsAndDoesNotExposeSecretsOrWriteState()
    {
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var privateKey = signing.ExportPkcs8PrivateKeyPem();
        var publicKey = signing.ExportSubjectPublicKeyInfoPem();
        await File.WriteAllTextAsync(settings.SigningKeyPath, privateKey);
        await File.WriteAllTextAsync(Path.Combine(root, "keys", "release-public.pem"), publicKey);
        await JsonFiles.WriteAsync(configPath, settings);
        await JsonFiles.WriteAsync(settings.PolicyPath, new
        {
            clients = new[] { new
            {
                id = "pc-a", addresses = new[] { "192.0.2.10" },
                grants = new[] { new { projectId = "main", environment = "prod", channel = "stable" },
                    new { projectId = "ue-dt-launcher", environment = "prod", channel = "stable" } },
                uploadGrants = new[] { "upload:main:prod:stable" }
            } }
        });
        AddKey("pc-a", "valid-key");
        AddKey("pc-a", "expired-key", DateTimeOffset.UtcNow.AddDays(-1));
        AddKey("pc-b", "revoked-key");
        store.Credentials.RevokeDeviceKey("revoked-key");
        var bearer = new DistributionTokens(store).Issue("pc-b");
        var first = Publish("main", "prod", "stable", "windows-x64", "1.0", "first");
        var second = Publish("main", "prod", "stable", "windows-x64", "2.0", "second");
        Publish("main", "dev", "beta", "linux-x64", "1.0", "third");
        Publish("other", "prod", "stable", "linux-x64", "3.0", "fourth");
        var promoted = new ReleasePromotions(store).Promote(first, 0, "private promotion note");
        store.Save(new("failed-job", Path.Combine(store.Root, "incoming", "failed-job"), "failed", null, "private job error"));
        store.Save(new("pending-job", Path.Combine(store.Root, "incoming", "pending-job"), "pending", null, null));

        var before = Snapshot();
        var report = await ServerOverview.ReadAsync(settings, null);
        var diskReport = await ServerOverview.ReadAsync(settings, "disk");
        var json = JsonSerializer.Serialize(report, JsonFiles.Options);
        var diskJson = JsonSerializer.Serialize(diskReport, JsonFiles.Options);
        using var text = new StringWriter();
        ServerOverview.WriteText(text, report);
        ServerOverview.WriteText(text, diskReport);
        foreach (var secret in new[] { privateKey.Split('\n')[1].Trim(), publicKey.Split('\n')[1].Trim(),
                     bearer, Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(bearer))),
                     "private promotion note", "private job error", settings.SigningKeyPath })
        {
            Assert.DoesNotContain(secret, json);
            Assert.DoesNotContain(secret, diskJson);
            Assert.DoesNotContain(secret, text.ToString());
        }
        Assert.Equal(before, Snapshot());

        using var document = JsonDocument.Parse(json);
        var sections = document.RootElement;
        Assert.Equal(ServerOverview.Sections.Skip(1), sections.EnumerateObject().Select(value => value.Name));
        using var diskDocument = JsonDocument.Parse(diskJson);
        var disk = diskDocument.RootElement.GetProperty("disk").GetProperty("data");
        var usage = StorageMaintenance.Usage(settings);
        Assert.Equal(JsonSerializer.Serialize(usage.Projects, JsonFiles.Options),
            JsonSerializer.Serialize(disk.GetProperty("projects"), JsonFiles.Options));
        Assert.Equal(usage.Capacity.LargestZipBytes, disk.GetProperty("capacity").GetProperty("largestZipBytes").GetInt64());
        var projects = sections.GetProperty("projects").GetProperty("data");
        var project = projects.EnumerateArray().Single(row => row.GetProperty("projectId").GetString() == "main");
        var track = project.GetProperty("tracks").EnumerateArray().Single(row => row.GetProperty("track").GetString() == promoted.Track);
        var policy = RetentionPolicy.Show(configPath).Projects.Single(row => row.ProjectId == "main");
        Assert.Equal(policy.Effective.MaxReleasesPerTrack, project.GetProperty("maxReleasesPerTrack").GetInt32());
        Assert.Equal(policy.Tracks.Single(row => row.Track == promoted.Track).Published, track.GetProperty("published").GetInt32());
        Assert.Equal(promoted.RecommendedRelease, track.GetProperty("recommendedRelease").GetString());
        Assert.Equal(first.Version, track.GetProperty("recommendedVersion").GetString());
        Assert.Equal(IntakeJobs.Read(store.Authority.ReadSnapshot()).Jobs.Single(job => job.Id == "second").PublishedAt,
            track.GetProperty("latestPublishedAtUtc").GetDateTimeOffset());
        Assert.NotEqual(second.Version, track.GetProperty("recommendedVersion").GetString());
        Assert.Contains("상한 초과 1트랙", report["projects"].Summary);
        var keys = sections.GetProperty("keys").GetProperty("data");
        Assert.Equal(Convert.ToHexString(SHA256.HashData(signing.ExportSubjectPublicKeyInfo())).ToLowerInvariant(),
            keys.GetProperty("publicKeySha256").GetString());
        Assert.True(keys.GetProperty("signingKeyVerified").GetBoolean());
        Assert.Single(keys.GetProperty("trustedKeys").EnumerateArray());
        foreach (var count in new[] { "validDeviceKeys", "revokedDeviceKeys", "expiredDeviceKeys", "tokens" })
            Assert.Equal(1, keys.GetProperty(count).GetInt32());
        var client = sections.GetProperty("clients").GetProperty("data").EnumerateArray().First();
        var listed = (await ClientEnrollment.ListClientsAsync(settings)).First(row => row.ClientId == "pc-a");
        Assert.Equal(listed.Addresses, client.GetProperty("addresses").EnumerateArray().Select(row => row.GetString()!));
        Assert.Equal(listed.Grants.Count, client.GetProperty("grants").GetArrayLength());
        Assert.True(client.GetProperty("hasLauncherTrack").GetBoolean());
        Assert.True(client.GetProperty("hasUploadPermission").GetBoolean());
        Assert.Equal(JsonValueKind.Null, client.GetProperty("lastAccessAtUtc").ValueKind);
        var releases = sections.GetProperty("releases").GetProperty("data");
        Assert.Equal(4, releases.GetProperty("published").GetInt32());
        Assert.Equal(1, releases.GetProperty("failed").GetInt32());
        Assert.Equal(1, releases.GetProperty("waiting").GetInt32());
    }

    [Fact]
    public async Task SelectedSectionAndMenuUseTheSameReadOnlyReport()
    {
        using var input = new StringReader("18\n5\n0\n");
        using var output = new StringWriter();
        await new OperationsConsole(settings, configPath, input, output, true).RunAsync();
        var report = await ServerOverview.ReadAsync(settings, "releases");
        Assert.Equal("releases", Assert.Single(report).Key);
        Assert.Contains(report["releases"].Summary, output.ToString());
        Assert.Contains("[접수·게시]", output.ToString());
        Assert.DoesNotContain("[등록 PC]", output.ToString());
    }

    [Fact]
    public async Task PendingPolicyChangeShowsWarningWithoutReadingOrChangingPolicy()
    {
        var journal = Path.Combine(store.Root, ".client-policy-change.json");
        await File.WriteAllTextAsync(journal, "fixture-private-journal");
        var before = Snapshot();
        var report = await ServerOverview.ReadAsync(settings, "clients");
        Assert.Equal("주의", report["clients"].Verdict);
        Assert.Contains("정책 변경 중", report["clients"].Summary);
        Assert.Equal(before, Snapshot());
    }

    [Fact]
    public async Task MismatchedPublicFileIsNotListedAsTrusted()
    {
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = signing.ExportPkcs8PrivateKeyPem();
        await File.WriteAllTextAsync(settings.SigningKeyPath, pem);
        await File.WriteAllTextAsync(Path.Combine(root, "keys", "release-public.pem"), other.ExportSubjectPublicKeyInfoPem());
        var report = await ServerOverview.ReadAsync(settings, "keys");
        var result = report["keys"];
        var data = JsonSerializer.SerializeToElement(result.Data, JsonFiles.Options);
        Assert.Equal("주의", result.Verdict);
        Assert.False(data.GetProperty("signingKeyVerified").GetBoolean());
        Assert.Equal(0, data.GetProperty("trustedKeys").GetArrayLength());
        Assert.NotNull(data.GetProperty("publicKeySha256").GetString());
        Assert.DoesNotContain(pem.Split('\n')[1].Trim(), data.ToString());
    }

    [Fact]
    public async Task MultipleSigningPemBlocksUseTheSameRejectionAsPublishing()
    {
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicPem = signing.ExportSubjectPublicKeyInfoPem();
        var ambiguous = signing.ExportPkcs8PrivateKeyPem() + "\n" + publicPem;
        await File.WriteAllTextAsync(settings.SigningKeyPath, ambiguous);
        await File.WriteAllTextAsync(Path.Combine(root, "keys", "release-public.pem"), publicPem);
        Assert.Throws<ArgumentException>(() => ManifestSignatureVerifier.Sign("fixture", ambiguous));

        var result = (await ServerOverview.ReadAsync(settings, "keys"))["keys"];
        var data = JsonSerializer.SerializeToElement(result.Data, JsonFiles.Options);
        Assert.False(data.GetProperty("signingKeyVerified").GetBoolean());
        Assert.Equal(0, data.GetProperty("trustedKeys").GetArrayLength());
        Assert.Equal("주의", result.Verdict);
    }

    [Fact]
    public async Task AuditLimitOmitsUnverifiedCredentialsAndStillReportsCurrentJobCounts()
    {
        AddKey("pc-a", "old-key");
        store.Save(new("pending-job", Path.Combine(store.Root, "incoming", "pending-job"), "pending", null, null));
        var before = Snapshot();
        var report = await ServerOverview.ReadAsync(settings, null, auditGenerationLimit: 1);
        Assert.Equal("주의", report["clients"].Verdict);
        Assert.Contains("감사 기록 한도", report["clients"].Summary);
        var releases = JsonSerializer.SerializeToElement(report["releases"].Data, JsonFiles.Options);
        var keys = JsonSerializer.SerializeToElement(report["keys"].Data, JsonFiles.Options);
        Assert.Equal(1, releases.GetProperty("waiting").GetInt32());
        Assert.Equal(JsonValueKind.Null, keys.GetProperty("validDeviceKeys").ValueKind);
        Assert.Equal(before, Snapshot());
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => ServerOverview.ReadAsync(settings, "keys", cancel.Token));
    }

    [Fact]
    public async Task SectionsWithoutUsableHistoryDoNotReadAuditBatches()
    {
        AddKey("pc-a", "old-key");
        Publish("main", "prod", "stable", "windows-x64", "1.0", "published-a");
        store.Save(new("pending-a", Path.Combine(store.Root, "incoming", "pending-a"), "pending", null, null));
        store.Save(new("pending-b", Path.Combine(store.Root, "incoming", "pending-b"), "pending", null, null));
        var snapshot = store.Authority.ReadSnapshot();
        var unreadable = store.Authority.DataPath(AuthorityDocuments.RelativeFile(
            AuthorityLayout.Default.EventsDirectory, snapshot.Generation - 1));
        File.Delete(unreadable);
        foreach (var section in new[] { "keys", "clients", "disk", "projects" })
            Assert.Equal(section, Assert.Single(await ServerOverview.ReadAsync(settings, section, auditGenerationLimit: 2)).Key);
        await Assert.ThrowsAsync<AuthorityStoreException>(() =>
            ServerOverview.ReadAsync(settings, "releases", auditGenerationLimit: 2));
    }

    [Fact]
    public void WindowsOverviewDirectoryPermitsConcurrentRename()
    {
        if (!OperatingSystem.IsWindows()) return;
        var source = Directory.CreateDirectory(Path.Combine(root, "publication-staging")).FullName;
        File.WriteAllText(Path.Combine(source, "fixture.txt"), "payload");
        var published = Path.Combine(root, "publication-final");
        using var handle = MaintenanceStorage.OpenUsageDirectory(source, allowMove: true);
        Assert.NotNull(handle);
        using var parent = MaintenanceStorage.OpenUsageDirectory(root, allowMove: true);
        Assert.NotNull(parent);
        using var unrelated = MaintenanceStorage.OpenUsageDirectory(store.Root, allowMove: true);
        Assert.NotNull(unrelated);
        Assert.True(MaintenanceStorage.WindowsParentMatches(handle, parent));
        Assert.False(MaintenanceStorage.WindowsParentMatches(handle, unrelated));
        using var entries = Directory.EnumerateFileSystemEntries(source).GetEnumerator();
        Assert.True(entries.MoveNext());
        Directory.Move(source, published);
        Assert.True(File.Exists(Path.Combine(published, "fixture.txt")));
    }

    [Fact]
    public async Task EnrollmentProfileReportsMissingPublicKeyAndCanRetryAfterRestore()
    {
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await File.WriteAllTextAsync(settings.SigningKeyPath, signing.ExportPkcs8PrivateKeyPem());
        var publicPath = Path.Combine(root, "keys", "release-public.pem");
        var outputPath = Path.Combine(root, "company-enrollment.json");
        using var output = new StringWriter();
        var args = new[] { "--project-id", "demo", "--output", outputPath };

        var error = await Assert.ThrowsAsync<EnrollmentInputException>(
            () => EnrollmentProfileExport.RunAsync(settings, configPath, args, output));
        Assert.Collection(error.Issues,
            message => Assert.Equal("등록용 서명 공개키 파일이 없습니다 · " + publicPath, message),
            message => Assert.Contains("공개키를 승인본에서 복원", message));
        Assert.False(File.Exists(outputPath));
        Assert.Empty(output.ToString());

        await File.WriteAllTextAsync(publicPath, signing.ExportSubjectPublicKeyInfoPem());
        await EnrollmentProfileExport.RunAsync(settings, configPath, args, output);
        using var profile = JsonDocument.Parse(await File.ReadAllTextAsync(outputPath));
        Assert.Equal("demo", profile.RootElement.GetProperty("projectId").GetString());
        Assert.Contains("등록 프로필 저장", output.ToString());
    }

    [Fact]
    public async Task ExportIsUtf8AndRefusesExistingAndProtectedFiles()
    {
        var destination = Path.Combine(root, "status.txt");
        using var output = new StringWriter();
        using var error = new StringWriter();
        Task<int> Run(string file) => ServerOverview.RunAsync(settings, configPath,
            ["--section", "releases", "--output", file], output, error, false);
        Assert.Equal(0, await Run(destination));
        Assert.StartsWith("[접수·게시]", await File.ReadAllTextAsync(destination));
        var bytes = await File.ReadAllBytesAsync(destination);
        Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf }));
        await Assert.ThrowsAsync<ReleaseMaintenanceException>(() => Run(destination));
        var protectedPath = Path.Combine(store.Root, "should-not-exist.txt");
        await Assert.ThrowsAsync<ReleaseMaintenanceException>(() => Run(protectedPath));
        Assert.False(File.Exists(protectedPath));
        if (OperatingSystem.IsLinux())
        {
            var alias = Directory.CreateSymbolicLink(Path.Combine(root, "server-link"), store.Root);
            await Assert.ThrowsAsync<IOException>(() => Run(Path.Combine(alias.FullName, "should-not-exist.txt")));
            Assert.False(File.Exists(protectedPath));
        }
        Assert.Equal(bytes, await File.ReadAllBytesAsync(destination));
        Assert.Empty(Directory.EnumerateFiles(root, ".overview-*"));
    }

    [Fact]
    public async Task ExportCannotCreateAFileAtTheConfiguredKeyDirectory()
    {
        var reserved = Path.Combine(root, "future-keys");
        settings.SigningKeyPath = Path.Combine(reserved, "signing.pem");
        using var output = new StringWriter();
        using var error = new StringWriter();
        var failure = await Assert.ThrowsAsync<ReleaseMaintenanceException>(() => ServerOverview.RunAsync(settings, configPath,
            ["--section", "releases", "--output", reserved], output, error, false));
        Assert.Equal("overview-output-path", failure.Code);
        if (OperatingSystem.IsWindows())
        {
            await Assert.ThrowsAsync<ReleaseMaintenanceException>(() => ServerOverview.RunAsync(settings, configPath,
                ["--section", "releases", "--output", reserved + "."], output, error, false));
        }
        Assert.False(Path.Exists(reserved));
        Assert.Empty(Directory.EnumerateFiles(root, ".overview-*"));

        var allowed = Path.Combine(root, "future-keys-report.txt");
        Assert.Equal(0, await ServerOverview.RunAsync(settings, configPath,
            ["--section", "releases", "--output", allowed], output, error, false));
        Assert.True(File.Exists(allowed));
    }

    private ReleaseSelection Publish(string project, string environment, string channel, string platform, string version, string job)
    {
        var metadata = new ReleaseSidecar { ProjectId = project, Environment = environment, Channel = channel,
            Platform = platform, Version = version, EntryPoint = platform == "windows-x64" ? "game.exe" : "game" };
        FileAuthorityFixtures.SeedRelease(store, metadata, job);
        File.WriteAllText(Path.Combine(store.Root, "releases", metadata.ReleaseId, "sample"), job);
        return new(project, environment, channel, platform, version);
    }

    private void AddKey(string client, string id, DateTimeOffset? expiry = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        store.Credentials.AddDeviceKey(client, new(1, id, key.ExportSubjectPublicKeyInfoPem()),
            CredentialLifecycle.Expiry(expiry));
    }

    private string[] Snapshot() => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(path => $"{path}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}").ToArray();

    public void Dispose() => Directory.Delete(root, true);
}
