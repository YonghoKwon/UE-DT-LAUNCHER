using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class PortableAppRemovalTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CommittedSwapIsFinalizedBeforeRemovingPreviousAndInstallingAgain(bool all, bool changeCurrentAfterApproval)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc");
        fixture.InstallSimpleApp(layout, "1.0.0");
        var first = layout.ReadInstallation(layout.Root)!;
        var payload = fixture.InstallSimpleApp(layout, "1.1.0");
        var second = layout.ReadInstallation(layout.Root)!;
        var journal = new SimpleFolderSwap.Journal(second.Stamp, second.Stamp, true, first.Stamp,
            false, null, Rollback: false, Committed: true);
        await JsonFiles.WriteAsync(layout.JournalPath, journal);

        var reader = Reader(fixture);
        var plan = reader.ReadAppRemoval("fixture", all ? null : layout.Previous, default);
        Assert.All(plan.Targets, target => Assert.Null(target.Block));
        Assert.Equal(journal, await JsonFiles.ReadAsync<SimpleFolderSwap.Journal>(layout.JournalPath));
        if (changeCurrentAfterApproval) await File.WriteAllTextAsync(payload, "changed after approval");
        Assert.Equal(changeCurrentAfterApproval, reader.ApplyAppRemoval(plan, includeData: false).Incomplete);
        _ = SimpleFolderSwap.Recover(layout);
        Assert.False(File.Exists(layout.JournalPath));
        Assert.False(Directory.Exists(layout.Previous));
        if (changeCurrentAfterApproval)
        {
            Assert.Equal("changed after approval", await File.ReadAllTextAsync(payload));
            await File.WriteAllTextAsync(payload, "1.1.0");
            var retry = reader.ReadAppRemoval("fixture", layout.Root, default);
            Assert.False(reader.ApplyAppRemoval(retry, includeData: false).Incomplete);
        }
        Assert.Equal(!all, File.Exists(payload));
        var latest = fixture.InstallSimpleApp(layout, "1.2.0");
        Assert.Equal("1.2.0", await File.ReadAllTextAsync(latest));
    }

    [Theory]
    [InlineData("current")]
    [InlineData("all")]
    [InlineData("uninstall")]
    public async Task InterruptedVersionedReinstallProtectsSourceUntilConfigurationActivatesTarget(string scope)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        fixture.AddSupportScript(WindowsPortableSupportFiles.Preparation);
        var payload = await fixture.AddApp();
        var source = Path.GetDirectoryName(payload)!;
        var target = new ReleaseSelection("fixture", "prod", "stable", "windows-x64", "2.0.0");
        var settings = fixture.Settings();
        var journal = Path.Combine(settings.StateRootDir, target.ReleaseId, "reinstall.json");
        var intent = new Gui.PortableInstallLocation.ReinstallIntent(Guid.NewGuid().ToString("N"),
            Path.Combine(fixture.Path, "new-location"), RuntimeStore.InstallationId(new LauncherConfig { InstallDir = source }), new string('a', 64));
        var reader = Reader(fixture);
        var path = scope == "current" ? source : null;
        var approved = reader.ReadAppRemoval("fixture", path, default);
        var approvedUninstall = fixture.Plan(apps: true);
        await JsonFiles.WriteAsync(journal, intent);

        AssertProtected();
        await JsonFiles.WriteAsync(journal, intent with { Verified = true });
        AssertProtected();

        PortableInstallLocations.Set(settings, target.ReleaseId, new(Path.Combine(intent.Root, target.ReleaseId), intent.Generation));
        await JsonFiles.WriteAsync(fixture.Configuration, settings);
        AssertSourceAvailable();
        var laterRoot = Path.Combine(fixture.Path, "later-location");
        var laterGeneration = Guid.NewGuid().ToString("N");
        PortableInstallLocations.Set(settings, target.ReleaseId, new(Path.Combine(laterRoot, target.ReleaseId), laterGeneration));
        await JsonFiles.WriteAsync(fixture.Configuration, settings);
        var successor = intent with
        {
            Root = laterRoot,
            Generation = laterGeneration,
            Verified = true,
            SourceId = RuntimeStore.InstallationId(new LauncherConfig { InstallDir = Path.Combine(intent.Root, target.ReleaseId) })
        };
        var successorPath = Path.Combine(Path.GetDirectoryName(journal)!, "loc", intent.Generation, "reinstall.json");
        await JsonFiles.WriteAsync(successorPath, successor);
        AssertSourceAvailable();
        Assert.True(File.Exists(journal));
        var old = await File.ReadAllTextAsync(journal);
        Assert.DoesNotContain("activated", old);

        PortableInstallLocations.Set(settings, target.ReleaseId,
            new(Path.Combine(fixture.Path, "unproven-location", target.ReleaseId), Guid.NewGuid().ToString("N")));
        await JsonFiles.WriteAsync(fixture.Configuration, settings);
        if (scope == "uninstall") Assert.Contains(fixture.Plan(apps: true).Blocks, block => block.Contains("완료 여부"));
        else
        {
            var reason = Assert.Single(reader.ReadAppRemoval("fixture", path, default).Targets).Block;
            Assert.Contains("완료 여부", reason);
            Assert.DoesNotContain("재설치를 마친", reason);
        }
        await JsonFiles.WriteAsync(journal, intent with { Verified = true, Activated = true });
        AssertSourceAvailable();

        void AssertSourceAvailable()
        {
            if (scope == "uninstall") Assert.Empty(fixture.Plan(apps: true).Blocks);
            else Assert.Null(Assert.Single(reader.ReadAppRemoval("fixture", path, default).Targets).Block);
        }

        void AssertProtected()
        {
            if (scope == "uninstall")
            {
                Assert.Contains(fixture.Plan(apps: true).Blocks, block => block.Contains("reinstall.json"));
                Assert.Throws<PortableUninstall.Refused>(() => fixture.Execute(approvedUninstall));
            }
            else
            {
                Assert.Contains("reinstall.json", Assert.Single(reader.ReadAppRemoval("fixture", path, default).Targets).Block);
                Assert.True(reader.ApplyAppRemoval(approved, includeData: true).Incomplete);
            }
            Assert.True(File.Exists(payload));
        }
    }

    [Theory]
    [InlineData(false, "재설치 기록 형식이 올바르지 않습니다")]
    [InlineData(true, "재설치 기록을 읽을 수 없습니다")]
    public async Task UnreadableOldReinstallJournalNamesBlockingFile(bool locked, string expectedReason)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        fixture.AddSupportScript(WindowsPortableSupportFiles.Preparation);
        var payload = await fixture.AddApp();
        var release = new ReleaseSelection("fixture", "prod", "stable", "windows-x64", "2.0.0");
        var releaseState = Path.GetFullPath(Path.Combine(fixture.Settings().StateRootDir, release.ReleaseId));
        var oldJournal = Path.Combine(releaseState, "loc", Guid.NewGuid().ToString("N"), "reinstall.json");
        var source = Path.GetDirectoryName(payload)!;
        var reader = Reader(fixture);
        var approved = reader.ReadAppRemoval("fixture", source, default);
        Assert.Null(Assert.Single(approved.Targets).Block);
        Directory.CreateDirectory(Path.GetDirectoryName(oldJournal)!);
        const string malformed = "{";
        await File.WriteAllTextAsync(oldJournal, malformed);

        using (locked ? File.Open(oldJournal, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null)
        {
            var block = Assert.Single(reader.ReadAppRemoval("fixture", source, default).Targets).Block;
            Assert.NotNull(block);
            Assert.True(reader.ApplyAppRemoval(approved, includeData: true).Incomplete);
            Assert.True(File.Exists(payload));
            Assert.Contains(oldJournal, block);
            Assert.Contains(expectedReason, block);
        }
        Assert.Equal(malformed, await File.ReadAllTextAsync(oldJournal));
    }

    public static IEnumerable<object[]> StoppedOperationCases() =>
        from phase in new[] { "Pending", "Downloading", "Applying", "Cancelling", "Cancelled", "Failed", "Completed" }
        from laterInstall in new[] { false, true }
        from differentSession in new[] { false, true }
        from scope in new[] { "current", "previous", "all" }
        select new object[] { phase, laterInstall, differentSession, scope };

    public static IEnumerable<object[]> StoppedOperationTopologyCases() =>
        from topology in new[] { "short", "versioned" }
        from phase in new[] { "Cancelled", "Downloading", "Completed" }
        from scope in new[] { "current", "previous", "all" }
        select new object[] { topology, phase, scope };

    [Theory]
    [MemberData(nameof(StoppedOperationTopologyCases))]
    public async Task StoppedOperationHistoryAllowsRemovalInShortAndVersionedLayouts(string topology, string phase, string scope)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        string current;
        string previous;
        if (topology == "short")
        {
            var settings = fixture.Settings();
            settings.PortableShortInstallRoot = Path.Combine(fixture.Path, "short-apps");
            await JsonFiles.WriteAsync(fixture.Configuration, settings);
            var layout = SimpleInstallLayout.Find(settings, "fixture", "windows-x64")!;
            Assert.True(layout.IsShort);
            fixture.InstallSimpleApp(layout, "1.0.0");
            current = fixture.InstallSimpleApp(layout, "1.1.0");
            previous = Path.Combine(layout.Previous, Path.GetFileName(current));
        }
        else
        {
            current = await fixture.AddApp();
            var backup = Directory.CreateDirectory(Path.Combine(fixture.Metadata, "backups", "20000101000001")).FullName;
            previous = Path.Combine(backup, Path.GetFileName(current));
            File.Copy(current, previous);
            await BackupManager.WriteBackupMetadataAsync(backup, new BackupInfo
                { PreviousVersion = "1.0.0", NewVersion = "1.0.0", AddedPaths = [] },
                Path.Combine(fixture.Metadata, "installed-manifest.json"), Path.Combine(fixture.Metadata, "install-state.json"),
                default, includeInventoryDigest: true);
        }
        var version = topology == "short" && scope != "previous" ? "1.1.0" : "1.0.0";
        var selection = new ReleaseSelection("fixture", "prod", "stable", "windows-x64", version);
        var registry = new OperationRegistry(Path.Combine(fixture.Settings().StateRootDir, "operations"));
        var owner = RuntimeIdentities.Current() with { Session = "987654" };
        var id = Guid.NewGuid().ToString("N");
        using (var operation = registry.Begin(id, owner, selection)) operation.Phase(phase);
        var path = scope switch { "current" => Path.GetDirectoryName(current), "previous" => Path.GetDirectoryName(previous), _ => null };
        var reader = Reader(fixture);
        var plan = reader.ReadAppRemoval("fixture", path, default);
        Assert.Equal(scope == "all" ? 2 : 1, plan.Targets.Length);
        Assert.All(plan.Targets, target => Assert.Null(target.Block));
        Assert.False(reader.ApplyAppRemoval(plan, includeData: false).Incomplete);
        Assert.Equal(scope == "previous", File.Exists(current));
        Assert.Equal(scope == "current", File.Exists(previous));
        Assert.Equal(phase == "Downloading" ? "Interrupted" : phase, registry.Inspect(id, owner).Phase);
    }

    [Theory]
    [MemberData(nameof(StoppedOperationCases))]
    public async Task StoppedOperationHistoryDoesNotBlockAppRemoval(string phase, bool laterInstall,
        bool differentSession, string scope)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc");
        if (!laterInstall) InstallVersions();
        var registry = new OperationRegistry(Path.Combine(fixture.Settings().StateRootDir, "operations"));
        var owner = RuntimeIdentities.Current() with { Administrator = false };
        var writer = differentSession ? owner with { Session = "987654" } : owner;
        var version = scope == "previous" ? "1.0.0" : "1.1.0";
        var selection = new ReleaseSelection("fixture", "prod", "stable", "windows-x64", version);
        var id = Guid.NewGuid().ToString("N");
        using (var operation = registry.Begin(id, writer, selection)) operation.Phase(phase);
        if (laterInstall)
        {
            using var success = registry.Begin(Guid.NewGuid().ToString("N"), owner, selection);
            InstallVersions();
            success.Finish(committed: true);
        }

        var path = scope switch { "current" => layout.Root, "previous" => layout.Previous, _ => null };
        var plan = Reader(fixture).ReadAppRemoval("fixture", path, default);
        Assert.Equal(scope == "all" ? 2 : 1, plan.Targets.Length);
        Assert.All(plan.Targets, target => Assert.Null(target.Block));
        Assert.False(Reader(fixture).ApplyAppRemoval(plan, includeData: false).Incomplete);
        const string payload = "isolated-app-fixture.exe";
        Assert.Equal(scope == "previous", File.Exists(Path.Combine(layout.Root, payload)));
        Assert.Equal(scope == "current", File.Exists(Path.Combine(layout.Previous, payload)));
        var unchanged = registry.Inspect(id, writer);
        Assert.Equal(phase is "Pending" or "Downloading" or "Applying" or "Cancelling" ? "Interrupted" : phase,
            unchanged.Phase);

        void InstallVersions()
        {
            fixture.InstallSimpleApp(layout, "1.0.0");
            fixture.InstallSimpleApp(layout, "1.1.0");
        }
    }

    [Fact]
    public async Task BomConfigurationSupportsInventoryAppRemovalAndLauncherRemoval()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        fixture.AddSupportScript(WindowsPortableSupportFiles.Preparation);
        var payload = await fixture.AddApp();
        var app = Path.GetDirectoryName(payload)!;
        var json = await File.ReadAllTextAsync(fixture.Configuration);
        await File.WriteAllTextAsync(fixture.Configuration, json, new System.Text.UTF8Encoding(true));
        Assert.Single(InstalledAppInventory.Read(fixture.Configuration).Folders);

        var plan = Reader(fixture).ReadAppRemoval("fixture", app, default);
        await File.WriteAllTextAsync(fixture.Configuration, json, new System.Text.UTF8Encoding(false));
        Assert.Throws<PortableUninstall.Refused>(() => Reader(fixture).ApplyAppRemoval(plan, includeData: false));
        Assert.True(File.Exists(payload));
        await File.WriteAllTextAsync(fixture.Configuration, json, new System.Text.UTF8Encoding(true));
        plan = Reader(fixture).ReadAppRemoval("fixture", app, default);
        Assert.False(Reader(fixture).ApplyAppRemoval(plan, includeData: false).Incomplete);
        Assert.False(File.Exists(payload));

        var uninstall = fixture.Plan();
        Assert.Empty(uninstall.Blocks);
        await File.WriteAllTextAsync(fixture.Configuration, json, new System.Text.UTF8Encoding(false));
        Assert.Throws<PortableUninstall.Refused>(() => fixture.Execute(uninstall));
        Assert.True(File.Exists(fixture.Configuration));
        await File.WriteAllTextAsync(fixture.Configuration, json, new System.Text.UTF8Encoding(true));
        uninstall = fixture.Plan();
        Assert.Equal(0, fixture.Execute(uninstall));
        Assert.False(File.Exists(fixture.Configuration));
    }

    [Theory]
    [InlineData("current", "operation")]
    [InlineData("previous", "operation")]
    [InlineData("all", "operation")]
    [InlineData("current", "swap.json")]
    [InlineData("previous", "swap.json")]
    [InlineData("all", "swap.json")]
    [InlineData("current", "transaction.json")]
    [InlineData("previous", "transaction.json")]
    [InlineData("all", "transaction.json")]
    [InlineData("current", "reinstall.json")]
    [InlineData("previous", "reinstall.json")]
    [InlineData("all", "reinstall.json")]
    public async Task LiveWorkAndRecoveryKeepFilesInEveryRemovalScope(string scope, string work)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc");
        fixture.InstallSimpleApp(layout, "1.0.0");
        var current = fixture.InstallSimpleApp(layout, "1.1.0");
        var previous = Path.Combine(layout.Previous, Path.GetFileName(current));
        var path = scope switch { "current" => layout.Root, "previous" => layout.Previous, _ => null };
        var reader = Reader(fixture);
        var approved = reader.ReadAppRemoval("fixture", path, default);
        var id = Guid.NewGuid().ToString("N");
        var registry = new OperationRegistry(Path.Combine(fixture.Settings().StateRootDir, "operations"));
        var selection = new ReleaseSelection("fixture", "prod", "stable", "windows-x64", "1.1.0");
        using var operation = work == "operation" ? registry.Begin(id, RuntimeIdentities.Current(), selection, command: "repair") : null;
        operation?.Phase("Downloading");
        var journal = Path.Combine(layout.StateDirectory, work);
        switch (work)
        {
            case "swap.json":
                await JsonFiles.WriteAsync(journal, new SimpleFolderSwap.Journal(id, id, true,
                    layout.ReadInstallation(layout.Root)!.Stamp, true, layout.ReadInstallation(layout.Previous)!.Stamp,
                    Rollback: false, Committed: false));
                break;
            case "transaction.json":
                await JsonFiles.WriteAsync(journal, new UpdateTransactionJournal { Status = UpdateTransactionStatus.Applying });
                break;
            case "reinstall.json":
                await JsonFiles.WriteAsync(journal, new Gui.PortableInstallLocation.ReinstallIntent(id, layout.Root, "source", new string('A', 64)));
                break;
        }
        var content = operation is null ? await File.ReadAllBytesAsync(journal) : null;
        var blocked = reader.ReadAppRemoval("fixture", path, default);
        Assert.Equal(approved.Targets.Length, blocked.Targets.Length);
        Assert.All(blocked.Targets, target =>
        {
            Assert.Contains(operation is null ? work : id, target.Block);
            Assert.Contains("단계", target.Block);
            Assert.Contains("시각", target.Block);
        });
        Assert.True(reader.ApplyAppRemoval(approved, includeData: true).Incomplete);
        Assert.Equal("1.1.0", await File.ReadAllTextAsync(current));
        Assert.Equal("1.0.0", await File.ReadAllTextAsync(previous));
        if (content is not null) Assert.Equal(content, await File.ReadAllBytesAsync(journal));
    }

    [Fact]
    public async Task CurrentUsersAppOnInheritedModifyAclCanBeRemoved()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var install = Directory.CreateDirectory(fixture.Settings().InstallDir);
        var security = install.GetAccessControl();
        security.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        install.SetAccessControl(security);
        var payload = await fixture.AddApp();
        var app = Path.GetDirectoryName(payload)!;
        PortableUninstallTests.Fixture.SetCurrentOwner(app, payload);
        var inheritedModify = false;
        foreach (FileSystemAccessRule rule in new DirectoryInfo(app).GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)))
            inheritedModify |= rule.IsInherited && rule.IdentityReference is SecurityIdentifier sid &&
                sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid) &&
                (rule.FileSystemRights & FileSystemRights.Modify) == FileSystemRights.Modify;
        Assert.True(inheritedModify);
        var strict = Assert.Throws<LauncherUpdateDirectoryAccessException>(() => PortableUninstallFiles.DirectoryIdentity(app));
        Assert.Equal("Untrusted write access.", strict.InnerException?.Message);
        var target = Assert.Single(Reader(fixture).ReadAppRemoval("fixture", app, default).Targets);
        Assert.True(target.Block is null, $"Removal: {target.Block}\nStrict directory probe: {strict}");
        Assert.True(Assert.Single(target.Items, item => item.Path == payload).Selected(false));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DefaultKeepsChangedAndUserFilesAndOptInDeletesOnlyConfirmedFiles(bool includeData)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var payload = await fixture.AddApp();
        var root = Path.GetDirectoryName(payload)!;
        var changed = Path.Combine(root, "changed.ini");
        File.WriteAllText(changed, "original");
        await fixture.AddManagedPaths(root, changed);
        File.WriteAllText(changed, "new settings");
        var data = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Saved")).FullName, "user.log");
        File.WriteAllText(data, "user log");
        var configured = await File.ReadAllBytesAsync(fixture.Configuration);

        var plan = Reader(fixture).ReadAppRemoval("fixture", root, default);
        var target = Assert.Single(plan.Targets);
        Assert.Null(target.Block);
        Assert.Contains(target.Items, item => item.Path == changed && item.Changed && item.Optional);
        Assert.Contains(target.Items, item => item.Path == data && item.Optional && item.File is not null);
        var late = Path.Combine(root, "late.txt");
        if (includeData) File.WriteAllText(late, "after confirmation");
        var result = Reader(fixture).ApplyAppRemoval(plan, includeData);

        Assert.False(File.Exists(payload));
        Assert.Equal(!includeData, File.Exists(changed));
        Assert.Equal(!includeData, File.Exists(data));
        Assert.Equal(configured, await File.ReadAllBytesAsync(fixture.Configuration));
        if (includeData)
        {
            Assert.True(result.Incomplete);
            Assert.Equal("after confirmation", File.ReadAllText(late));
            var retry = Reader(fixture).ReadAppRemoval("fixture", root, default);
            Assert.False(Reader(fixture).ApplyAppRemoval(retry, includeData: true).Incomplete);
            Assert.False(File.Exists(late));
        }
        else Assert.False(result.Incomplete);
        Assert.False(File.Exists(Path.Combine(fixture.Metadata, "install-state.json")));
        Assert.False(File.Exists(Path.Combine(fixture.Metadata, "installed-manifest.json")));
    }

    [Fact]
    public async Task LockedPayloadCanResumeAndDoesNotAppearInstalledAfterRestart()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var payload = await fixture.AddApp();
        var root = Path.GetDirectoryName(payload)!;
        var locked = Path.Combine(root, "locked.bin");
        File.WriteAllText(locked, "managed content");
        await fixture.AddManagedPaths(root, locked);
        var config = fixture.Settings();
        config.InstallDir = root;
        config.InstalledManifestPath = Path.Combine(fixture.Metadata, "installed-manifest.json");
        config.InstallStatePath = Path.Combine(fixture.Metadata, "install-state.json");
        var manifest = await JsonFiles.ReadAsync<LauncherManifest>(config.InstalledManifestPath);

        var plan = Reader(fixture).ReadAppRemoval("fixture", root, default);
        using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = Reader(fixture).ApplyAppRemoval(plan, includeData: false);
            Assert.True(result.Incomplete);
            Assert.Contains(result.Remaining, item => item.Path == locked);
        }
        Assert.False(File.Exists(payload));
        Assert.False((await ManagedProjectStatusInspector.InspectAsync(config, manifest)).IsInstalled);
        Assert.Throws<InvalidOperationException>(() => InstalledAppRemovalState.RequireFinished(config));
        Assert.True(Assert.Single(InstalledAppInventory.Read(fixture.Configuration).Folders).RemovalPending);

        var retry = Reader(fixture).ReadAppRemoval("fixture", root, default);
        Assert.False(Reader(fixture).ApplyAppRemoval(retry, includeData: false).Incomplete);
        Assert.False(File.Exists(locked));
        Assert.True(InstalledAppRemovalState.Reinstalling(config));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviousSimpleRemovalKeepsCurrentAndReinstallCollisionNamesItsFile(bool inheritedModify)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc", "dev",
            inheritedModify ? Path.Combine(AppRemovalAclTests.InstallParentWithInheritedModify(fixture.Path), "simple-app") : null);
        _ = fixture.InstallSimpleApp(layout, "1.0.0", "dev");
        var payload = fixture.InstallSimpleApp(layout, "1.1.0", "dev");
        var config = await JsonFiles.ReadAsync<LauncherConfig>(fixture.Configuration);
        config.SimpleLayout = layout;
        config.InstallDir = layout.Root;
        config.InstallStatePath = SimpleInstallLayout.StatePath(layout.Root);
        config.InstalledManifestPath = SimpleInstallLayout.ManifestPath(layout.Root);
        var manifest = await JsonFiles.ReadAsync<LauncherManifest>(config.InstalledManifestPath);
        var selection = new ReleaseSelection("fixture", "dev", "stable", "windows-x64", "1.1.0");
        config.SelectedRelease = selection;

        var previous = Reader(fixture).ReadAppRemoval("fixture", layout.Previous, default);
        Assert.Null(Assert.Single(previous.Targets).Block);
        var previousUserFile = Path.Combine(layout.Previous, "old-settings.ini");
        File.WriteAllText(previousUserFile, "old configuration");
        previous = Reader(fixture).ReadAppRemoval("fixture", layout.Previous, default);
        var removedPrevious = Reader(fixture).ApplyAppRemoval(previous, includeData: false);
        Assert.False(removedPrevious.Incomplete);
        var preserved = Assert.Single(removedPrevious.Folders);
        Assert.Equal(Assert.Single(previous.Targets).PreservedPath, preserved);
        Assert.NotEqual(layout.Previous, preserved);
        Assert.Equal("old configuration", File.ReadAllText(Path.Combine(preserved, "old-settings.ini")));
        Assert.False(Directory.Exists(layout.Previous));
        Assert.Equal(selection, layout.ReadInstallation(layout.Root)?.Release);
        Assert.Null(SimpleFolderRollback.Preview(config, layout));
        Assert.Equal("1.1.0", await File.ReadAllTextAsync(payload));

        var original = await File.ReadAllBytesAsync(payload);
        await File.WriteAllTextAsync(payload, "changed file");
        var current = Reader(fixture).ReadAppRemoval("fixture", layout.Root, default);
        Assert.False(Reader(fixture).ApplyAppRemoval(current, includeData: false).Incomplete);
        Assert.Null(layout.ReadInstallation(layout.Root));
        Assert.Equal(layout.Root, SimpleInstallLayout.Find(await JsonFiles.ReadAsync<LauncherConfig>(fixture.Configuration),
            "fixture", "windows-x64")?.Root);
        var conflict = await Assert.ThrowsAsync<RetainedAppFilesConflict>(() =>
            InstalledAppRemovalState.CheckReinstallFilesAsync(config, manifest, default));
        Assert.Equal(payload, Assert.Single(conflict.Paths));

        // Exercise the real launcher engine with a signed response and count payload requests.
        config = await JsonFiles.ReadAsync<LauncherConfig>(fixture.Configuration);
        LauncherPaths.ResolveInPlace(config, fixture.Configuration);
        VersionedReleasePaths.Bind(config, selection);
        config.CatalogAuthenticated = true;
        config.LaunchAfterUpdate = false;
        config.Security.RequireHttps = false;
        config.Security.CredentialName = null;
        config.ManifestPublicKeyPath = Path.Combine(fixture.Path, "verify.pem");
        config.RequireSignedManifests = true;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        await using var server = builder.Build();
        server.Urls.Add("http://127.0.0.1:0");
        var signed = "";
        var signature = "";
        var downloads = 0;
        server.MapGet("/manifest", () => signed);
        server.MapGet("/signature", () => signature);
        server.MapGet("/isolated-app-fixture.exe", () =>
        {
            Interlocked.Increment(ref downloads);
            return Results.Bytes(original);
        });
        await server.StartAsync();
        manifest.BaseUrl = server.Urls.Single() + "/";
        config.ManifestUrl = manifest.BaseUrl + "manifest";
        config.ManifestSignatureUrl = manifest.BaseUrl + "signature";
        signed = JsonSerializer.Serialize(manifest, JsonFiles.Options);
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        File.WriteAllText(config.ManifestPublicKeyPath, signing.ExportSubjectPublicKeyInfoPem());
        signature = ManifestSignatureVerifier.Sign(signed, signing.ExportPkcs8PrivateKeyPem());
        using var engine = new LauncherEngine(config, echoToConsole: false);
        var beforeDownload = await Assert.ThrowsAsync<RetainedAppFilesConflict>(() => engine.RunAsync());
        Assert.Equal(payload, Assert.Single(beforeDownload.Paths));
        Assert.Equal(0, Volatile.Read(ref downloads));
        await File.WriteAllBytesAsync(payload, original);
        await InstalledAppRemovalState.CheckReinstallFilesAsync(config, manifest, default);
        File.Delete(payload);
        var user = Path.Combine(Directory.CreateDirectory(Path.Combine(layout.Root, "Saved")).FullName, "notes.log");
        File.WriteAllText(user, "preserve in place");
        await engine.RunAsync();
        Assert.Equal(1, Volatile.Read(ref downloads));
        Assert.Equal(original, await File.ReadAllBytesAsync(payload));
        Assert.Equal("preserve in place", File.ReadAllText(user));
        Assert.Equal(selection, layout.ReadInstallation(layout.Root)?.Release);
        if (inheritedModify)
        {
            var removeAll = Reader(fixture).ReadAppRemoval("fixture", selectedPath: null, default);
            Assert.False(Reader(fixture).ApplyAppRemoval(removeAll, includeData: true).Incomplete);
            Assert.False(Directory.Exists(layout.Root));
        }
    }

    [Fact]
    public async Task RetiredVersionedBackupIsRenamedAndDoesNotInterfereWithNextBackupOrRestore()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var payload = await fixture.AddApp(executableSource: Path.Combine(Environment.SystemDirectory, "cmd.exe"));
        var app = Path.GetDirectoryName(payload)!;
        var metadata = fixture.Metadata;
        var backupRoot = Path.Combine(metadata, "backups");
        var first = Path.Combine(backupRoot, "20000101000001");
        await Backup(first);
        File.WriteAllText(Path.Combine(first, "user.log"), "preserved data");
        var reader = Reader(fixture);
        var plan = reader.ReadAppRemoval("fixture", first, default);
        Assert.Null(Assert.Single(plan.Targets).Block);
        var destination = Directory.CreateDirectory(Assert.Single(plan.Targets).PreservedPath!).FullName;
        Assert.True(Reader(fixture).ApplyAppRemoval(plan, includeData: false).Incomplete);
        Assert.Equal("preserved data", File.ReadAllText(Path.Combine(first, "user.log")));
        Directory.Delete(destination);
        var retry = Reader(fixture).ReadAppRemoval("fixture", first, default);
        var preserved = Assert.Single(Reader(fixture).ApplyAppRemoval(retry, includeData: false).Folders);
        Assert.Contains(".preserved-", Path.GetFileName(preserved));
        Assert.False(Directory.Exists(first));
        Assert.Empty(BackupManager.List(backupRoot));
        Assert.Equal("preserved data", File.ReadAllText(Path.Combine(preserved, "user.log")));

        using (var running = Process.Start(new ProcessStartInfo(payload, "/d /c exit 0")
        { UseShellExecute = false, CreateNoWindow = true })!)
        {
            await running.WaitForExitAsync();
            Assert.Equal(0, running.ExitCode);
        }
        var config = fixture.Settings();
        config.SchemaVersion = 1;
        config.VersionedInstallRoot = config.InstallDir;
        config.InstallDir = app;
        config.BackupDir = backupRoot;
        config.StagingDir = Path.Combine(metadata, "staging");
        config.InstallStatePath = Path.Combine(metadata, "install-state.json");
        config.InstalledManifestPath = Path.Combine(metadata, "installed-manifest.json");
        config.AppPidPath = Path.Combine(metadata, "app.pid");
        config.LaunchAfterUpdate = false;
        config.ManifestUrl = "https://updates.example.com/manifest.json";
        config.SelectedRelease = new("fixture", "prod", "stable", "windows-x64", "1.0.0");
        RuntimeStore.Initialize(config);
        var originalHash = await Hashing.Sha256FileAsync(payload);
        var updated = await JsonFiles.ReadAsync<LauncherManifest>(config.InstalledManifestPath);
        var updatedBytes = "updated application payload"u8.ToArray();
        var file = Assert.Single(updated.Files);
        file.Url = "https://updates.example.com/files/" + file.Path;
        file.Size = updatedBytes.Length;
        file.Sha256 = Convert.ToHexString(SHA256.HashData(updatedBytes));
        using var transport = new ClientPerformanceTests.PayloadHandler(updated, new() { [file.Path] = updatedBytes });
        using var http = new HttpClient(transport);
        using var engine = new LauncherEngine(config, null, null, echoToConsole: false, httpClient: http);
        await engine.RunAsync();
        Assert.Equal(updatedBytes, await File.ReadAllBytesAsync(payload));
        var second = Assert.Single(BackupManager.List(backupRoot));
        Assert.True(await BackupManager.RestoreSelectionAsync(config, Path.GetFileName(second.BackupRoot)));
        Assert.Equal(originalHash, await Hashing.Sha256FileAsync(payload));
        BackupManager.Prune(backupRoot, 0);
        Assert.Equal("preserved data", File.ReadAllText(Path.Combine(preserved, "user.log")));

        async Task Backup(string folder)
        {
            Directory.CreateDirectory(folder);
            File.Copy(payload, Path.Combine(folder, Path.GetFileName(payload)));
            await BackupManager.WriteBackupMetadataAsync(folder, new BackupInfo
            { PreviousVersion = "1.0.0", NewVersion = "1.0.0", AddedPaths = [] },
                Path.Combine(metadata, "installed-manifest.json"), Path.Combine(metadata, "install-state.json"),
                default, includeInventoryDigest: true);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SeparatelyConfiguredRegistrationBlocksBothScopesAtPreviewAndApply(bool all, bool logInsideApp)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var payload = await fixture.AddApp();
        var app = Path.GetDirectoryName(payload)!;
        var selection = all ? null : app;
        var approved = Reader(fixture).ReadAppRemoval("fixture", selection, default);
        Assert.Null(Assert.Single(approved.Targets).Block);

        var otherRoot = Path.Combine(fixture.Path, "other-registration");
        var other = fixture.Settings();
        other.InstallDir = Path.Combine(otherRoot, "apps");
        other.StateRootDir = Path.Combine(otherRoot, "state");
        other.LogDir = logInsideApp ? Path.Combine(app, "other-logs") : Path.Combine(otherRoot, "logs");
        if (!logInsideApp)
            other.PortableInstallLayouts = new()
            {
                [PortableInstallLocations.ShortKey("fixture", "prod", "stable", "windows-x64")] = fixture.Settings().InstallDir
            };
        var otherConfiguration = Path.Combine(Path.GetDirectoryName(fixture.Configuration)!, "other-config.json");
        await JsonFiles.WriteAsync(otherConfiguration, other);
        var blocked = Reader(fixture).ReadAppRemoval("fixture", selection, default);
        Assert.Contains("공유", Assert.Single(blocked.Targets).Block);
        Assert.True(Reader(fixture).ApplyAppRemoval(approved, includeData: true).Incomplete);
        Assert.True(File.Exists(payload));
        Assert.True(File.Exists(Path.Combine(fixture.Metadata, "install-state.json")));
        Assert.True(File.Exists(otherConfiguration));
    }

    [Fact]
    public async Task SimpleRecordDirectoryFailureKeepsTheSameRemovalRetryable()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc");
        var payload = fixture.InstallSimpleApp(layout, "1.0.0");
        var configuration = new LauncherConfig
        {
            InstallDir = layout.Root, InstallStatePath = SimpleInstallLayout.StatePath(layout.Root),
            InstalledManifestPath = SimpleInstallLayout.ManifestPath(layout.Root), SimpleLayout = layout
        };
        var plan = Reader(fixture).ReadAppRemoval("fixture", layout.Root, default);
        var metadata = Path.GetDirectoryName(configuration.InstallStatePath)!;
        var previous = RuntimeStatePersistence.Boundary.Value;
        var opened = false;
        try
        {
            RuntimeStatePersistence.Boundary.Value = (path, phase) =>
            {
                if (phase != "ack" || opened || !Path.GetFileName(path).StartsWith("app-removal-", StringComparison.Ordinal)) return;
                opened = true;
                // A separately created file makes the record folder nonempty after the approved records retire.
                File.WriteAllText(Path.Combine(metadata, "unapproved.txt"), "keep");
            };
            var result = Reader(fixture).ApplyAppRemoval(plan, includeData: false);
            Assert.True(result.Incomplete);
        }
        finally { RuntimeStatePersistence.Boundary.Value = previous; }
        Assert.True(InstalledAppRemovalState.Pending(configuration));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(metadata, "unapproved.txt")));
        File.Delete(Path.Combine(metadata, "unapproved.txt"));
        var retry = Reader(fixture).ReadAppRemoval("fixture", layout.Root, default);
        Assert.False(Reader(fixture).ApplyAppRemoval(retry, includeData: false).Incomplete);
        Assert.False(File.Exists(payload));
        Assert.False(Directory.Exists(metadata));
        Assert.True(InstalledAppRemovalState.Reinstalling(configuration));
    }

    [Fact]
    public async Task AllTracksAreScopedAndShareOrActiveOperationBlocksRemoval()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var first = await fixture.AddApp();
        var second = await AddVersion(fixture, "fixture", "prod", "stable", "1.1.0");
        var anotherTrack = await AddVersion(fixture, "fixture", "dev", "beta", "2.0.0");
        var other = await AddVersion(fixture, "demo-city", "prod", "stable", "1.0.0");
        var additional = Path.Combine(Path.GetDirectoryName(fixture.Configuration)!, "other-config.json");
        await JsonFiles.WriteAsync(additional, fixture.Settings());
        var shared = Reader(fixture).ReadAppRemoval("fixture", Path.GetDirectoryName(first), default);
        Assert.Contains("공유", Assert.Single(shared.Targets).Block);
        File.Delete(additional);

        var busyRecord = Path.Combine(fixture.Metadata, "transaction.json");
        await JsonFiles.WriteAsync(busyRecord, new UpdateTransactionJournal { Status = UpdateTransactionStatus.Applying });
        var busy = Reader(fixture).ReadAppRemoval("fixture", Path.GetDirectoryName(first), default);
        Assert.NotNull(Assert.Single(busy.Targets).Block);
        File.Delete(busyRecord);
        var registry = new OperationRegistry(Path.Combine(fixture.Settings().StateRootDir, "operations"));
        var selection = new ReleaseSelection("fixture", "prod", "stable", "windows-x64", "1.0.0");
        using (var operation = registry.Begin(Guid.NewGuid().ToString("N"), RuntimeIdentities.Current(), selection))
        {
            var active = Reader(fixture).ReadAppRemoval("fixture", Path.GetDirectoryName(first), default);
            Assert.Contains("진행 중", Assert.Single(active.Targets).Block);
            operation.Finish(committed: false, failed: true);
        }
        var all = Reader(fixture).ReadAppRemoval("fixture", null, default);
        Assert.Equal(3, all.Targets.Length);
        Assert.False(Reader(fixture).ApplyAppRemoval(all, includeData: false).Incomplete);
        Assert.All(new[] { first, second, anotherTrack }, path => Assert.False(File.Exists(path)));
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task JunctionTargetIsKeptAndRunningAppIsRefused()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var payload = await fixture.AddApp(executableSource: Path.Combine(Environment.SystemDirectory, "cmd.exe"));
        var root = Path.GetDirectoryName(payload)!;
        var outside = Directory.CreateDirectory(Path.Combine(fixture.Path, "outside")).FullName;
        var retained = Path.Combine(outside, "retained.txt");
        File.WriteAllText(retained, "outside this app");
        var junction = Path.Combine(root, "Saved");
        using (var link = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /j \"{junction}\" \"{outside}\"")
        { UseShellExecute = false, CreateNoWindow = true })!)
        {
            await link.WaitForExitAsync();
            Assert.Equal(0, link.ExitCode);
        }
        try
        {
            using (var process = Process.Start(new ProcessStartInfo(payload, "/d /c ping.exe -n 20 127.0.0.1")
            { UseShellExecute = false, CreateNoWindow = true })!)
            {
                try
                {
                    var running = Reader(fixture).ReadAppRemoval("fixture", root, default);
                    Assert.Contains("종료", Assert.Single(running.Targets).Block);
                }
                finally
                {
                    if (!process.HasExited) process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
            }
            var plan = Reader(fixture).ReadAppRemoval("fixture", root, default);
            Assert.Null(Assert.Single(plan.Targets).Block);
            var result = Reader(fixture).ApplyAppRemoval(plan, includeData: true);
            Assert.Contains(result.Remaining, item => item.Path == junction && item.Reason.Contains("링크"));
            Assert.Equal("outside this app", File.ReadAllText(retained));
            Assert.False(File.Exists(payload));
        }
        finally { Directory.Delete(junction); }
    }

    [Fact]
    public async Task InterruptedRecordRetirementCanContinueWithPartlyMissingMetadata()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var payload = await fixture.AddApp();
        var root = Path.GetDirectoryName(payload)!;
        var plan = Reader(fixture).ReadAppRemoval("fixture", root, default);
        var writes = 0;
        RuntimeStatePersistence.Boundary.Value = (path, phase) =>
        {
            if (Path.GetFileName(path) == "app-removal.json" && phase == "write" && ++writes == 3)
                throw new IOException("synthetic interruption before completion");
        };
        try { Assert.True(Reader(fixture).ApplyAppRemoval(plan, includeData: false).Incomplete); }
        finally { RuntimeStatePersistence.Boundary.Value = null; }

        var rediscovered = Assert.Single(InstalledAppInventory.Read(fixture.Configuration).Folders);
        Assert.True(rediscovered.RemovalPending);
        Assert.False(File.Exists(payload));
        Assert.False(File.Exists(Path.Combine(fixture.Metadata, "installed-manifest.json")));
        var retry = Reader(fixture).ReadAppRemoval("fixture", root, default);
        Assert.False(Reader(fixture).ApplyAppRemoval(retry, includeData: false).Incomplete);
        Assert.False(Directory.Exists(root));
    }

    private static async Task<string> AddVersion(PortableUninstallTests.Fixture fixture, string project,
        string environment, string channel, string version)
    {
        var config = fixture.Settings();
        var release = new ReleaseSelection(project, environment, channel, "windows-x64", version);
        var directory = Directory.CreateDirectory(Path.Combine(config.InstallDir, release.ReleaseId)).FullName;
        var payload = Path.Combine(directory, "app.exe");
        await File.WriteAllTextAsync(payload, "app " + release.ReleaseId);
        var metadata = Path.Combine(config.StateRootDir, release.ReleaseId);
        var manifestPath = Path.Combine(metadata, "installed-manifest.json");
        await JsonFiles.WriteAsync(manifestPath, new LauncherManifest
        {
            AppId = project, Version = version, Channel = channel, EntryPoint = "app.exe", Platform = release.Platform,
            Files = [new() { Path = "app.exe", Size = new FileInfo(payload).Length, Sha256 = await Hashing.Sha256FileAsync(payload) }]
        });
        await JsonFiles.WriteAsync(Path.Combine(metadata, "install-state.json"), new InstallState
        {
            Environment = environment, Channel = channel, Version = version, Platform = release.Platform,
            ManifestSha256 = await Hashing.Sha256FileAsync(manifestPath)
        });
        return payload;
    }

    private static PortableUninstall Reader(PortableUninstallTests.Fixture fixture) =>
        new(fixture.Configuration, fixture.Executable, new(true, false), fixture.Account);

}
