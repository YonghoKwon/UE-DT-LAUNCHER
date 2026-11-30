using System.Security.Cryptography;
using UeDtLauncher.Distribution;
using UeDtLauncher.Distribution.Authority;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class ReleaseRetentionTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("release-retention-").FullName;
    private readonly IntakeStore store;
    private DistributionSettings Settings => store.Settings;

    public ReleaseRetentionTests() => store = new(new() { Root = root });
    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task ProjectPolicyUsesIndependentLimitsAndArchiveDays()
    {
        foreach (var version in new[] { "1.0.0", "2.0.0", "3.0.0" })
        {
            Seed(version);
            Seed(version, "other");
        }
        Settings.ReleaseRetention = new(2, 7, new Dictionary<string, ReleaseRetentionOverride>
        {
            ["demo"] = new(1, 0),
            ["other"] = new(0)
        });
        var prune = await ReleaseRetention.PlanAsync(Settings, "prune", null);
        Assert.Equal(new[] { Selection("1.0.0").ReleaseId, Selection("2.0.0").ReleaseId }, prune.Candidates.Select(candidate => candidate.ReleaseId));
        Assert.Equal(0, prune.Tracks.Single(track => track.Track.StartsWith("other/")).Planned);
        await ReleaseRetention.ApplyAsync(Settings, "prune", prune, true);
        var archiveOther = await ReleaseRetention.PlanAsync(Settings, "delete", Selection("1.0.0", "other"));
        await ReleaseRetention.ApplyAsync(Settings, "delete", archiveOther, true);
        var purge = await ReleaseRetention.PlanAsync(Settings, "purge", null);
        Assert.Equal(prune.Candidates.Select(candidate => candidate.ReleaseId), purge.Candidates.Select(candidate => candidate.ReleaseId));
        Assert.Equal(7, Settings.ReleaseRetention.Effective("other").ArchiveDays);
        Assert.Equal(new ReleaseRetentionSettings(2, 7), Settings.ReleaseRetention.Effective("unlisted"));
        var legacy = System.Text.Json.JsonSerializer.Serialize(new ReleaseRetentionSettings(), JsonFiles.Options);
        Assert.DoesNotContain("projects", legacy);
    }

    [Fact]
    public async Task LegacySerializedPolicyAndFingerprintRemainValidForInterruptedJournal()
    {
        Seed("1.0.0");
        var plan = await ReleaseRetention.PlanAsync(Settings, "delete", Selection("1.0.0"));
        byte[] Legacy(string fingerprint) => System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
        {
            plan.SchemaVersion, plan.PlanId, plan.Root, plan.Action, plan.Selection, plan.Head, plan.CatalogSchema,
            Policy = new { MaxReleasesPerTrack = 10, ArchiveDays = 7 }, plan.CreatedAt, plan.Tracks, plan.Protected,
            plan.Candidates, Fingerprint = fingerprint
        }, JsonFiles.Options);
        var legacyHash = AuthorityDocuments.Hash(Legacy(""));
        Assert.Equal(legacyHash, plan.Fingerprint);
        var journal = Path.Combine(root, ".release-retention.json");
        File.WriteAllBytes(journal, Legacy(legacyHash));
        Assert.Equal(plan.Policy, ReleaseRetention.ReadPlan(journal).Policy);
        await ReleaseRetention.RecoverAsync(Settings);
        Assert.False(ReleaseRetention.Pending(root));
        Assert.True(File.Exists(Path.Combine(root, ReleaseRetention.ArchiveArea, Selection("1.0.0").ReleaseId, "file.bin")));
    }

    [Theory]
    [InlineData("1.0.0", "previous recommendation")]
    [InlineData("2.0.0", "current recommendation")]
    [InlineData("3.0.0", "pending or processing intake")]
    public async Task ProtectedReleaseIsExcludedFromExactDeleteAndPrune(string version, string reason)
    {
        Seed("1.0.0"); Seed("2.0.0"); Seed("3.0.0"); Seed("4.0.0");
        var promotions = new ReleasePromotions(store);
        var first = promotions.Promote(Selection("1.0.0"), 0, "first");
        promotions.Promote(Selection("2.0.0"), first.Revision, "current");
        var pending = Directory.CreateDirectory(Path.Combine(root, "processing", "pending-duplicate")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(pending, "release.json"), SidecarPackageValidator.SerializeForGeneration(Metadata("3.0.0")));
        store.Save(new("pending-duplicate", Path.Combine(root, "incoming", "pending-duplicate"), "pending", pending, null));

        var exact = await ReleaseRetention.PlanAsync(Settings, "delete", Selection(version));
        Assert.Empty(exact.Candidates);
        Assert.Contains(exact.Protected, row => row.ReleaseId == Selection(version).ReleaseId && row.Reasons.Contains(reason));
        Settings.ReleaseRetention = new(1);
        var prune = await ReleaseRetention.PlanAsync(Settings, "prune", null);
        Assert.Equal(Selection("4.0.0").ReleaseId, Assert.Single(prune.Candidates).ReleaseId);
        Assert.Equal(2, Assert.Single(prune.Tracks).RemainingOverLimit);
    }

    [Fact]
    public async Task PreviewAndUsageRemainOnLegacyFormatAndPruneArchivesOldestThreeOnConfirmation()
    {
        for (var i = 1; i <= 13; i++) Seed($"1.0.{i}");
        var before = Inventory();
        var plan = await ReleaseRetention.PlanAsync(Settings, "prune", null);
        _ = StorageMaintenance.Usage(store);
        Assert.Equal(before, Inventory());
        Assert.Equal(AuthorityDocuments.Schema, plan.CatalogSchema);
        var expected = plan.Candidates.Select(row => row.ReleaseId).ToArray();
        Assert.Equal(Enumerable.Range(1, 3).Select(i => Selection($"1.0.{i}").ReleaseId), expected);
        await Assert.ThrowsAsync<ArgumentException>(() => ReleaseRetention.ApplyAsync(Settings, "prune", plan, false));
        Assert.Equal(before, Inventory());

        var warnings = new List<string>();
        await ReleaseRetention.ApplyAsync(Settings, "prune", plan, true, warnings.Add);
        Assert.Equal(ReleaseRetention.FirstArchiveWarning, Assert.Single(warnings));
        Assert.Equal(AuthorityDocuments.ReleaseLifecycleCatalogSchema, Schema());
        Assert.Equal(Schema(), store.Authority.ReadSnapshot().Head.Schema);
        var promotions = new ReleasePromotions(new IntakeStore(Settings));
        Assert.Equal(10, promotions.Snapshot().Releases.Count);
        Assert.Equal("release-retired", Assert.Throws<ReleaseMaintenanceException>(() =>
            promotions.Promote(Selection("1.0.1"), 0, "archived")).Code);
        Assert.Equal(expected, FileAuthorityFixtures.Audit(store, "release-archived").Select(row => row.Job));
        Assert.All(expected, id =>
        {
            Assert.False(Directory.Exists(Path.Combine(root, "releases", id)));
            Assert.True(File.Exists(Path.Combine(root, ReleaseRetention.ArchiveArea, id, "file.bin")));
        });
        Assert.Empty((await ReleaseRetention.PlanAsync(Settings, "prune", null)).Candidates);
        Assert.Empty((await ReleaseRetention.PlanAsync(Settings, "purge", null)).Candidates);
    }

    [Fact]
    public async Task ArchiveDestinationAncestorCollisionDoesNotCreateJournalOrUpgradeHead()
    {
        Seed("1.0.0");
        var plan = await ReleaseRetention.PlanAsync(Settings, "delete", Selection("1.0.0"));
        var archive = Directory.CreateDirectory(Path.Combine(root, ReleaseRetention.ArchiveArea)).FullName;
        await File.WriteAllTextAsync(Path.Combine(archive, "demo"), "occupied");
        var before = Inventory();
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRetention.ApplyAsync(Settings, "delete", plan, true));
        Assert.False(ReleaseRetention.Pending(root));
        Assert.Equal(AuthorityDocuments.Schema, store.Authority.ReadSnapshot().Head.Schema);
        Assert.Equal(before, Inventory());
    }

    [Fact]
    public async Task ZeroCapAndChangedHeadOrHeldLiveLeaseCannotMutateStore()
    {
        Seed("1.0.0"); Seed("2.0.0");
        Settings.ReleaseRetention = new(0);
        Assert.Empty((await ReleaseRetention.PlanAsync(Settings, "prune", null)).Candidates);
        var plan = await ReleaseRetention.PlanAsync(Settings, "delete", Selection("1.0.0"));
        var before = Inventory();
        using (DistributionMaintenanceLease.Acquire(root, false))
        {
            var error = await Assert.ThrowsAsync<ReleaseMaintenanceException>(() => ReleaseRetention.ApplyAsync(Settings, "delete", plan, true));
            Assert.Equal("release-maintenance-lock", error.Code);
            Assert.Equal(before, Inventory());
        }
        new ReleasePromotions(store).Promote(Selection("2.0.0"), 0, "another operator");
        before = Inventory();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReleaseRetention.ApplyAsync(Settings, "delete", plan, true));
        Assert.Equal(before, Inventory());
    }

    [Theory]
    [InlineData("journal-written")]
    [InlineData("head-committed")]
    [InlineData("directory-moved")]
    public async Task InterruptedArchiveRecoversExactlyOnce(string phase)
    {
        Seed("1.0.0");
        var plan = await ReleaseRetention.PlanAsync(Settings, "delete", Selection("1.0.0"));
        ReleaseRetention.Boundary.Value = step => { if (step == phase) throw new IOException("test interruption"); };
        try { await Assert.ThrowsAsync<IOException>(() => ReleaseRetention.ApplyAsync(Settings, "delete", plan, true)); }
        finally { ReleaseRetention.Boundary.Value = null; }
        Assert.True(ReleaseRetention.Pending(root));
        Assert.Throws<ReleaseMaintenanceException>(() => DistributionMaintenanceLease.Acquire(root, false));
        await ReleaseRetention.RecoverAsync(Settings);
        await ReleaseRetention.RecoverAsync(Settings);
        Assert.False(ReleaseRetention.Pending(root));
        Assert.Empty(new ReleasePromotions(store).Snapshot().Releases);
        Assert.Single(FileAuthorityFixtures.Audit(store, "release-archived"));
        Assert.True(File.Exists(Path.Combine(root, ReleaseRetention.ArchiveArea, Selection("1.0.0").ReleaseId, "file.bin")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryKeepsFenceWhenCompletedArchiveIsLostOrItsSourceReappears(bool sourceReappears)
    {
        Settings.ReleaseRetention = new(1);
        Seed("1.0.0"); Seed("2.0.0"); Seed("3.0.0");
        var plan = await ReleaseRetention.PlanAsync(Settings, "prune", null);
        var moves = 0;
        ReleaseRetention.Boundary.Value = step =>
        {
            if (step == "directory-moved" && ++moves == 2) throw new IOException("test interruption");
        };
        try { await Assert.ThrowsAsync<IOException>(() => ReleaseRetention.ApplyAsync(Settings, "prune", plan, true)); }
        finally { ReleaseRetention.Boundary.Value = null; }
        var first = plan.Candidates[0].ReleaseId;
        var previous = sourceReappears ? Path.Combine(root, "releases", first) : Path.Combine(root, "displaced");
        Directory.Move(Path.Combine(root, ReleaseRetention.ArchiveArea, first), previous);
        var before = Inventory();
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRetention.RecoverAsync(Settings));
        Assert.Equal(before, Inventory());
        Assert.True(ReleaseRetention.Pending(root));
    }

    [Fact]
    public async Task PurgeProtectsNewPendingReferenceAndRefusesUnknownIntakeIdentity()
    {
        Settings.ReleaseRetention = new(10, 0);
        Seed("1.0.0");
        var archive = await ReleaseRetention.PlanAsync(Settings, "delete", Selection("1.0.0"));
        await ReleaseRetention.ApplyAsync(Settings, "delete", archive, true);
        var unprotected = await ReleaseRetention.PlanAsync(Settings, "purge", null);
        Assert.Single(unprotected.Candidates);

        var snapshot = Directory.CreateDirectory(Path.Combine(root, "processing", "pending-duplicate")).FullName;
        await File.WriteAllBytesAsync(Path.Combine(snapshot, "release.json"), SidecarPackageValidator.SerializeForGeneration(Metadata("1.0.0")));
        store.Save(new("pending-duplicate", Path.Combine(root, "incoming", "pending-duplicate"), "pending", snapshot, null));
        var protectedPlan = await ReleaseRetention.PlanAsync(Settings, "purge", null);
        Assert.Empty(protectedPlan.Candidates);
        Assert.Equal(Selection("1.0.0").ReleaseId, Assert.Single(protectedPlan.Protected).ReleaseId);
        var before = Inventory();
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReleaseRetention.ApplyAsync(Settings, "purge", unprotected, true));
        Assert.Equal(before, Inventory());
        store.Save(new("unresolved", Path.Combine(root, "incoming", "unresolved"), "validating", null, null));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRetention.PlanAsync(Settings, "purge", null));
    }

    [Theory]
    [InlineData("delete-intent")]
    [InlineData("entry-deleted")]
    public async Task InterruptedPurgeResumesApprovedInventoryOnly(string phase)
    {
        Settings.ReleaseRetention = new(10, 0);
        Seed("1.0.0");
        var archive = await ReleaseRetention.PlanAsync(Settings, "delete", Selection("1.0.0"));
        await ReleaseRetention.ApplyAsync(Settings, "delete", archive, true);
        var purge = await ReleaseRetention.PlanAsync(Settings, "purge", null);
        ReleaseRetention.Boundary.Value = step => { if (step == phase) throw new IOException("test interruption"); };
        try { await Assert.ThrowsAsync<IOException>(() => ReleaseRetention.ApplyAsync(Settings, "purge", purge, true)); }
        finally { ReleaseRetention.Boundary.Value = null; }
        Assert.True(ReleaseRetention.Pending(root));
        await ReleaseRetention.RecoverAsync(Settings);
        Assert.Empty((await ReleaseRetention.PlanAsync(Settings, "purge", null)).Candidates);
        Assert.Single(FileAuthorityFixtures.Audit(store, "release-purged"));
        Assert.DoesNotContain(Directory.EnumerateFiles(Path.Combine(root, "archive"), "*", SearchOption.AllDirectories),
            path => Path.GetFileName(path) == "file.bin");
    }

    [Fact]
    public async Task PurgeRequiresArchiveAgeAndRefusesUnapprovedDataAfterInterruption()
    {
        Seed("1.0.0");
        var clock = new ManualClock { Now = DateTimeOffset.Parse("2026-11-30T00:00:00Z") };
        ReleaseRetention.Clock.Value = clock;
        try
        {
            var archive = await ReleaseRetention.PlanAsync(Settings, "delete", Selection("1.0.0"));
            await ReleaseRetention.ApplyAsync(Settings, "delete", archive, true);
            clock.Now = clock.Now.AddDays(7).AddTicks(-1);
            Assert.Empty((await ReleaseRetention.PlanAsync(Settings, "purge", null)).Candidates);
            clock.Now = clock.Now.AddTicks(1);
            var purge = await ReleaseRetention.PlanAsync(Settings, "purge", null);
            Assert.Single(purge.Candidates);
            ReleaseRetention.Boundary.Value = step => { if (step == "entry-deleted") throw new IOException("test interruption"); };
            await Assert.ThrowsAsync<IOException>(() => ReleaseRetention.ApplyAsync(Settings, "purge", purge, true));
            ReleaseRetention.Boundary.Value = null;

            var quarantine = Path.Combine(root, "archive/release-retention-quarantine", purge.PlanId.ToString("N"), Selection("1.0.0").ReleaseId);
            var unapproved = Path.Combine(quarantine, "new-data.bin");
            File.WriteAllText(unapproved, "unapproved");
            var before = Inventory();
            await Assert.ThrowsAsync<InvalidDataException>(() => ReleaseRetention.RecoverAsync(Settings));
            Assert.Equal(before, Inventory());
            Assert.Equal("unapproved", File.ReadAllText(unapproved));
            Assert.True(ReleaseRetention.Pending(root));
        }
        finally
        {
            ReleaseRetention.Boundary.Value = null;
            ReleaseRetention.Clock.Value = null;
        }
    }

    private void Seed(string version, string project = "demo")
    {
        var metadata = Metadata(version, project);
        FileAuthorityFixtures.SeedRelease(store, metadata, project == "demo" ? version : project + "-" + version);
        File.WriteAllText(Path.Combine(root, "releases", metadata.ReleaseId, "file.bin"), version);
    }

    private static ReleaseSelection Selection(string version, string project = "demo") => new(project, "prod", "stable", "windows-x64", version);
    private static ReleaseSidecar Metadata(string version, string project = "demo") => new()
    {
        ProjectId = project, Version = version, Platform = "windows-x64", EntryPoint = "game.exe",
        PackageFile = "fixture.zip", PackageSha256 = new string('0', 64), PackageSize = 10
    };

    private int Schema() => store.Authority.ReadSnapshot().Get(AuthorityArea.Catalog).GetProperty("schemaVersion").GetInt32();
    private sealed class ManualClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private string[] Inventory() => Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(path => Path.GetRelativePath(root, path) + "|" +
            (Directory.Exists(path) ? "" : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))).ToArray();
}
