using System.Diagnostics;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class PortableAppRemovalTests
{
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

    [Fact]
    public async Task PreviousSimpleRemovalKeepsCurrentAndReinstallCollisionNamesItsFile()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc");
        _ = fixture.InstallSimpleApp(layout, "1.0.0");
        var payload = fixture.InstallSimpleApp(layout, "1.1.0");
        var config = fixture.Settings();
        config.SimpleLayout = layout;
        config.InstallDir = layout.Root;
        config.InstallStatePath = SimpleInstallLayout.StatePath(layout.Root);
        config.InstalledManifestPath = SimpleInstallLayout.ManifestPath(layout.Root);
        var manifest = await JsonFiles.ReadAsync<LauncherManifest>(config.InstalledManifestPath);
        var selection = new ReleaseSelection("fixture", "prod", "stable", "windows-x64", "1.1.0");
        config.SelectedRelease = selection;

        var previous = Reader(fixture).ReadAppRemoval("fixture", layout.Previous, default);
        Assert.Null(Assert.Single(previous.Targets).Block);
        Assert.False(Reader(fixture).ApplyAppRemoval(previous, includeData: false).Incomplete);
        Assert.Equal(selection, layout.ReadInstallation(layout.Root)?.Release);
        Assert.Null(SimpleFolderRollback.Preview(config, layout));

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
        await File.WriteAllBytesAsync(payload, original);
        await InstalledAppRemovalState.CheckReinstallFilesAsync(config, manifest, default);
        File.Delete(payload);
        await InstalledAppRemovalState.CheckReinstallFilesAsync(config, manifest, default);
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
        var all = Reader(fixture).ReadAppRemoval("fixture", null, default);
        Assert.Equal(3, all.Targets.Length);
        Assert.False(Reader(fixture).ApplyAppRemoval(all, includeData: false).Incomplete);
        Assert.All(new[] { first, second, anotherTrack }, path => Assert.False(File.Exists(path)));
        Assert.True(File.Exists(other));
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
