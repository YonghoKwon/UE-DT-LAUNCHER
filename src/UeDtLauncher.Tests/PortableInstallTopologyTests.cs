using Xunit;

namespace UeDtLauncher.Tests;

public sealed class PortableInstallTopologyTests
{
    public static IEnumerable<object[]> Overlaps()
    {
        foreach (var first in Enum.GetValues<InstallRootKind>())
        foreach (var second in Enum.GetValues<InstallRootKind>())
        {
            if (first == second) continue;
            yield return [first.ToString(), second.ToString(), "equal"];
            yield return [first.ToString(), second.ToString(), "parent"];
            yield return [first.ToString(), second.ToString(), "child"];
        }
    }

    [Theory]
    [MemberData(nameof(Overlaps))]
    public void ExplicitRootsRejectEveryMixedLayoutOverlap(string first, string second, string relation)
    {
        var root = Path.Combine(Path.GetTempPath(), "uedt-topology-" + Guid.NewGuid().ToString("N"));
        var config = Configuration(root);
        var prod = Track("prod", "stable");
        var beta = Track("dev", "beta");
        var common = Path.Combine(root, "shared");
        var parent = relation == "parent" ? Path.Combine(common, "nested") : common;
        var child = relation == "child" ? Path.Combine(common, "nested") : common;
        Set(config, prod, Enum.Parse<InstallRootKind>(first), parent);
        Set(config, beta, Enum.Parse<InstallRootKind>(second), child);

        Assert.Throws<InstallPathConflictException>(() => VersionedReleasePaths.Bind(config, prod));
        Assert.Throws<InstallPathConflictException>(() => VersionedReleasePaths.Bind(config, beta));
        VersionedReleasePaths.Bind(config, beta, forLocationEdit: true);
        Set(config, beta, Enum.Parse<InstallRootKind>(second), Path.Combine(root, "separate"));
        VersionedReleasePaths.Bind(config, prod);
        VersionedReleasePaths.Bind(config, beta);
    }

    [Fact]
    public void ImplicitShortRootAndLegacySimpleFolderAreReserved()
    {
        var root = Path.Combine(Path.GetTempPath(), "uedt-topology-" + Guid.NewGuid().ToString("N"));
        var config = Configuration(root);
        var prod = Track("prod", "stable");
        var beta = Track("dev", "beta");
        config.PortableShortInstallRoot = Path.Combine(root, "implicit-short");
        Set(config, beta, InstallRootKind.Simple, config.PortableShortInstallRoot);
        Assert.Throws<InstallPathConflictException>(() => VersionedReleasePaths.Bind(config, prod));
        Assert.Throws<InstallPathConflictException>(() => VersionedReleasePaths.Bind(config, beta));

        config.PortableShortInstallRoot = null;
        config.PortableInstallLocations = new()
        {
            [PortableInstallLocations.SimpleKey(prod.ProjectId, prod.Platform)] =
                new(Path.Combine(root, "legacy"), Guid.NewGuid().ToString("N"))
        };
        Set(config, beta, InstallRootKind.Versioned, Path.Combine(root, "legacy", "nested"));
        Assert.Throws<InstallPathConflictException>(() => VersionedReleasePaths.Bind(config, prod));
        Assert.Throws<InstallPathConflictException>(() => VersionedReleasePaths.Bind(config, beta));
    }

    [Fact]
    public void DefaultContainerKeepsDisjointGeneratedTrackPathsUsable()
    {
        var root = Path.Combine(Path.GetTempPath(), "uedt-topology-" + Guid.NewGuid().ToString("N"));
        var config = Configuration(root);
        var prod = Track("prod", "stable");
        var beta = Track("dev", "beta");
        config.PortableShortInstallRoot = config.VersionedInstallRoot;
        Set(config, beta, InstallRootKind.Versioned, config.VersionedInstallRoot!);

        VersionedReleasePaths.Bind(config, prod);
        var shortPath = config.InstallDir;
        VersionedReleasePaths.Bind(config, beta);
        Assert.False(SafePath.IsInside(shortPath, config.InstallDir, SafePath.FileSystemComparison));
        Assert.False(SafePath.IsInside(config.InstallDir, shortPath, SafePath.FileSystemComparison));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SwapChecksProtectedVersionedRootsBeforeMovingLiveOrPrevious(bool previous)
    {
        var fixture = Directory.CreateTempSubdirectory("uedt-swap-topology-");
        try
        {
            var config = Configuration(fixture.FullName);
            var prod = Track("prod", "stable");
            var beta = Track("dev", "beta");
            var simple = Path.Combine(fixture.FullName, "simple");
            Set(config, beta, InstallRootKind.Simple, simple);
            VersionedReleasePaths.Bind(config, beta);
            var layout = config.SimpleLayout!;
            // Simulate the conflict becoming visible after the initial bind.
            var protectedRoot = Path.Combine(previous ? layout.Previous : layout.Root, "versioned");
            var payload = Path.Combine(Directory.CreateDirectory(protectedRoot).FullName, "game.bin");
            File.WriteAllText(payload, "keep original");
            Set(config, prod, InstallRootKind.Versioned, protectedRoot);

            var attempt = Guid.NewGuid().ToString("N");
            Assert.Throws<InstallPathConflictException>(() =>
                SimpleFolderSwap.Apply(layout, attempt, attempt, rollback: false, CancellationToken.None, config: config));
            Assert.Equal("keep original", File.ReadAllText(payload));
            Assert.False(File.Exists(layout.JournalPath));
            Assert.False(Directory.Exists(SimpleFolderSwap.Stage(layout.Root, attempt)));
        }
        finally { fixture.Delete(recursive: true); }
    }

    private static LauncherConfig Configuration(string root) => new()
    {
        ProjectId = "demo", TargetPlatform = Track("prod", "stable").Platform,
        DistributionServerUrl = "https://fixture.invalid",
        VersionedInstallRoot = Path.Combine(root, "default"),
        StateRootDir = Path.Combine(root, "state"), LogDir = Path.Combine(root, "logs")
    };

    private static ReleaseSelection Track(string environment, string channel) =>
        new("demo", environment, channel, OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64", "1.0.0");

    private static void Set(LauncherConfig config, ReleaseSelection track, InstallRootKind kind, string root)
    {
        var key = PortableInstallLocations.ShortKey(track.ProjectId, track.Environment, track.Channel, track.Platform);
        if (kind == InstallRootKind.Versioned)
        {
            config.PortableInstallLayouts ??= new();
            config.PortableInstallLayouts[key] = root;
            return;
        }
        var directory = kind == InstallRootKind.Short
            ? PortableInstallLocations.ShortPath(root, track.ProjectId, track.Environment, track.Channel, track.Platform) : root;
        if (kind == InstallRootKind.Simple)
            key = PortableInstallLocations.TrackSimpleKey(track.ProjectId, track.Environment, track.Channel, track.Platform);
        PortableInstallLocations.Set(config, key, new(directory, Guid.NewGuid().ToString("N")));
    }
}
