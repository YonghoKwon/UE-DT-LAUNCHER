using System.Security.AccessControl;
using System.Security.Principal;
using UeDtLauncher.Distribution;
using UeDtLauncher.Distribution.Authority;
using Xunit;
using Xunit.Abstractions;
using static UeDtLauncher.Tests.AuthorityStoreFixture;

namespace UeDtLauncher.Tests;

public sealed class AuthorityRecoveryReviewTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CleanupPreservesFormerHeadReferencesUntilDirectorySyncSucceeds(bool killWriter)
    {
        using var fixture = new AuthorityStoreFixture();
        var store = fixture.Open();
        var formerHeadReference = store.DataPath("catalog/000000.json");
        for (var next = 1; next <= AuthorityStore.PriorGenerationsToKeep; next++)
            Committed(store.Commit(_ => CommitPlan.Audit(Event($"g{next}"))));
        Assert.Equal("catalog/000000.json", store.ReadSnapshot().Head.Files["catalog"]);
        Assert.True(File.Exists(formerHeadReference));

        if (killWriter)
        {
            using var child = Start(fixture.Root, "crash", nameof(AuthorityBoundary.HeadRename), "mixed");
            await ForceStop(child);
        }
        else
        {
            AuthorityDisk.Boundary.Value = point =>
            {
                if (point == AuthorityBoundary.HeadRename) throw new IOException("HEAD directory sync interrupted.");
            };
            try
            {
                Assert.Equal(9, Assert.Throws<AuthorityCommitDurabilityException>(() =>
                    store.Commit(snapshot => SetCounters(snapshot, 9, Event("g9")))).PublishedGeneration);
            }
            finally { AuthorityDisk.Boundary.Value = null; }
        }

        var orphan = store.DataPath("events/000010.json");
        var temporary = AuthorityDisk.Temporary(store.DataPath("HEAD"));
        var releaseMetadata = Path.Combine(store.ReleaseMetadataPath, "unpublished.json");
        File.WriteAllText(orphan, "{}");
        File.WriteAllText(temporary, "{}");
        File.WriteAllText(releaseMetadata, "{}");
        var before = Inventory(fixture.Root);
        var syncError = new IOException("Injected pre-cleanup directory sync failure.");
        AuthorityDisk.Boundary.Value = point =>
        {
            if (point == AuthorityBoundary.BeforeCleanupDirectoryFlush) throw syncError;
        };
        try
        {
            var reopened = fixture.Open();
            Assert.Same(syncError, reopened.OpenMaintenanceError);
            Assert.Equal(9, reopened.ReadSnapshot().Generation);
            Assert.Equal(8, ReadProjection(reopened).Length);
            using (var writer = reopened.Lock()) Assert.Same(syncError, reopened.Recover(writer));
            Assert.Same(syncError, Assert.Throws<IOException>(() => reopened.Commit(
                _ => throw new InvalidOperationException("The plan cannot run after failed pre-cleanup sync."))));
            Assert.Equal(before, Inventory(fixture.Root));
        }
        finally { AuthorityDisk.Boundary.Value = null; }

        var recovered = fixture.Open();
        Assert.Null(recovered.OpenMaintenanceError);
        Assert.Equal(9, recovered.ReadSnapshot().Generation);
        Assert.Equal(9, ReadProjection(recovered).Length);
        Assert.Equal(recovered.ReadAudit(recovered.ReadSnapshot()), ReadProjection(recovered));
        Assert.All(new[] { formerHeadReference, orphan, temporary, releaseMetadata }, path => Assert.False(File.Exists(path)));
        output.WriteLine($"Interrupted publication by {(killWriter ? "process stop" : "sync failure")}; reopen, explicit recovery and commit preserved the whole tree until sync succeeded.");
    }

    [Theory]
    [InlineData("InitializationReserved")]
    [InlineData("GenerationWrite")]
    [InlineData("BeforeHeadRename")]
    [InlineData("InitializationPrepared")]
    [InlineData("InitializationPublished")]
    public async Task InterruptedInitializationCanReopenStagedOrPublishedRoot(string boundary)
    {
        using var fixture = new AuthorityStoreFixture();
        var root = Path.Combine(fixture.Root, "store");
        Directory.CreateDirectory(root);
        using (var child = Start(root, "crash-init", boundary)) await ForceStop(child);
        var published = boundary == nameof(AuthorityBoundary.InitializationPublished);
        string[] expected = boundary == nameof(AuthorityBoundary.InitializationReserved)
            ? [".authority-init.v1"]
            : [published ? "authority" : ".authority-init.v1", ".maintenance.lock", ".writer.lock"];
        Assert.Equal(expected.Order(StringComparer.Ordinal),
            Directory.EnumerateFileSystemEntries(root).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal([root], Directory.EnumerateFileSystemEntries(fixture.Root));

        using var restarted = Start(root, "reopen");
        var outcome = await restarted.Finish();
        Assert.True(outcome.ExitCode == 0, outcome.Error);
        var store = AuthorityStore.Open(root);
        Assert.Null(store.OpenMaintenanceError);
        Assert.Equal(0, store.ReadSnapshot().Generation);
        Assert.True(store.ReadSnapshot().Get(AuthorityArea.Catalog).GetProperty("promotionReady").GetBoolean());
        Assert.Empty(ReadProjection(store));
        Assert.False(Directory.Exists(Path.Combine(root, ".authority-init.v1")));
        Assert.Empty(Directory.EnumerateFiles(store.DirectoryPath, "*.tmp-*", SearchOption.AllDirectories));
        output.WriteLine($"{boundary}: restart initialized or reopened generation zero from the precreated root.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedHeadAcceptsOnlyAnOwnedCanonicalPrefix(bool corrupt)
    {
        using var fixture = new AuthorityStoreFixture();
        using (var child = Start(fixture.Root, "crash-init", nameof(AuthorityBoundary.BeforeHeadRename))) await ForceStop(child);
        var stage = Path.Combine(fixture.Root, ".authority-init.v1");
        var temp = Assert.Single(Directory.EnumerateFiles(stage, "HEAD.*.tmp-*"));
        Assert.Single(Directory.EnumerateFiles(stage, ".bootstrap-owner.tmp-*"));
        var input = File.ReadAllBytes(temp);
        Assert.True(input.Length > 2);
        var prefix = input[..(input.Length / 2)];
        if (corrupt) prefix[0] ^= 1;
        File.WriteAllBytes(temp, prefix);

        if (corrupt)
        {
            File.Delete(Path.Combine(fixture.Root, ".maintenance.lock"));
            File.Delete(Path.Combine(fixture.Root, ".writer.lock"));
            var before = Inventory(fixture.Root);
            Assert.Equal(AuthorityRootKind.UnrecognizedLayout, Assert.Throws<AuthorityRootException>(fixture.Open).Kind);
            Assert.Equal(before, Inventory(fixture.Root));
            Assert.True(Directory.Exists(stage));
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, "authority")));
            return;
        }

        var store = fixture.Open();
        Assert.Null(store.OpenMaintenanceError);
        Assert.Equal(0, store.ReadSnapshot().Generation);
        Assert.False(Directory.Exists(stage));
        Assert.Empty(Directory.EnumerateFiles(store.DirectoryPath, "*.tmp-*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ConcurrentInitializersPublishOnlyOneGenerationZero()
    {
        using var fixture = new AuthorityStoreFixture();
        var root = Path.Combine(fixture.Root, "store");
        Directory.CreateDirectory(root);
        using var first = Start(root, "reopen");
        using var second = Start(root, "reopen");
        foreach (var result in await Task.WhenAll(first.Finish(), second.Finish()))
            Assert.True(result.ExitCode == 0, result.Error);
        var store = AuthorityStore.Open(root);
        Assert.Equal(0, store.ReadSnapshot().Generation);
        Assert.Single(Directory.EnumerateFiles(store.DataPath("events")));
        Assert.Equal([root], Directory.EnumerateFileSystemEntries(fixture.Root));
        Assert.False(Directory.Exists(Path.Combine(root, ".authority-init.v1")));
    }

    [Theory]
    [InlineData(nameof(AuthorityBoundary.InitializationReserved))]
    [InlineData(nameof(AuthorityBoundary.BeforeHeadRename))]
    [InlineData(nameof(AuthorityBoundary.InitializationPrepared))]
    public async Task WaitingInitializerRechecksAfterPublication(string boundary)
    {
        using var fixture = new AuthorityStoreFixture();
        using var first = Start(fixture.Root, "init-pause", boundary);
        Assert.Equal("BOUNDARY", await first.ReadLine());
        using var second = Start(fixture.Root, "init-waiter");
        Assert.Equal("CONTENDED", await second.ReadLine());

        await first.Process.StandardInput.WriteLineAsync("CONTINUE");
        foreach (var result in await Task.WhenAll(first.Finish(), second.Finish()))
        {
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Equal("0", result.Output.Trim());
        }
        var store = fixture.Open();
        Assert.Equal(0, store.ReadSnapshot().Generation);
        Assert.Single(Directory.EnumerateFiles(store.DataPath("events")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".authority-init.v1")));
    }

    [Fact]
    public async Task ReadOnlyMountInspectionWaitsForPreparedStageToPublish()
    {
        using var fixture = new AuthorityStoreFixture();
        using var first = Start(fixture.Root, "init-pause", nameof(AuthorityBoundary.InitializationPrepared));
        Assert.Equal("BOUNDARY", await first.ReadLine());
        using var inspection = Start(fixture.Root, "inspect-root");
        Assert.Equal("CONTENDED", await inspection.ReadLine());
        await first.Process.StandardInput.WriteLineAsync("CONTINUE");
        foreach (var result in await Task.WhenAll(first.Finish(), inspection.Finish()))
        {
            Assert.True(result.ExitCode == 0, result.Error);
            Assert.Equal("0", result.Output.Trim());
        }
    }

    [Fact]
    public void WindowsColdOpenKeepsMaintenanceLeaseThroughInitialValidation()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new AuthorityStoreFixture();
        var maintenance = Path.Combine(fixture.Root, ".maintenance.lock");
        FileStream? contender = null;
        var validations = 0;
        try
        {
            var store = AuthorityStore.Open(fixture.Root, validate: snapshot =>
            {
                validations++;
                Assert.Equal(0, snapshot.Generation);
                // An OS handle obtained between publication and the first open can
                // otherwise reject that open even though generation zero is committed.
                try { contender = File.Open(maintenance, FileMode.Open, FileAccess.Read, FileShare.None); }
                catch (IOException error) when (error.HResult == unchecked((int)0x80070020)) { }
            });
            Assert.Null(contender);
            Assert.Null(store.OpenMaintenanceError);
            Assert.Equal(1, validations);
            Assert.Equal(0, store.ReadSnapshot().Generation);
        }
        finally { contender?.Dispose(); }
    }

    [Fact]
    public async Task WindowsOpenStagedFileCanDenyDirectoryMoveAndReleaseAllowsRecovery()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new AuthorityStoreFixture();
        using (var initializer = Start(fixture.Root, "init-pause", nameof(AuthorityBoundary.InitializationPrepared)))
        {
            Assert.Equal("BOUNDARY", await initializer.ReadLine());
            var head = Path.Combine(fixture.Root, ".authority-init.v1", "HEAD");
            using var reader = File.Open(head, FileMode.Open, FileAccess.Read, FileShare.Read);
            await initializer.Process.StandardInput.WriteLineAsync("CONTINUE");
            var failure = await initializer.Finish();
            Assert.Equal(1, failure.ExitCode);
            Assert.True(failure.Error.Contains("AuthorityDisk.Rename", StringComparison.Ordinal), failure.Error);
            Assert.Matches("HRESULT=0x800700(05|20)", failure.Error);
            Assert.Matches("operation=initialization-rename retries=6 wait_ms=1575 first_error=(5|32) outcome=failed", failure.Error);
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, "authority")));
            Assert.True(File.Exists(head));
        }
        Assert.Equal(0, fixture.Open().ReadSnapshot().Generation);
    }

    [Fact]
    public async Task WindowsInitializationRenameRetriesOnlyUntilStagedReaderReleases()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new AuthorityStoreFixture();
        using var initializer = Start(fixture.Root, "init-pause", nameof(AuthorityBoundary.InitializationPrepared),
            nameof(AuthorityBoundary.WindowsStartupSharingRetry));
        Assert.Equal("BOUNDARY", await initializer.ReadLine());
        var head = Path.Combine(fixture.Root, ".authority-init.v1", "HEAD");
        using (File.Open(head, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await initializer.Process.StandardInput.WriteLineAsync("CONTINUE");
            Assert.Equal("BOUNDARY", await initializer.ReadLine());
            Assert.True(File.Exists(head));
            Assert.False(Directory.Exists(Path.Combine(fixture.Root, "authority")));
        }
        await initializer.Process.StandardInput.WriteLineAsync("CONTINUE");
        var result = await initializer.Finish();
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("0", result.Output.Trim());
        Assert.Matches("operation=initialization-rename retries=1 wait_ms=25 first_error=(5|32) outcome=completed", result.Error);
        var store = fixture.Open();
        Assert.Single(Directory.EnumerateFiles(store.DataPath("events")));
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".authority-init.v1")));
    }

    [Fact]
    public async Task WindowsInitializationRetriesValidateStagedDocumentsAgain()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new AuthorityStoreFixture();
        using var initializer = Start(fixture.Root, "init-pause", nameof(AuthorityBoundary.InitializationPrepared),
            nameof(AuthorityBoundary.WindowsStartupSharingRetry));
        Assert.Equal("BOUNDARY", await initializer.ReadLine());
        var head = Path.Combine(fixture.Root, ".authority-init.v1", "HEAD");
        using (File.Open(head, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await initializer.Process.StandardInput.WriteLineAsync("CONTINUE");
            Assert.Equal("BOUNDARY", await initializer.ReadLine());
        }
        await File.WriteAllTextAsync(head, "{}");
        await initializer.Process.StandardInput.WriteLineAsync("CONTINUE");
        var result = await initializer.Finish();
        Assert.Equal(3, result.ExitCode);
        Assert.Contains("UnrecognizedLayout:", result.Error);
        Assert.Matches("operation=initialization-rename retries=1 wait_ms=25 first_error=(5|32) outcome=failed", result.Error);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, "authority")));
        Assert.Equal("{}", await File.ReadAllTextAsync(head));
    }

    [Fact]
    public async Task WindowsStartupRetriesMaintenanceSharingFailure()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new AuthorityStoreFixture();
        fixture.Open();
        var maintenance = Path.Combine(fixture.Root, ".maintenance.lock");
        using var competingReader = File.Open(maintenance, FileMode.Open, FileAccess.Read, FileShare.None);
        using var opener = Start(fixture.Root, "init-pause", nameof(AuthorityBoundary.WindowsStartupSharingRetry));
        Assert.Equal("BOUNDARY", await opener.ReadLine());
        competingReader.Dispose();
        await opener.Process.StandardInput.WriteLineAsync("CONTINUE");
        var result = await opener.Finish();
        Assert.True(result.ExitCode == 0, result.Error);
        Assert.Equal("0", result.Output.Trim());
        Assert.Contains("operation=authority-maintenance-open retries=1 wait_ms=25 first_error=32 outcome=completed", result.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WindowsIntakePreparesDirectoriesBeforeReleasingTheOpenLease(bool alreadyInitialized)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new AuthorityStoreFixture();
        if (alreadyInitialized) fixture.Open();
        var maintenance = Path.Combine(fixture.Root, ".maintenance.lock");
        var acquisitions = 0;
        FileStream? contender = null;
        AuthorityStore.BeforeAcquireWriter.Value = () =>
        {
            if (++acquisitions == 2)
                contender = File.Open(maintenance, FileMode.Open, FileAccess.Read, FileShare.None);
        };
        try
        {
            var store = new IntakeStore(new() { Root = fixture.Root });
            Assert.Equal(1, acquisitions);
            Assert.Empty(store.List());
            foreach (var directory in new[] { "incoming", "processing", "releases", "archive", ".job-locks" })
                Assert.True(Directory.Exists(Path.Combine(fixture.Root, directory)));
        }
        finally
        {
            AuthorityStore.BeforeAcquireWriter.Value = null;
            contender?.Dispose();
        }
    }

    [Fact]
    public async Task InitializationDoesNotReplaceAnAuthorityDirectoryThatAppearsBeforeRename()
    {
        using var fixture = new AuthorityStoreFixture();
        using var initializer = Start(fixture.Root, "init-pause", nameof(AuthorityBoundary.InitializationPrepared));
        Assert.Equal("BOUNDARY", await initializer.ReadLine());
        var destination = Directory.CreateDirectory(Path.Combine(fixture.Root, "authority")).FullName;

        await initializer.Process.StandardInput.WriteLineAsync("CONTINUE");
        var failure = await initializer.Finish();
        Assert.Equal(1, failure.ExitCode);
        Assert.True(failure.Error.Contains("AuthorityDisk.Rename", StringComparison.Ordinal), failure.Error);
        Assert.DoesNotContain("AuthorityWindowsRetry", failure.Error);
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        Assert.True(File.Exists(Path.Combine(fixture.Root, ".authority-init.v1", "HEAD")));
    }

    [Fact]
    public void WindowsDeniedStagingListIsRejectedBeforeCreatingLocks()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new AuthorityStoreFixture();
        var staging = Directory.CreateDirectory(Path.Combine(fixture.Root, ".authority-init.v1"));
        using var identity = WindowsIdentity.GetCurrent();
        var acl = staging.GetAccessControl();
        var deny = new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        acl.AddAccessRule(deny);
        try
        {
            staging.SetAccessControl(acl);
            var failure = Assert.Throws<AuthorityRootException>(fixture.Open);
            Assert.Equal(AuthorityRootKind.Damaged, failure.Kind);
            Assert.IsType<UnauthorizedAccessException>(failure.InnerException);
            Assert.Equal([staging.FullName], Directory.EnumerateFileSystemEntries(fixture.Root));
        }
        finally
        {
            acl.RemoveAccessRuleSpecific(deny);
            staging.SetAccessControl(acl);
        }
    }

    [Fact]
    public void StagedRootCanBeInspectedReadOnlyUsingItsExistingExclusiveLease()
    {
        using var fixture = new AuthorityStoreFixture();
        var original = fixture.Open();
        Committed(original.Commit(_ => CommitPlan.Audit(Event("protected"))));
        var fence = Path.Combine(fixture.Root, "restore-staged.json");
        File.WriteAllText(fence, "{}");
        File.Delete(Path.Combine(fixture.Root, ".writer.lock"));
        File.Delete(original.DataPath("audit.jsonl"));
        File.WriteAllText(original.DataPath("events/000002.json"), "{}");

        using var lease = DistributionMaintenanceLease.Acquire(fixture.Root, exclusive: true, create: false);
        var before = Inventory(fixture.Root);
        var inspection = AuthorityStore.OpenReadOnly(fixture.Root, lease);
        var snapshot = inspection.ReadSnapshot();
        Assert.Equal(1, snapshot.Generation);
        Assert.True(inspection.HasAudit(snapshot, "audit", "protected"));
        Assert.Throws<InvalidOperationException>(() => inspection.Commit(_ => CommitPlan.Audit(Event("forbidden"))));
        Assert.Equal(before, Inventory(fixture.Root));

        lease.Dispose();
        Assert.Throws<ObjectDisposedException>(inspection.ReadSnapshot);
        Assert.Throws<ObjectDisposedException>(() => inspection.ReadAudit(snapshot).ToArray());
        Assert.Throws<InvalidDataException>(fixture.Open);
        Assert.Equal(before, Inventory(fixture.Root));
    }

    [Fact]
    public void InspectionRejectsSharedForeignAndUninitializedLeasesWithoutWriting()
    {
        using var fixture = new AuthorityStoreFixture();
        using var other = new AuthorityStoreFixture();
        fixture.Open();
        using (var shared = DistributionMaintenanceLease.Acquire(fixture.Root, exclusive: false, create: false))
            Assert.Throws<ArgumentException>(() => AuthorityStore.OpenReadOnly(fixture.Root, shared));
        using var otherLease = DistributionMaintenanceLease.Acquire(other.Root, exclusive: true, create: false);
        var before = Inventory(other.Root);
        Assert.Throws<ArgumentException>(() => AuthorityStore.OpenReadOnly(fixture.Root, otherLease));
        Assert.Throws<AuthorityRootException>(() => AuthorityStore.OpenReadOnly(other.Root, otherLease));
        Assert.Equal(before, Inventory(other.Root));
    }

    private static async Task ForceStop(Child child)
    {
        Assert.Equal("BOUNDARY", await child.ReadLine());
        child.Process.Kill();
        Assert.NotEqual(0, (await child.Finish()).ExitCode);
    }

    private static string[] Inventory(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetFileName(path) == ".maintenance.lock"
                ? $"{Path.GetRelativePath(root, path)} {File.GetAttributes(path)}"
                : $"{Path.GetRelativePath(root, path)} {AuthorityDocuments.Hash(File.ReadAllBytes(path))}")
            .Order(StringComparer.Ordinal).ToArray();
}
