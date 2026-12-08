using Xunit;

namespace UeDtLauncher.Tests;

public sealed class RuntimeStoreTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "uedt-runtime-store-" + Guid.NewGuid().ToString("N"));
    private readonly LauncherConfig config;
    public RuntimeStoreTests()
    {
        config = new() { StateRootDir=Path.Combine(root,"state"), InstallDir=Path.Combine(root,"app"), InstallStatePath=Path.Combine(root,"state","install.json"), InstalledManifestPath=Path.Combine(root,"state","manifest.json"), AppPidPath=Path.Combine(root,"state","app.pid"), ProjectId="demo" };
    }
    [Fact]
    public void FreshInstallIsQuiescent_LegacyIsUnknown_AndLeasePreservesLockInode()
    {
        Assert.Equal(RuntimeState.Quiescent, RuntimeStore.Observe(config).State);
        using (InstallationMutationLease.Acquire(config)) { }
        Assert.True(File.Exists(LauncherPaths.UpdateLockPath(config)));
        Assert.Equal(RuntimeState.Quiescent, RuntimeStore.Observe(config).State);
        File.Delete(RuntimeStore.RecordPath(config));
        File.WriteAllText(config.AppPidPath, "{}");
        Assert.Equal(RuntimeState.Unknown, RuntimeStore.Observe(config).State);
        Assert.Throws<RuntimeBlockedException>(() => InstallationMutationLease.Acquire(config));
    }
    [Fact]
    public async Task TicketAndPeerAreBound_AndRunningBlocksMutationUntilCompletion()
    {
        using (InstallationMutationLease.Acquire(config)) { }
        Directory.CreateDirectory(config.InstallDir); File.WriteAllText(Path.Combine(config.InstallDir,"game.exe"), "fixture");
        await JsonFiles.WriteAsync(config.InstalledManifestPath, new LauncherManifest { AppId="demo", Version="1", Platform=config.TargetPlatform, EntryPoint="game.exe", Files=[new() { Path="game.exe",Size=7,Sha256=new string('a',64) }] });
        var identity = RuntimeIdentities.Current();
        var ticket = RuntimeStore.Begin(config, identity, identity.Executable);
        Assert.Equal(RuntimeState.LaunchPending, RuntimeStore.Observe(config).State);
        Assert.Throws<RuntimeBlockedException>(() => InstallationMutationLease.Acquire(config));
        Assert.Throws<UnauthorizedAccessException>(() => RuntimeStore.Attach(config, ticket with { Token=new string('0',64) }, identity, identity.Executable));
        Assert.Throws<UnauthorizedAccessException>(() => RuntimeStore.Attach(config, ticket, identity with { Owner="wrong" }, identity.Executable));
        var expectedHost = identity.Executable;
        if (OperatingSystem.IsWindows())
        {
            var copy = Path.Combine(config.InstallDir, "runtime-host-copy.exe");
            File.Copy(identity.Executable, copy);
            Assert.Throws<UnauthorizedAccessException>(() => RuntimeStore.Attach(config, ticket, identity, copy));
            expectedHost = @"\\?\" + identity.Executable;
            Assert.False(SafePath.FileSystemComparer.Equals(Path.GetFullPath(expectedHost), identity.Executable));
        }
        _ = RuntimeStore.Attach(config, ticket, identity, expectedHost);
        Assert.Throws<InvalidOperationException>(() => RuntimeStore.Report(config,ticket,identity,true));
        RuntimeStore.Report(config,ticket,identity,false,123);
        Assert.Equal(RuntimeState.Running, RuntimeStore.Observe(config).State);
        Assert.Throws<RuntimeBlockedException>(() => InstallationMutationLease.Acquire(config));
        RuntimeStore.Report(config,ticket,identity,true);
        RuntimeStore.Report(config,ticket,identity,true); // same completion ACK replay is harmless
        using var lease = InstallationMutationLease.Acquire(config);
    }
    [Fact]
    public async Task ReusedPayloadPidDoesNotPreventRecovery()
    {
        using (InstallationMutationLease.Acquire(config)) { }
        Directory.CreateDirectory(config.InstallDir);
        File.WriteAllText(Path.Combine(config.InstallDir, "game.exe"), "fixture");
        await JsonFiles.WriteAsync(config.InstalledManifestPath, new LauncherManifest
        {
            AppId = "demo", Version = "1", Platform = config.TargetPlatform, EntryPoint = "game.exe",
            Files = [new() { Path = "game.exe", Size = 7, Sha256 = new string('a', 64) }]
        });
        var actor = RuntimeIdentities.Current();
        var captured = RuntimeIdentities.CapturePayloadStart(actor.Pid);
        Assert.Equal(actor.CreationId, captured.CreationId);

        foreach (var stamp in new[] { actor.CreationId + "-previous", null, actor.CreationId })
        {
            var ticket = RuntimeStore.Begin(config, actor, actor.Executable);
            RuntimeStore.Attach(config, ticket, actor, actor.Executable);
            RuntimeStore.Report(config, ticket, actor, completed: false, actor.Pid, stamp, payloadStartCaptured: true);
            RuntimeStore.Report(config, ticket, actor, completed: true);
            var record = RuntimeStore.Read(config)!;
            Assert.Equal(actor.Pid, record.PayloadPid);
            Assert.Equal(stamp, record.PayloadCreationId);
            if (stamp == actor.CreationId)
            {
                Assert.Equal(actor, record.PayloadIdentity);
                Assert.Equal("payload-still-running",
                    Assert.Throws<RuntimeBlockedException>(() => RuntimeStore.Recover(config, actor, true)).Observation.Code);
            }
            else
            {
                Assert.Null(record.PayloadIdentity);
                Assert.Equal("quiescent", RuntimeStore.Recover(config, actor, true).Code);
            }
        }
    }

    [Fact]
    public async Task LegacyPidReportKeepsRecoveryBlockedWhenTheHostDisappears()
    {
        using (InstallationMutationLease.Acquire(config)) { }
        Directory.CreateDirectory(config.InstallDir);
        File.WriteAllText(Path.Combine(config.InstallDir, "game.exe"), "fixture");
        await JsonFiles.WriteAsync(config.InstalledManifestPath, new LauncherManifest
        {
            AppId = "demo", Version = "1", Platform = config.TargetPlatform, EntryPoint = "game.exe",
            Files = [new() { Path = "game.exe", Size = 7, Sha256 = new string('a', 64) }]
        });
        var actor = RuntimeIdentities.Current();
        foreach (var pid in new[] { actor.Pid, int.MaxValue })
        {
            RuntimeStore.Initialize(config);
            var ticket = RuntimeStore.Begin(config, actor, actor.Executable);
            RuntimeStore.Attach(config, ticket, actor, actor.Executable);
            RuntimeStore.Report(config, ticket, actor, completed: false, payloadPid: pid);
            var record = RuntimeStore.Read(config)!;
            Assert.Equal(pid, record.PayloadPid);
            if (pid == actor.Pid)
            {
                Assert.Equal(actor.CreationId, record.PayloadCreationId);
                Assert.Equal(actor, record.PayloadIdentity);
            }
            else Assert.True(record.LegacyPayloadIdentityUnresolved);

            record.Host = actor with { CreationId = "exited-host" };
            RuntimeStore.Write(config, record);
            var blocked = Assert.Throws<RuntimeBlockedException>(() => RuntimeStore.Recover(config, actor, confirm: true));
            Assert.Equal(pid == actor.Pid ? "payload-still-running" : "payload-identity-unverified", blocked.Observation.Code);
            // Reset only this fixture's record to exercise a separate legacy report.
            File.Delete(RuntimeStore.RecordPath(config));
        }
    }

    [Fact]
    public async Task PayloadExecKeepsRecoveryBlockedUntilThePidIsReused()
    {
        using (InstallationMutationLease.Acquire(config)) { }
        Directory.CreateDirectory(config.InstallDir);
        File.WriteAllText(Path.Combine(config.InstallDir, "game.exe"), "fixture");
        await JsonFiles.WriteAsync(config.InstalledManifestPath, new LauncherManifest
        {
            AppId = "demo", Version = "1", Platform = config.TargetPlatform, EntryPoint = "game.exe",
            Files = [new() { Path = "game.exe", Size = 7, Sha256 = new string('a', 64) }]
        });
        var actor = RuntimeIdentities.Current();
        var release = Path.Combine(root, "exec-now");
        using var wrapper = OperatingSystem.IsLinux() ? System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            ArgumentList = { "-c", "while [ ! -f \"$1\" ]; do sleep 0.01; done; exec /bin/sleep 30", "wrapper", release }
        }) : null;
        try
        {
            var ticket = RuntimeStore.Begin(config, actor, actor.Executable);
            RuntimeStore.Attach(config, ticket, actor, actor.Executable);
            RuntimeStore.Report(config, ticket, actor, completed: false, payloadPid: wrapper?.Id ?? actor.Pid);
            var record = RuntimeStore.Read(config)!;
            var before = Assert.IsType<RuntimeIdentity>(record.PayloadIdentity);
            if (wrapper is not null)
            {
                File.WriteAllText(release, "");
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    try { return Path.GetFileName(RuntimeIdentities.Read(wrapper.Id).Executable) == "sleep"; }
                    catch (IOException) { return false; } // The procfs image link can be momentarily unavailable during exec.
                }, TimeSpan.FromSeconds(5)));
                var after = RuntimeIdentities.Read(wrapper.Id);
                Assert.Equal(before.Pid, after.Pid);
                Assert.Equal(before.CreationId, after.CreationId);
            }
            else
            {
                // Model a changed image on the Windows runner while retaining the actual OS creation stamp.
                record.PayloadIdentity = before with { Executable = Path.Combine(root, "original-wrapper.exe") };
            }

            record.Host = actor with { CreationId = "exited-host" };
            RuntimeStore.Write(config, record);
            Assert.Equal("payload-still-running",
                Assert.Throws<RuntimeBlockedException>(() => RuntimeStore.Recover(config, actor, confirm: true)).Observation.Code);

            // Retain the numeric PID of the live process but represent a prior lifetime.
            record.PayloadCreationId = before.CreationId + "-previous";
            record.PayloadIdentity = before with { CreationId = record.PayloadCreationId };
            RuntimeStore.Write(config, record);
            Assert.Equal("quiescent", RuntimeStore.Recover(config, actor, confirm: true).Code);
        }
        finally
        {
            if (wrapper is not null && !wrapper.HasExited)
            {
                wrapper.Kill();
                await wrapper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
        }
    }

    [Fact]
    public void InterruptedTransactionCannotLaunchBeforeRecovery()
    {
        using (InstallationMutationLease.Acquire(config)) { }
        File.WriteAllText(UpdateTransactionManager.JournalPath(config),"{}");
        var before=File.ReadAllBytes(RuntimeStore.RecordPath(config));
        var error=Assert.Throws<RuntimeBlockedException>(()=>RuntimeStore.Begin(config,RuntimeIdentities.Current(),Environment.ProcessPath!));
        Assert.Equal("installation-recovery-required",error.Observation.Code);
        Assert.Equal(before,File.ReadAllBytes(RuntimeStore.RecordPath(config)));
    }
    [Fact]
    public async Task AbortIsAttemptBoundAndCannotClearAnAttachedHost()
    {
        using(InstallationMutationLease.Acquire(config)){}
        Directory.CreateDirectory(config.InstallDir);File.WriteAllText(Path.Combine(config.InstallDir,"game.exe"),"fixture");
        await JsonFiles.WriteAsync(config.InstalledManifestPath,new LauncherManifest{AppId="demo",Version="1",Platform=config.TargetPlatform,EntryPoint="game.exe",Files=[new(){Path="game.exe",Size=7,Sha256=new string('a',64)}]});
        var peer=RuntimeIdentities.Current();var ticket=RuntimeStore.Begin(config,peer,peer.Executable);
        Assert.Throws<UnauthorizedAccessException>(()=>RuntimeStore.AbortBeforeStart(config,ticket,peer with{CreationId="different"}));
        RuntimeStore.AbortBeforeStart(config,ticket,peer);RuntimeStore.AbortBeforeStart(config,ticket,peer);
        Assert.Equal(RuntimeState.Quiescent,RuntimeStore.Observe(config).State);
        var next=RuntimeStore.Begin(config,peer,peer.Executable);RuntimeStore.Attach(config,next,peer,peer.Executable);
        Assert.Throws<UnauthorizedAccessException>(()=>RuntimeStore.AbortBeforeStart(config,next,peer));
        Assert.Equal(RuntimeState.LaunchPending,RuntimeStore.Observe(config).State);
    }
    [Fact]
    public void MissingOrReusedHostNeverMeansStopped()
    {
        using (InstallationMutationLease.Acquire(config)) { }
        var identity = RuntimeIdentities.Current() with { CreationId="not-this-process" };
        RuntimeStore.Write(config,RuntimeTestSupport.Active(config,RuntimeState.Running,identity));
        Assert.Equal(RuntimeState.Unknown,RuntimeStore.Observe(config).State);
        Assert.Throws<RuntimeBlockedException>(()=>InstallationMutationLease.Acquire(config));
        var record=RuntimeStore.Read(config)!; record.PayloadIdentity=RuntimeIdentities.Current(); RuntimeStore.Write(config,record);
        Assert.Throws<RuntimeBlockedException>(()=>RuntimeStore.Recover(config,RuntimeIdentities.Current(),true));
    }
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root,true); }
}
