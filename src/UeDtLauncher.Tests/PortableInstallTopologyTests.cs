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
        Assert.Throws<InstallPathConflictException>(() => CheckPlacement(config, prod, Enum.Parse<InstallRootKind>(first), parent));
        Assert.Throws<InstallPathConflictException>(() => CheckPlacement(config, beta, Enum.Parse<InstallRootKind>(second), child));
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
        Assert.Throws<InstallPathConflictException>(() => CheckPlacement(config, beta, InstallRootKind.Simple, config.PortableShortInstallRoot));

        config.PortableShortInstallRoot = null;
        config.PortableInstallLocations = new()
        {
            [PortableInstallLocations.SimpleKey(prod.ProjectId, prod.Platform)] =
                new(Path.Combine(root, "legacy"), Guid.NewGuid().ToString("N"))
        };
        Set(config, beta, InstallRootKind.Versioned, Path.Combine(root, "legacy", "nested"));
        Assert.Throws<InstallPathConflictException>(() => VersionedReleasePaths.Bind(config, prod));
        Assert.Throws<InstallPathConflictException>(() => CheckPlacement(config, prod, InstallRootKind.Simple, Path.Combine(root, "legacy"),
            PortableInstallLocations.SimpleKey(prod.ProjectId, prod.Platform)));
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
            var actual = Path.Combine(protectedRoot, prod.ProjectId, prod.Environment, prod.Channel, prod.Version, prod.Platform);
            var payload = Path.Combine(Directory.CreateDirectory(actual).FullName, "game.bin");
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyMovedReleaseDoesNotReserveSiblingInstallations(bool sameProject)
    {
        var root = Path.Combine(Path.GetTempPath(), "uedt-legacy-topology-" + Guid.NewGuid().ToString("N"));
        var config = Configuration(root);
        var versioned = Track("prod", "stable");
        var simple = sameProject ? Track("dev", "beta") : Track("prod", "stable") with { ProjectId = "second" };
        var shared = Path.Combine(root, "apps");
        var exact = Path.Combine(shared, versioned.ProjectId, versioned.Environment, versioned.Channel, versioned.Version, versioned.Platform);
        var sibling = Path.Combine(shared, "independent");
        var simpleKey = sameProject
            ? PortableInstallLocations.TrackSimpleKey(simple.ProjectId, simple.Environment, simple.Channel, simple.Platform)
            : PortableInstallLocations.SimpleKey(simple.ProjectId, simple.Platform);
        PortableInstallLocations.Set(config, versioned.ReleaseId, new(exact, Guid.NewGuid().ToString("N")));
        PortableInstallLocations.Set(config, simpleKey, new(sibling, Guid.NewGuid().ToString("N")));

        VersionedReleasePaths.Bind(config, versioned);
        Assert.Equal(exact, config.InstallDir);
        VersionedReleasePaths.Bind(config, simple);
        Assert.Equal(sibling, config.InstallDir);
        CheckPlacement(config, simple, InstallRootKind.Simple, sibling, simpleKey);
        Assert.Throws<InstallPathConflictException>(() => CheckPlacement(config, simple, InstallRootKind.Simple, Path.GetDirectoryName(exact)!, simpleKey));
        Assert.Throws<InstallPathConflictException>(() => CheckPlacement(config, simple, InstallRootKind.Simple, Path.Combine(exact, "nested"), simpleKey));
    }

    [Fact]
    public void ExistingInstallCanBindAndUpdateUntilAnotherTrackHasAnActualInstallation()
    {
        var fixture = Directory.CreateTempSubdirectory("uedt-existing-topology-");
        try
        {
            var config = Configuration(fixture.FullName);
            var prod = Track("prod", "stable");
            var beta = Track("dev", "beta");
            var shared = Path.Combine(fixture.FullName, "shared");
            Set(config, prod, InstallRootKind.Simple, shared);
            Set(config, beta, InstallRootKind.Versioned, shared);

            // The live simple folder has its install record. Its legacy reservation
            // overlaps the beta base, but beta has yet to create a platform folder.
            var record = SimpleInstallLayout.ManifestPath(shared);
            Directory.CreateDirectory(Path.GetDirectoryName(record)!);
            File.WriteAllText(record, "{}");
            VersionedReleasePaths.Bind(config, prod);
            PortableInstallTopology.CheckBound(config, config.SimpleLayout!);
            var rejected = Assert.Throws<InstallPathConflictException>(() => VersionedReleasePaths.Bind(config, beta));
            Assert.Contains("demo (prod/stable)", rejected.Message);
            Assert.Contains("한쪽 설치 위치를 바꾸세요.", rejected.Message);

            var betaDirectory = SafePath.ResolveInside(shared, beta.ReleaseId);
            var payload = Path.Combine(Directory.CreateDirectory(betaDirectory).FullName, "foreign.bin");
            File.WriteAllText(payload, "keep beta");
            VersionedReleasePaths.Bind(config, beta);
            Assert.Throws<InstallPathConflictException>(() => PortableInstallTopology.CheckBound(config, null));
            VersionedReleasePaths.Bind(config, prod);
            Assert.Throws<InstallPathConflictException>(() => PortableInstallTopology.CheckBound(config, config.SimpleLayout!));
            Assert.Equal("keep beta", File.ReadAllText(payload));
        }
        finally { fixture.Delete(recursive: true); }
    }

    [Fact]
    public void ReservedVersionedTrackBaseBlocksANewVersionedInstallFromADifferentRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "uedt-reserved-topology-" + Guid.NewGuid().ToString("N"));
        var config = Configuration(root);
        var prod = Track("prod", "stable");
        var beta = Track("dev", "beta");
        var shared = Path.Combine(root, "shared");
        Set(config, prod, InstallRootKind.Versioned, shared);
        Set(config, beta, InstallRootKind.Versioned, Path.Combine(shared, "nested"));

        Assert.Throws<InstallPathConflictException>(() => VersionedReleasePaths.Bind(config, beta));
        Set(config, beta, InstallRootKind.Versioned, shared);
        VersionedReleasePaths.Bind(config, beta);
        Assert.Equal(SafePath.ResolveInside(shared, beta.ReleaseId), config.InstallDir);
    }

    [Fact]
    public void InstalledVersionedPlatformCanUpdateAcrossAnEmptyForeignReservation()
    {
        var fixture = Directory.CreateTempSubdirectory("uedt-existing-versioned-");
        try
        {
            var config = Configuration(fixture.FullName);
            var prod = Track("prod", "stable");
            var beta = Track("dev", "beta");
            var shared = Path.Combine(fixture.FullName, "shared");
            Set(config, prod, InstallRootKind.Versioned, shared);
            Set(config, beta, InstallRootKind.Versioned, Path.Combine(shared, "nested"));
            Directory.CreateDirectory(SafePath.ResolveInside(shared, prod.ReleaseId));

            VersionedReleasePaths.Bind(config, prod);
            PortableInstallTopology.CheckBound(config, null);
            Assert.Throws<InstallPathConflictException>(() => VersionedReleasePaths.Bind(config, prod with { Version = "2.0.0" }));
        }
        finally { fixture.Delete(recursive: true); }
    }

    private static void CheckPlacement(LauncherConfig config, ReleaseSelection track, InstallRootKind kind, string root, string? ownKey = null)
    {
        var key = PortableInstallLocations.ShortKey(track.ProjectId, track.Environment, track.Channel, track.Platform);
        var directory = kind switch
        {
            InstallRootKind.Short => PortableInstallLocations.ShortPath(root, track.ProjectId, track.Environment, track.Channel, track.Platform),
            InstallRootKind.Versioned => SafePath.ResolveInside(root, track.ReleaseId),
            _ => root
        };
        PortableInstallTopology.Check(config, directory, kind, kind == InstallRootKind.Simple ? null : root, track,
            ownKey ?? (kind == InstallRootKind.Simple
                ? PortableInstallLocations.TrackSimpleKey(track.ProjectId, track.Environment, track.Channel, track.Platform) : key));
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
