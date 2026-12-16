using Xunit;

namespace UeDtLauncher.Tests;

public sealed class LauncherOperationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "operations-" + Guid.NewGuid().ToString("N"));
    private readonly RuntimeIdentity owner = new(1, "created", "host", "owner", "session", false);
    private static ReleaseSelection Release => new("demo", "prod", "stable", "windows-x64", "1.0.0");
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    [Fact]
    public void StatusIsReadOnlyAndUnknownIdsDoNotCreateDirectories()
    {
        var registry = new OperationRegistry(root);
        Assert.Throws<InvalidDataException>(() => registry.Inspect(Guid.NewGuid().ToString("N"), owner));
        Assert.False(Directory.Exists(root));
    }
    [Fact]
    public void CancelRequiresActualOwnerSessionAndDoesNotMeanFinished()
    {
        var registry = new OperationRegistry(root); var id = Guid.NewGuid().ToString("N");
        using var operation = registry.Begin(id, owner, Release);
        Assert.Throws<UnauthorizedAccessException>(() => registry.Cancel(id, owner with { Owner = "another" }));
        Assert.Throws<UnauthorizedAccessException>(() => registry.Cancel(id, owner with { Session = "another" }));
        Assert.False(operation.Token.IsCancellationRequested);
        Assert.Equal("Cancelling", registry.Cancel(id, owner).Phase);
        Assert.True(operation.Token.IsCancellationRequested);
        Assert.Throws<InvalidOperationException>(() => registry.Discard(id, owner));
        operation.Finish(false);
        Assert.Equal("Cancelled", registry.Cancel(id, owner).Phase);
    }
    [Fact]
    public void CommittedCancellationRemainsCompletedAndNeverTerminatesPayload()
    {
        var registry = new OperationRegistry(root); var id = Guid.NewGuid().ToString("N");
        using var operation = registry.Begin(id, owner, Release);
        registry.Cancel(id, owner); operation.Finish(true);
        Assert.Equal("Completed", registry.Inspect(id, owner).Phase);
    }

    [Fact]
    public async Task WindowsRelocationAllowsSameAccountToArchiveStoppedWorkFromPreviousSession()
    {
        if (!OperatingSystem.IsWindows()) return;
        var registry = new OperationRegistry(root);
        var id = Guid.NewGuid().ToString("N");
        var relogged = owner with { Session = "new-session" };
        using (var operation = registry.Begin(id, owner, Release))
        {
            Assert.Null(Assert.Throws<RelocationBlockedException>(() => registry.RequireRelocationIdle(Release, relogged)).Operation);
            operation.Phase("Applying");
        }
        Assert.Null(Assert.Throws<RelocationBlockedException>(() =>
            registry.RequireRelocationIdle(Release, relogged with { Owner = "another" })).Operation);
        var stopped = Assert.Throws<RelocationBlockedException>(() => registry.RequireRelocationIdle(Release, relogged)).Operation;
        Assert.NotNull(stopped);
        Assert.Equal("Interrupted", stopped.Phase);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            registry.ResolveRelocationRecordAsync(stopped, relogged, () => throw new Exception("Unexpected resume")));
        await registry.ResolveRelocationRecordAsync(stopped, relogged, resume: null);
        Assert.Equal("Discarded", registry.Inspect(id, owner).Phase);
    }
    [Fact]
    public void RestartNeverConvertsActiveRecordsIntoSuccessAndSelectionIsPinned()
    {
        var registry = new OperationRegistry(root); var id = Guid.NewGuid().ToString("N");
        using (var operation = registry.Begin(id, owner, Release))
        {
            operation.Phase("Applying");
            Assert.Throws<InvalidDataException>(() => operation.Bind(Release with { Version = "2.0.0" }));
            Assert.Throws<InvalidOperationException>(() => registry.Begin(id, owner, Release));
        }
        Assert.Equal("Interrupted", new OperationRegistry(root).Inspect(id, owner).Phase);
        Assert.Equal("Discarded", registry.Discard(id, owner).Phase);
    }
    [Fact]
    public void SaveFailureKeepsPreviousRecordAndDoesNotAcknowledgeCancellation()
    {
        var registry = new OperationRegistry(root); var id = Guid.NewGuid().ToString("N");
        using var operation = registry.Begin(id, owner, Release);
        var record = Path.Combine(root, id + ".json");
        using var held = new FileStream(record, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (OperatingSystem.IsWindows())
        {
            var error = Record.Exception(() => registry.Cancel(id, owner));
            Assert.True(error is IOException or UnauthorizedAccessException);
            Assert.False(operation.Token.IsCancellationRequested);
            Assert.Equal("Pending", operation.Status.Phase);
        }
    }
    [Theory]
    [InlineData("../secret")]
    [InlineData("not-a-guid")]
    public void ControlRejectsUnboundedOrPathInputs(string id)
    {
        Assert.NotNull(ManagedAgentProtocol.Validate(new() { Command = "operation-cancel", OperationId = id }));
    }
    [Fact]
    public void MissingOrDuplicateFieldsNeverAuthorizeResumeOrNormalStatus()
    {
        var registry=new OperationRegistry(root);var id=Guid.NewGuid().ToString("N");
        using(var operation=registry.Begin(id,owner,Release)){operation.Finish(true);}
        var path=Path.Combine(root,id+".json");var original=File.ReadAllText(path);
        File.WriteAllText(path,original.Replace("\"command\": \"update\"","\"command\": null"));
        Assert.Throws<InvalidDataException>(()=>registry.Inspect(id,owner));
        File.WriteAllText(path,original.Replace("\"schemaVersion\": 1","\"schemaVersion\": 1, \"schemaVersion\": 1"));
        Assert.Throws<InvalidDataException>(()=>registry.Inspect(id,owner));
    }
    [Fact]
    public async Task ReadersDoNotBlockAtomicCompletionReplacement()
    {
        var registry=new OperationRegistry(root);var id=Guid.NewGuid().ToString("N");using var operation=registry.Begin(id,owner,Release);
        operation.Bind(Release,new string('a',64));
        Assert.Throws<InvalidDataException>(()=>operation.Bind(Release,new string('b',64)));
        using var stop=new CancellationTokenSource();
        var reader=Task.Run(()=>{while(!stop.IsCancellationRequested)registry.Inspect(id,owner);});
        try{for(var i=0;i<50;i++)operation.Phase(i%2==0?"Downloading":"Applying");operation.Finish(true);}
        finally{stop.Cancel();await reader;}
        Assert.Equal("Completed",registry.Inspect(id,owner).Phase);
    }
    [Fact]
    public void ExplicitDiscardArchivesHistoryAndRestoresCapacityWithoutReusingIds()
    {
        var registry=new OperationRegistry(root){RecordLimit=1};var first=Guid.NewGuid().ToString("N");
        using(var operation=registry.Begin(first,owner,Release)){operation.Finish(true);}
        Assert.Throws<IOException>(()=>registry.Begin(Guid.NewGuid().ToString("N"),owner,Release));
        registry.Discard(first,owner);Assert.Equal("Discarded",registry.Inspect(first,owner).Phase);
        Assert.Throws<InvalidOperationException>(()=>registry.Begin(first,owner,Release));
        using var next=registry.Begin(Guid.NewGuid().ToString("N"),owner,Release);
        Assert.Throws<InvalidOperationException>(()=>registry.Discard(next.Status.Id,owner));
    }

    [Theory]
    [InlineData("Pending")]
    [InlineData("Downloading")]
    [InlineData("Applying")]
    [InlineData("Cancelling")]
    [InlineData("Cancelled")]
    [InlineData("Failed")]
    [InlineData("Completed")]
    [InlineData("Discarded")]
    public void RelocationReportsOnlyAuthorizedRecordsAndHonorsLiveLocks(string phase)
    {
        var registry = new OperationRegistry(root);
        var id = Guid.NewGuid().ToString("N");
        using (var operation = registry.Begin(id, owner, Release))
        {
            operation.Phase(phase);
            var running = Assert.Throws<RelocationBlockedException>(() => registry.RequireRelocationIdle(Release, owner));
            Assert.Equal(RelocationBlock.Running, running.Reason);
            Assert.Equal(phase, running.RecordedPhase);
            Assert.Equal(id, running.Operation?.Id);
            Assert.Null(Assert.Throws<RelocationBlockedException>(() =>
                registry.RequireRelocationIdle(Release, owner with { Session = "other" })).Operation);
        }
        registry.RequireRelocationIdle(Release with { Version = "1.1.0" }, owner);
        if (phase is "Completed" or "Discarded")
        {
            registry.RequireRelocationIdle(Release, owner);
            return;
        }
        var inactive = Assert.Throws<RelocationBlockedException>(() => registry.RequireRelocationIdle(Release, owner));
        Assert.Equal(phase == "Failed" ? RelocationBlock.Failed : RelocationBlock.Interrupted, inactive.Reason);
        Assert.Equal(phase, inactive.RecordedPhase);
        Assert.Equal(registry.Inspect(id, owner), inactive.Operation);
    }

    [Fact]
    public async Task RelocationRecoveryChecksSnapshotAndArchivesOnlyAfterSuccessfulResumeOrExplicitDiscard()
    {
        var registry = new OperationRegistry(root);
        var id = Guid.NewGuid().ToString("N");
        using (var operation = registry.Begin(id, owner, Release)) operation.Finish(false, failed: true);
        var expected = registry.Inspect(id, owner);
        var path = Path.Combine(root, id + ".json");
        var original = await File.ReadAllBytesAsync(path);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            registry.ResolveRelocationRecordAsync(expected with { UpdatedAtUtc = "" }, owner, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            registry.ResolveRelocationRecordAsync(expected with { Selection = Release with { Channel = "beta" } }, owner, null));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            registry.ResolveRelocationRecordAsync(expected, owner with { Owner = "other" }, null));
        await Assert.ThrowsAsync<IOException>(() => registry.ResolveRelocationRecordAsync(expected, owner,
            () => throw new IOException("Synthetic resume failure")));
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        await registry.ResolveRelocationRecordAsync(expected, owner, () =>
        {
            Assert.Equal(RelocationBlock.Running, Assert.Throws<RelocationBlockedException>(() =>
                registry.RequireRelocationIdle(Release, owner)).Reason);
            return Task.CompletedTask;
        });
        Assert.False(File.Exists(path));
        Assert.Equal("Discarded", registry.Inspect(id, owner).Phase);

        var cancelled = Guid.NewGuid().ToString("N");
        using (var operation = registry.Begin(cancelled, owner, Release)) operation.Phase("Cancelled");
        await registry.ResolveRelocationRecordAsync(registry.Inspect(cancelled, owner), owner, null);
        Assert.Equal("Discarded", registry.Inspect(cancelled, owner).Phase);
        registry.RequireRelocationIdle(Release, owner);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedArchiveMovePreservesOriginalRecordAndKeepsRelocationBlocked(bool relocation)
    {
        var registry = new OperationRegistry(root);
        var id = Guid.NewGuid().ToString("N");
        using (var operation = registry.Begin(id, owner, Release)) operation.Finish(false, failed: true);
        var expected = registry.Inspect(id, owner);
        var path = Path.Combine(root, id + ".json");
        var archive = Directory.CreateDirectory(Path.Combine(root, "archive", id + ".json")).FullName;
        var bytes = await File.ReadAllBytesAsync(path);
        Task DiscardAsync() => relocation ? registry.ResolveRelocationRecordAsync(expected, owner, null)
            : Task.FromResult(registry.Discard(id, owner));

        await Assert.ThrowsAnyAsync<IOException>(DiscardAsync);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        Assert.Equal(expected, registry.Inspect(id, owner));
        Assert.Equal(RelocationBlock.Failed,
            Assert.Throws<RelocationBlockedException>(() => registry.RequireRelocationIdle(Release)).Reason);

        Directory.Delete(archive);
        await DiscardAsync();
        Assert.False(File.Exists(path));
        Assert.Equal("Discarded", registry.Inspect(id, owner).Phase);
        // The 1.1.1 registry reads the archive record's phase directly.
        Assert.Equal(expected with { Phase = "Discarded" }, await JsonFiles.ReadAsync<OperationStatus>(archive));
        Assert.Throws<InvalidOperationException>(() => new OperationRegistry(root).Save(expected));
        Assert.False(File.Exists(path));
        registry.RequireRelocationIdle(Release);
    }

    [Fact]
    public async Task DiscardKeepsTheLiveRecordAuthoritativeUntilRemovalSucceeds()
    {
        var registry = new OperationRegistry(root);
        var id = Guid.NewGuid().ToString("N");
        using (var operation = registry.Begin(id, owner, Release)) operation.Finish(false, failed: true);
        var expected = registry.Inspect(id, owner);
        var path = Path.Combine(root, id + ".json");
        var archive = Path.Combine(root, "archive", id + ".json");
        var original = await File.ReadAllBytesAsync(path);
        if (OperatingSystem.IsWindows())
        {
            using (var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var error = Record.Exception(() => registry.Discard(id, owner));
                Assert.True(error is IOException or UnauthorizedAccessException);
                Assert.Equal(original, await File.ReadAllBytesAsync(path));
                Assert.False(File.Exists(archive));
                Assert.Equal(expected, registry.Inspect(id, owner));
            }
        }

        // An interrupted discard may have published the archive before removing the live record.
        var discarded = expected with { Phase = "Discarded" };
        await JsonFiles.WriteAsync(archive, discarded, overwrite: false);
        Assert.Equal(expected, registry.Inspect(id, owner));
        Assert.Equal(RelocationBlock.Failed,
            Assert.Throws<RelocationBlockedException>(() => registry.RequireRelocationIdle(Release)).Reason);
        Assert.Equal(discarded, registry.Discard(id, owner));
        Assert.False(File.Exists(path));
        Assert.Equal(discarded, await JsonFiles.ReadAsync<OperationStatus>(archive));
        registry.RequireRelocationIdle(Release);
    }
}
