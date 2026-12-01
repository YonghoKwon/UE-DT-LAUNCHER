using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using SkiaSharp;
using UeDtLauncher.Distribution;
using UeDtLauncher.Distribution.Authority;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed partial class CatalogAuthorityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProjectInfoAndArchiveCanBePublishedInEitherOrder(bool archiveFirst)
    {
        using var fixture = new CatalogFixture();
        await fixture.Publish("1.0.0");
        await fixture.Publish("2.0.0");
        if (archiveFirst)
        {
            await Archive();
            Assert.Equal(2, fixture.Authority.ReadSnapshot().Head.Schema);
        }
        var result = fixture.Intake.Catalog.ChangeProject("demo", 0, "set", new("Changed name"), []);
        Assert.Equal(1, result.Revision);
        Assert.Equal(3, fixture.Authority.ReadSnapshot().Head.Schema);
        if (!archiveFirst) await Archive();
        var snapshot = fixture.Authority.ReadSnapshot();
        Assert.Equal(3, snapshot.Head.Schema);
        Assert.Equal("Changed name", fixture.Intake.Catalog.InspectProject("demo", snapshot).Current.DisplayName);
        Assert.Single(fixture.Intake.Catalog.Retired(snapshot));
        Assert.Equal("2.0.0", Assert.Single(fixture.Intake.Catalog.Snapshot(snapshot).Releases).Metadata.Version);
        Assert.Single(fixture.Audit("project-info-set"));
        Assert.Single(fixture.Audit("release-archived"));

        async Task Archive()
        {
            var plan = await ReleaseRetention.PlanAsync(fixture.Intake.Settings, "delete", Selection("1.0.0"));
            Assert.Single(plan.Candidates);
            await ReleaseRetention.ApplyAsync(fixture.Intake.Settings, "delete", plan, confirm: true);
        }
    }

    [Fact]
    public async Task ProjectInfoConfirmationNoOpUnsetAndRollbackRetainOnePriorState()
    {
        using var fixture = new CatalogFixture();
        await fixture.Publish("1.0.0");
        var hero = TestImage(fixture, "hero.png", 20, 20);
        Assert.Equal(1, await Command("wrong", "set", "--display-name", "New", "--hero", hero));
        Assert.Equal(1, fixture.Authority.ReadSnapshot().Head.Schema);
        Assert.Equal(0, await Command("demo", "set", "--display-name", "New", "--hero", hero));
        var original = Get();
        Assert.Equal("New", original.Current.DisplayName);
        Assert.Equal(20, original.Current.Hero!.Width);
        Assert.Equal(new ProjectInfo(), original.Previous);
        var generation = fixture.Authority.ReadSnapshot().Generation;
        Assert.Equal(0, await Command("", "set", "--display-name", "New", "--hero", hero));
        Assert.Equal(generation, fixture.Authority.ReadSnapshot().Generation);
        Assert.Equal(0, await Command("demo", "unset", "--field", "hero"));
        Assert.Null(Get().Current.Hero);
        Assert.Equal("New", Get().Current.DisplayName);
        Assert.Equal(original.Current, Get().Previous);
        Assert.Equal(0, await Command("demo", "rollback"));
        Assert.Equal(original.Current, Get().Current);
        Assert.Null(Get().Previous!.Hero);
        Assert.Throws<InvalidOperationException>(() => fixture.Intake.Catalog.ChangeProject("demo", 1, "set", new("stale"), []));
        Assert.Single(fixture.Audit("project-info-set"));
        Assert.Single(fixture.Audit("project-info-unset"));
        Assert.Single(fixture.Audit("project-info-rollback"));

        ProjectInfoHistory Get() => fixture.Intake.Catalog.InspectProject("demo", fixture.Authority.ReadSnapshot());
        Task<int> Command(string answer, string verb, params string[] args) => ProjectInfoCommand.RunAsync(fixture.Intake.Settings,
            [verb, "--project", "demo", .. args], new StringReader(answer), TextWriter.Null, interactive: true);
    }

    [Fact]
    public async Task ProjectImageValidationRejectsOversizeAndMalformedFiles()
    {
        using var fixture = new CatalogFixture();
        var wide = TestImage(fixture, "wide.png", 4097, 1);
        Assert.Throws<InvalidDataException>(() => ProjectImageInput.Read(wide));
        var path = TestImage(fixture, "small.png", 20, 20);
        var bytes = await File.ReadAllBytesAsync(path);
        await File.WriteAllBytesAsync(path, bytes[..16].Concat(bytes[^12..]).ToArray());
        Assert.Throws<InvalidDataException>(() => ProjectImageInput.Read(path));
        await File.WriteAllBytesAsync(path, "not an image"u8.ToArray());
        Assert.Throws<InvalidDataException>(() => ProjectImageInput.Read(path));
        await File.WriteAllBytesAsync(path, new byte[ProjectImage.MaxBytes + 1]);
        Assert.Throws<InvalidDataException>(() => ProjectImageInput.Read(path));
        var jpeg = TestImage(fixture, "sample.jpg", 21, 20);
        Assert.Equal(".jpg", ProjectImageInput.Read(jpeg).Image.Extension);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedProjectInfoCommitsMetadataAndAuditTogether(bool afterHead)
    {
        using var fixture = new CatalogFixture();
        await fixture.Publish("1.0.0");
        var input = ProjectImageInput.Read(TestImage(fixture, "hero.png", 20, 20));
        AuthorityDisk.Boundary.Value = point =>
        {
            if (point == (afterHead ? AuthorityBoundary.HeadRename : AuthorityBoundary.BeforeHeadRename))
                throw new IOException("synthetic HEAD interruption");
        };
        try
        {
            Assert.ThrowsAny<IOException>(() => fixture.Intake.Catalog.ChangeProject("demo", 0, "set",
                new("updated", input.Image), [input]));
        }
        finally { AuthorityDisk.Boundary.Value = null; }
        var reopened = new IntakeStore(fixture.Intake.Settings);
        var snapshot = reopened.Authority.ReadSnapshot();
        Assert.Equal(afterHead ? 3 : 1, snapshot.Head.Schema);
        Assert.Equal(afterHead ? input.Image : null, reopened.Catalog.InspectProject("demo", snapshot).Current.Hero);
        Assert.Equal(afterHead ? 1 : 0, fixture.Audit("project-info-set").Length);
    }

    [Fact]
    public async Task ProjectInfoBackupCoversBothImagesAndRejectsOutdatedActivation()
    {
        using var fixture = new CatalogFixture();
        await fixture.Publish("1.0.0");
        var one = ProjectImageInput.Read(TestImage(fixture, "one.png", 20, 20));
        var two = ProjectImageInput.Read(TestImage(fixture, "two.png", 21, 20));
        var catalog = fixture.Intake.Catalog;
        catalog.ChangeProject("demo", 0, "set", new("First", one.Image), [one]);
        catalog.ChangeProject("demo", 1, "set", new("Second", two.Image), [two]);
        var settings = fixture.Intake.Settings;
        var directory = Path.GetDirectoryName(fixture.Config)!;
        var backup = Path.Combine(directory, "backup");
        var manifest = await DistributionBackup.CreateAsync(settings, backup);
        Assert.Equal(2, manifest.Files.Count(entry => entry.Path.StartsWith("authority/project-assets/", StringComparison.Ordinal)));
        var target = Path.Combine(directory, "target");
        await DistributionBackup.StageAsync(backup, target, settings);
        await DistributionBackup.ActivateAsync(target, settings, true);
        var restored = AuthorityStore.InspectExisting(target);
        Assert.Equal("First", new CatalogAuthority(restored.Store, target).InspectProject("demo", restored).Previous!.DisplayName);

        var stale = Path.Combine(directory, "stale");
        await DistributionBackup.StageAsync(backup, stale, settings);
        catalog.ChangeProject("demo", 2, "unset", new(), []);
        await Assert.ThrowsAsync<InvalidDataException>(() => DistributionBackup.ActivateAsync(stale, settings, true));
        Assert.True(File.Exists(Path.Combine(stale, "restore-staged.json")));
        using var offline = DistributionMaintenanceLease.Acquire(settings.Root, exclusive: true, create: false);
        catalog.PruneProjectAssets(offline);
        Assert.False(File.Exists(fixture.Authority.DataPath(one.Image.StoragePath)));
        Assert.True(File.Exists(fixture.Authority.DataPath(two.Image.StoragePath)));
    }

    [Fact]
    public async Task SignedCatalogRetainsItsWireShapeAndImageRequiresMatchingGrant()
    {
        using var fixture = new CatalogFixture();
        await fixture.Publish("1.0.0");
        new ReleasePromotions(fixture.Intake).Promote(Selection("1.0.0"), 0, "fixture");
        var hero = ProjectImageInput.Read(TestImage(fixture, "hero.png", 20, 20));
        var policy = fixture.Intake.Settings.PolicyPath;
        var allowedPolicy = await File.ReadAllTextAsync(policy);
        const string otherClient = """{"id":"other","addresses":["127.0.0.1/32"],"grants":[{"projectId":"other","environment":"prod","channel":"stable"}]}""";
        await File.WriteAllTextAsync(policy, allowedPolicy[..^2] + "," + otherClient + "]}");
        var tokens = new DistributionTokens(fixture.Intake);
        var allowed = tokens.Issue("fixture");
        var forbidden = tokens.Issue("other");
        await using var server = DistributionHttp.CreateApplication(fixture.Intake);
        await server.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(server.Urls.Single()) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", allowed);
        var before = await GetCatalog();
        fixture.Intake.Catalog.ChangeProject("demo", 0, "set", new("Appearance only", hero.Image), [hero]);
        var after = await GetCatalog();
        Assert.Equal(2, after.SchemaVersion);
        Assert.Equal(before.SelectionPolicy, after.SelectionPolicy);
        Assert.True(after.Sequence > before.Sequence);
        var project = Assert.Single(after.Projects);
        Assert.Equal("Appearance only", project.DisplayName);
        Assert.Equal(Assert.Single(Assert.Single(before.Projects).Releases).ManifestUrl, Assert.Single(project.Releases).ManifestUrl);
        var imagePath = new Uri(project.Hero!.Url).AbsolutePath;
        Assert.Equal(hero.Bytes, await http.GetByteArrayAsync(imagePath));
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", forbidden);
        Assert.Empty((await GetCatalog()).Projects);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync(imagePath)).StatusCode);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", allowed);
        await File.WriteAllBytesAsync(fixture.Authority.DataPath(hero.Image.StoragePath), new byte[hero.Bytes.Length]);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await http.GetAsync(imagePath)).StatusCode);
        await File.WriteAllBytesAsync(fixture.Authority.DataPath(hero.Image.StoragePath), hero.Bytes);
        fixture.Intake.Catalog.ChangeProject("demo", 1, "unset", new(), []);
        Assert.Equal("Demo", Assert.Single((await GetCatalog()).Projects).DisplayName);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(imagePath)).StatusCode);

        async Task<DistributionCatalog> GetCatalog()
        {
            var envelope = await http.GetFromJsonAsync<DistributionEnvelope>("/api/v1/catalog?selectionPolicy=explicit-promotion-v1");
            Assert.NotNull(envelope);
            var payload = Convert.FromBase64String(envelope.Payload);
            var signature = JsonSerializer.Deserialize<DetachedSignatureEnvelope>(envelope.SignatureDocument, JsonFiles.Options)!;
            using var key = ECDsa.Create();
            key.ImportFromPem(File.ReadAllText(fixture.Intake.Settings.SigningKeyPath));
            Assert.True(key.VerifyData(payload, Convert.FromBase64String(signature.Signature), HashAlgorithmName.SHA256));
            return JsonSerializer.Deserialize<DistributionCatalog>(payload, JsonFiles.Options)!;
        }
    }

    private static string TestImage(CatalogFixture fixture, string name, int width, int height)
    {
        var path = Path.Combine(Path.GetDirectoryName(fixture.Config)!, name);
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Orange);
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(name.EndsWith(".jpg", StringComparison.Ordinal) ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png, 90);
        File.WriteAllBytes(path, encoded.ToArray());
        return path;
    }
}
