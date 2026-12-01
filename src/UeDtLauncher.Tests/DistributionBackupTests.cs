using System.Security.Cryptography;
using System.Text.Json;
using UeDtLauncher.Distribution;
using UeDtLauncher.Distribution.Authority;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class DistributionBackupTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "backup-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DistributionSettings settings;
    private readonly IntakeStore store;
    public DistributionBackupTests()
    {
        Directory.CreateDirectory(root);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256); File.WriteAllText(Path.Combine(root, "private.pem"), key.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(Path.Combine(root, "policy.json"), "{\"clients\":[]}");
        settings = new() { Root = Path.Combine(root, "server"), SigningKeyPath = Path.Combine(root, "private.pem"), PolicyPath = Path.Combine(root, "policy.json"), AuthenticationMode = "request-signature-v1" };
        Directory.CreateDirectory(settings.Root);
        store = new(settings); File.WriteAllText(Path.Combine(settings.Root, "incoming", "private-upload.txt"), "payload");
    }
    public void Dispose() { Directory.Delete(root, true); }
    [Fact]
    public void MaintenanceExcludesLiveOperationsWithoutStoppingThem()
    {
        using var serve = DistributionMaintenanceLease.Acquire(settings.Root, false);
        using var second = DistributionMaintenanceLease.Acquire(settings.Root, false);
        Assert.Throws<IOException>(() => DistributionMaintenanceLease.Acquire(settings.Root, true));
    }
    [Fact]
    public async Task BackupIsVerifiableHasNoSigningPrivateKeyAndDetectsMutation()
    {
        var backup = Path.Combine(root, "backup"); var result = await DistributionBackup.CreateAsync(settings, backup);
        Assert.DoesNotContain(result.Files, file => file.Path.Contains("private.pem"));
        await DistributionBackup.VerifyAsync(backup);
        File.AppendAllText(Path.Combine(backup, "content/incoming/private-upload.txt"), "changed");
        await Assert.ThrowsAsync<InvalidDataException>(() => DistributionBackup.VerifyAsync(backup));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BackupRejectsRootWithoutHeadBeforeCreatingLocks(bool legacy)
    {
        var input = Directory.CreateDirectory(Path.Combine(root, "without-head")).FullName;
        var hidden = Directory.CreateDirectory(Path.Combine(input, ".hidden-empty"));
        if (OperatingSystem.IsWindows()) hidden.Attributes |= FileAttributes.Hidden;
        if (legacy) File.WriteAllText(Path.Combine(input, "distribution.db"), "legacy fixture");
        var destination = Path.Combine(root, "must-not-back-up");
        string[] Inventory() => Directory.EnumerateFileSystemEntries(input, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(path => (File.GetAttributes(path), path))
            .Select(item => $"{Path.GetRelativePath(input, item.path)}|{item.Item1}|" +
                (item.Item1.HasFlag(FileAttributes.Directory) ? "" : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(item.path)))))
            .ToArray();
        var before = Inventory();
        await Assert.ThrowsAsync<AuthorityRootException>(() => DistributionBackup.CreateAsync(new() { Root = input }, destination));
        Assert.Equal(before, Inventory());
        Assert.False(Directory.Exists(destination));
    }
    [Fact]
    public async Task StagedRootIsBlockedAndActivationUsesLatestRevocationsAndSequence()
    {
        var tokens = new DistributionTokens(store); var token = tokens.Issue("pc"); var id = tokens.List().Single().Id;
        var backup = Path.Combine(root, "backup"); await DistributionBackup.CreateAsync(settings, backup);
        var target = Path.Combine(root, "restored"); await DistributionBackup.StageAsync(backup, target, settings);
        var targetSettings = new DistributionSettings { Root = target, SigningKeyPath = settings.SigningKeyPath, PolicyPath = settings.PolicyPath, AuthenticationMode = settings.AuthenticationMode };
        Assert.Throws<InvalidDataException>(() => DistributionHttp.CreateApplication(new(targetSettings)));
        tokens.RevokeId(id);
        FileAuthorityFixtures.SetSequence(store, 1000L);
        await DistributionBackup.ActivateAsync(target, settings, true);
        var restored = new IntakeStore(targetSettings); Assert.Null(new DistributionTokens(restored).Authenticate(token));
        Assert.Equal(1000L, FileAuthorityFixtures.HighWater(restored));
        Assert.False(File.Exists(Path.Combine(target, "restore-staged.json")));
    }
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ActivateRejectsSemanticallyInvalidAuthorityAndPreservesFence(bool damageTarget, bool damageAuth)
    {
        var backup = Path.Combine(root, "backup");
        var target = Path.Combine(root, "restored");
        await DistributionBackup.CreateAsync(settings, backup);
        await DistributionBackup.StageAsync(backup, target, settings);

        var damagedRoot = damageTarget ? target : settings.Root;
        var authority = AuthorityStore.InspectExisting(damagedRoot).Store;
        using (var lease = DistributionMaintenanceLease.Acquire(damagedRoot, true, create: false))
        {
            var area = damageAuth ? AuthorityArea.Auth : AuthorityArea.Sequence;
            var invalid = damageAuth
                ? JsonSerializer.SerializeToElement(new { schemaVersion = 1, tokens = (object?)null, deviceKeys = Array.Empty<object>() })
                : JsonSerializer.SerializeToElement(new { schemaVersion = 1, highWater = -1 });
            authority.CommitOffline(lease, _ => new(new Dictionary<AuthorityArea, JsonElement> { [area] = invalid }, []));
        }

        var head = Path.Combine(target, "authority", "HEAD");
        var before = File.ReadAllBytes(head);
        var error = await Assert.ThrowsAsync<AuthorityRootException>(() => DistributionBackup.ActivateAsync(target, settings, true));
        Assert.Equal(AuthorityRootKind.Damaged, error.Kind);
        Assert.True(File.Exists(Path.Combine(target, "restore-staged.json")));
        Assert.False(File.Exists(Path.Combine(target, "restored-policy.json")));
        Assert.Equal(before, File.ReadAllBytes(head));
    }

    [Theory]
    [InlineData("authority-files-copied", false)]
    [InlineData("authority-head-replaced", true)]
    public async Task RestorePublishesLatestJobAndAuditTogetherBeforeOpeningFence(string boundary, bool headPublished)
    {
        var source = Path.Combine(settings.Root, "incoming", "waiting");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "package.zip"), "fixture");
        var job = new IntakeJob("fixture", source, "waiting", null, null);
        store.Save(job);
        var backup = Path.Combine(root, "job-backup");
        await DistributionBackup.CreateAsync(settings, backup);
        var target = Path.Combine(root, "job-target");
        await DistributionBackup.StageAsync(backup, target, settings);
        store.Save(job with { State = "pending" });
        DistributionBackup.Boundary.Value = phase =>
        {
            if (phase == boundary) throw new IOException("owned authority copy fault");
        };
        try { await Assert.ThrowsAsync<IOException>(() => DistributionBackup.ActivateAsync(target, settings, true)); }
        finally { DistributionBackup.Boundary.Value = null; }
        Assert.True(File.Exists(Path.Combine(target, "restore-staged.json")));
        Assert.Throws<InvalidDataException>(() => new IntakeStore(new() { Root = target }));
        var staged = AuthorityStore.InspectExisting(target);
        var expected = headPublished ? new[] { "waiting", "pending" } : ["waiting"];
        Assert.Equal(expected[^1], Assert.Single(IntakeJobs.Read(staged).Jobs).State);
        Assert.Equal(expected, staged.Store.ReadAudit(staged).Select(entry => entry.Action));
        await DistributionBackup.ActivateAsync(target, settings, true);
        var restored = new IntakeStore(new() { Root = target });
        var latest = restored.Authority.ReadSnapshot();
        Assert.Equal("pending", restored.Get(job.Id).State);
        Assert.Equal(Path.Combine(target, "incoming", "waiting"), restored.Get(job.Id).Source);
        Assert.Equal(new[] { "waiting", "pending" }, restored.Authority.ReadAudit(latest).Select(entry => entry.Action));
        Assert.False(File.Exists(Path.Combine(target, "restore-staged.json")));
    }
    [Fact]
    public async Task OriginMismatchAndMissingCurrentIntakeRemainStaged()
    {
        var backup = Path.Combine(root, "backup"); await DistributionBackup.CreateAsync(settings, backup);
        var wrong = new DistributionSettings { Root = settings.Root, PublicUrl = "https://different.example", SigningKeyPath = settings.SigningKeyPath };
        await Assert.ThrowsAsync<InvalidDataException>(() => DistributionBackup.StageAsync(backup, Path.Combine(root, "wrong"), wrong));
        var target = Path.Combine(root, "restore"); await DistributionBackup.StageAsync(backup, target, settings);
        store.Save(new("new-job", Path.Combine(settings.Root, "incoming/new"), "pending", Path.Combine(settings.Root, "archive/new"), null));
        await Assert.ThrowsAsync<InvalidDataException>(() => DistributionBackup.ActivateAsync(target, settings, true));
        Assert.True(File.Exists(Path.Combine(target, "restore-staged.json")));
    }
    [Theory]
    [InlineData("authority-snapshot")]
    [InlineData("restored-releases-verified")]
    [InlineData("policy-written")]
    [InlineData("restored-authority-verified")]
    [InlineData("before-public-fence")]
    public async Task ActivationFailureLeavesFenceAndRetryRechecksLatestAuthority(string boundary)
    {
        var credential=new DistributionTokens(store);var token=credential.Issue("pc");var id=credential.List().Single().Id;
        var backup=Path.Combine(root,"fault-backup");await DistributionBackup.CreateAsync(settings,backup);
        var target=Path.Combine(root,"fault-restored");await DistributionBackup.StageAsync(backup,target,settings);
        var original=await Hashing.Sha256FileAsync(Path.Combine(settings.Root,"incoming/private-upload.txt"));
        DistributionBackup.Boundary.Value=phase=>{if(phase==boundary)throw new IOException("owned activation boundary");};
        try{await Assert.ThrowsAsync<IOException>(()=>DistributionBackup.ActivateAsync(target,settings,true));}
        finally{DistributionBackup.Boundary.Value=null;}
        Assert.True(File.Exists(Path.Combine(target,"restore-staged.json")));
        Assert.Throws<InvalidDataException>(()=>new IntakeStore(new(){Root=target}));
        Assert.Equal(original,await Hashing.Sha256FileAsync(Path.Combine(settings.Root,"incoming/private-upload.txt")));
        credential.RevokeId(id);
        FileAuthorityFixtures.SetSequence(store, 1201L);
        await DistributionBackup.ActivateAsync(target,settings,true);
        var restored=new IntakeStore(new(){Root=target,PolicyPath=Path.Combine(target,"restored-policy.json"),SigningKeyPath=settings.SigningKeyPath,AuthenticationMode=settings.AuthenticationMode});
        Assert.Null(new DistributionTokens(restored).Authenticate(token));
        Assert.Equal(1201L, FileAuthorityFixtures.HighWater(restored));
        Assert.False(File.Exists(Path.Combine(target,"restore-staged.json")));
    }
    [Fact]
    public async Task ReadOnlyPlanAndVerificationDoNotInitializeServer()
    {
        var missing = new DistributionSettings { Root = Path.Combine(root, "not-created") };
        _ = DistributionBackup.Plan(missing); Assert.False(Directory.Exists(missing.Root));
        await Assert.ThrowsAnyAsync<Exception>(() => DistributionBackup.VerifyAsync(missing.Root)); Assert.False(Directory.Exists(missing.Root));
    }
    [Fact]
    public async Task CleanupThenBackupRestoreRecognizesIntentionalMissingSnapshot()
    {
        var source=Path.Combine(settings.Root,"incoming/failed");var snapshot=Path.Combine(settings.Root,"processing/snapshot");Directory.CreateDirectory(source);Directory.CreateDirectory(snapshot);
        File.WriteAllText(Path.Combine(source,"zip"),"zip");File.WriteAllText(Path.Combine(snapshot,"zip"),"zip");store.Save(new("failed",source,"failed",snapshot,null));
        var plan=await RetentionMaintenance.PlanAsync(settings,["failed"],[]);await RetentionMaintenance.ApplyAsync(settings,plan,true);
        var backup=Path.Combine(root,"after-cleanup");await DistributionBackup.CreateAsync(settings,backup);
        var target=Path.Combine(root,"restored-after-cleanup");await DistributionBackup.StageAsync(backup,target,settings);await DistributionBackup.ActivateAsync(target,settings,true);
        Assert.False(Directory.Exists(Path.Combine(target,"processing/snapshot")));Assert.False(File.Exists(Path.Combine(target,"restore-staged.json")));
    }
    [Fact]
    public async Task ExtraReleasedFileAndNewWaitingSourceKeepRestoreBlocked()
    {
        var upload=Path.Combine(settings.Root,"incoming/waiting");Directory.CreateDirectory(upload);File.WriteAllText(Path.Combine(upload,"zip"),"zip");store.Save(new("waiting",upload,"waiting",null,null));
        var backup=Path.Combine(root,"waiting-backup");await DistributionBackup.CreateAsync(settings,backup);
        var target=Path.Combine(root,"waiting-restore");await DistributionBackup.StageAsync(backup,target,settings);
        File.WriteAllText(Path.Combine(target,"incoming/waiting/unlisted"),"extra");
        await Assert.ThrowsAsync<InvalidDataException>(()=>DistributionBackup.ActivateAsync(target,settings,true));Assert.True(File.Exists(Path.Combine(target,"restore-staged.json")));
    }
    [Fact]
    public async Task IncompleteRetentionBlocksBackupAndStagedRootRejectsAllStoreEntryPoints()
    {
        File.WriteAllText(Path.Combine(settings.Root,"retention-interrupted.json"),"{\"phase\":\"Deleting\"}");
        await Assert.ThrowsAsync<InvalidDataException>(()=>DistributionBackup.CreateAsync(settings,Path.Combine(root,"must-not-create")));
        Assert.False(Directory.Exists(Path.Combine(root,"must-not-create")));File.Delete(Path.Combine(settings.Root,"retention-interrupted.json"));
        var backup=Path.Combine(root,"staged-backup");await DistributionBackup.CreateAsync(settings,backup);var target=Path.Combine(root,"staged-target");await DistributionBackup.StageAsync(backup,target,settings);
        Assert.Throws<InvalidDataException>(()=>new IntakeStore(new(){Root=target}));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActivationVerifiesSignedManifestEvenWhenCopiesMatch(bool corrupt)
    {
        var upload = Path.Combine(settings.Root, "incoming", "published"); Directory.CreateDirectory(upload);
        var zip = Path.Combine(upload, "game.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("game.exe").Open())) writer.Write("synthetic");
        await SidecarPackageValidator.GenerateAsync(zip, Path.Combine(upload, "release.json"), new ReleaseSidecar
            { ProjectId="demo", Version="1.0.0", Platform="windows-x64", EntryPoint="game.exe" });
        var job = await store.IngestAsync(upload); var release = await new ApprovedPublisher(store).ApproveAsync(job.Id);
        if (corrupt) File.AppendAllText(Path.Combine(release.Directory, "manifest.json"), " ");
        var backup = Path.Combine(root, "signed-backup"); await DistributionBackup.CreateAsync(settings, backup);
        var target = Path.Combine(root, "signed-target"); await DistributionBackup.StageAsync(backup, target, settings);
        if (corrupt)
        {
            await Assert.ThrowsAsync<CryptographicException>(()=>DistributionBackup.ActivateAsync(target,settings,true));
            Assert.True(File.Exists(Path.Combine(target,"restore-staged.json")));
        }
        else
        {
            await DistributionBackup.ActivateAsync(target,settings,true);
            Assert.False(File.Exists(Path.Combine(target,"restore-staged.json")));
        }
    }

    [Fact]
    public async Task RestoreActivatesPublishedManifestsOnBothSidesOfEightMiB()
    {
        const int formerLimit = 8 * 1024 * 1024;
        var small = await PublishFixtureAsync("1.0.0");
        Assert.True(new FileInfo(Path.Combine(small.Directory, "manifest.json")).Length < formerLimit);
        var large = await PublishFixtureAsync("2.0.0");
        var manifestPath = Path.Combine(large.Directory, "manifest.json");
        // Trailing JSON whitespace keeps the actual signed inventory small while exercising the byte boundary.
        var document = (await File.ReadAllTextAsync(manifestPath)).PadRight(formerLimit + 1, ' ');
        await File.WriteAllTextAsync(manifestPath, document);
        await File.WriteAllTextAsync(manifestPath + ".sig", new ApprovedPublisher(store).Sign(document));
        Assert.True(new FileInfo(manifestPath).Length > formerLimit);
        var backup = Path.Combine(root, "large-manifest-backup");
        var target = Path.Combine(root, "large-manifest-restore");
        await DistributionBackup.CreateAsync(settings, backup);
        await DistributionBackup.StageAsync(backup, target, settings);
        await DistributionBackup.ActivateAsync(target, settings, true);
        Assert.False(File.Exists(Path.Combine(target, "restore-staged.json")));
    }

    [Fact]
    public async Task PublicationAndRestoreRejectManifestAboveSupportedMaximum()
    {
        var published = await PublishFixtureAsync("1.0.0");
        var manifest = Path.Combine(published.Directory, "manifest.json");
        using (var file = File.OpenWrite(manifest))
            file.SetLength(LauncherSecurityConfig.MaximumManifestBytes + 1L);
        await Assert.ThrowsAsync<InvalidDataException>(() => ApprovedPublisher.ReadPublishedManifestAsync(manifest));

        var backup = Path.Combine(root, "oversize-backup");
        var target = Path.Combine(root, "oversize-restore");
        await DistributionBackup.CreateAsync(settings, backup);
        await DistributionBackup.StageAsync(backup, target, settings);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => DistributionBackup.ActivateAsync(target, settings, true));
        Assert.Contains("exceeds its limit", error.Message);
        Assert.True(File.Exists(Path.Combine(target, "restore-staged.json")));
    }

    private async Task<PublishedRelease> PublishFixtureAsync(string version)
    {
        var upload = Path.Combine(settings.Root, "incoming", version);
        Directory.CreateDirectory(upload);
        var zip = Path.Combine(upload, "game.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            archive.CreateEntry("game.exe");
        await SidecarPackageValidator.GenerateAsync(zip, Path.Combine(upload, "release.json"), new()
        { ProjectId = "demo", Version = version, Platform = "windows-x64", EntryPoint = "game.exe" });
        var job = await store.IngestAsync(upload);
        return await new ApprovedPublisher(store).ApproveAsync(job.Id);
    }
}
