using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class PortableInstallLocationTests
{
    [Fact]
    public void UpdatingExistingJsonKeepsUnknownFieldsAndTheLegacyOverride()
    {
        var document = JsonNode.Parse("""
            {
              "InstallDir": "old-global",
              "unknown": {"keep":true},
              "Projects": [
                {"ProjectId":"demo","InstallPath":"old-project","extra":42},
                {"projectId":"other","installPath":"untouched"}
              ]
            }
            """)!.AsObject();
        PortableInstallLocation.UpdateJson(document, "demo", "new-project", legacyOverride: true);
        Assert.Equal("old-global", (string?)document["InstallDir"]);
        Assert.Equal("new-project", (string?)document["Projects"]![0]!["InstallPath"]);
        Assert.Equal("untouched", (string?)document["Projects"]![1]!["installPath"]);
        Assert.Equal(42, (int?)document["Projects"]![0]!["extra"]);
        PortableInstallLocation.UpdateJson(document, "demo", "new-global", legacyOverride: false);
        Assert.Equal("new-global", (string?)document["InstallDir"]);
        Assert.True((bool?)document["unknown"]!["keep"]);
        Assert.Null(document["installDir"]);
    }

    [Theory]
    [InlineData("installed-manifest.json")]
    [InlineData("install-state.json")]
    [InlineData("runtime-state.json")]
    [InlineData("transaction.json")]
    [InlineData("staging/file.partial")]
    [InlineData("operations/operation.json")]
    public void ExistingInstallationOrWorkBlocksChangingTheFirstRoot(string relative)
    {
        using var fixture = new Fixture();
        PortableInstallLocation.EnsurePreinstall(fixture.OldRoot, fixture.StateRoot);
        Assert.False(Directory.Exists(fixture.OldRoot));
        Assert.False(Directory.Exists(fixture.StateRoot));
        var record = Path.Combine(fixture.StateRoot, "demo", "prod", "stable", "1.0.0", "windows-x64", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.WriteAllText(record, "existing");
        Assert.Throws<InvalidOperationException>(() => PortableInstallLocation.EnsurePreinstall(fixture.OldRoot, fixture.StateRoot));
        Assert.Equal("existing", File.ReadAllText(record));
    }

    [Fact]
    public void DestinationChecksCombinedSpaceAndTheLongestProjectedFile()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var plan = fixture.Destination(bytes: 1000);
        Assert.Throws<IOException>(() => PortableInstallLocation.ValidateDestination(plan, _ => 2199));
        Assert.Throws<IOException>(() => PortableInstallLocation.ValidateDestination(plan, _ => null));
        PortableInstallLocation.ValidateDestination(plan, _ => 2200);
        Assert.Throws<PathTooLongException>(() => PortableInstallLocation.ValidateDestination(
            plan with { Files = [new string('a', 235) + ".bin"] }, _ => long.MaxValue));
        Assert.Throws<IOException>(() => PortableInstallLocation.ValidateDestination(
            plan with { ProtectedPaths = [Path.Combine(plan.InstallDirectory, "logs")] }, _ => long.MaxValue));
        var existing = Path.Combine(plan.InstallDirectory, "payload.bin");
        File.WriteAllText(existing, "untouched");
        Assert.Throws<IOException>(() => PortableInstallLocation.ValidateDestination(plan, _ => long.MaxValue));
        Assert.Equal("untouched", File.ReadAllText(existing));
    }

    [Fact]
    public void WriteProbeRespectsTheDirectoryAclAndRemovesItsOwnFile()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var target = new DirectoryInfo(fixture.TargetRoot);
        PortableInstallLocation.ProbeWrite(target.FullName);
        Assert.Empty(target.EnumerateFileSystemInfos());
        using var identity = WindowsIdentity.GetCurrent();
        var original = target.GetAccessControl();
        var restricted = target.GetAccessControl();
        restricted.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.CreateFiles, AccessControlType.Deny));
        try
        {
            target.SetAccessControl(restricted);
            Assert.Throws<UnauthorizedAccessException>(() => PortableInstallLocation.ProbeWrite(target.FullName));
            Assert.Empty(target.EnumerateFileSystemInfos());
        }
        finally { target.SetAccessControl(original); }
    }

    [Fact]
    public async Task ApplyRechecksTheOriginalSettingsAndAtomicallyChangesOnlyTheInstallRoot()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var config = new LauncherConfig { ProjectId = "demo" };
        var context = new LauncherUiOperationContext(false, "demo", "prod", "stable", "windows-x64", "latest", null, null);
        var original = "{\"projectId\":\"demo\",\"installDir\":\"app\",\"custom\":42}";
        await File.WriteAllTextAsync(fixture.ConfigPath, original);
        var stale = await PortableInstallLocation.ReadAsync(fixture.ConfigPath, config, context, CancellationToken.None);
        var externallyChanged = original.Replace("42", "43", StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.ConfigPath, externallyChanged);
        Assert.Throws<InvalidOperationException>(() => stale.Apply(fixture.Destination(), CancellationToken.None));
        Assert.Equal(externallyChanged, await File.ReadAllTextAsync(fixture.ConfigPath));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.TargetRoot));

        var fresh = await PortableInstallLocation.ReadAsync(fixture.ConfigPath, config, context, CancellationToken.None);
        fresh.Apply(fixture.Destination(), CancellationToken.None);
        var updated = JsonNode.Parse(await File.ReadAllTextAsync(fixture.ConfigPath))!;
        Assert.Equal(fixture.TargetRoot, (string?)updated["installDir"]);
        Assert.Equal(43, (int?)updated["custom"]);
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.TargetRoot));
    }

    [AvaloniaTheory]
    [InlineData(false, GeneralLauncherState.NotInstalled)]
    [InlineData(false, GeneralLauncherState.Ready)]
    [InlineData(true, GeneralLauncherState.NotInstalled)]
    public void SettingsOfferChangeOnlyForPortableBeforeInstallation(bool managed, GeneralLauncherState state)
    {
        using var fixture = new Fixture();
        var model = new LauncherDashboardViewModel(LauncherEdition.General)
        {
            Config = new()
            {
                DeploymentMode = managed ? "managed-agent" : "portable",
                ProjectId = "demo", Projects = [new() { ProjectId = "demo" }]
            },
            GeneralState = state
        };
        var window = new MainWindow(new(fixture.ConfigPath, LauncherConfigSource.Explicit, false), model, new(), false);
        window.Show();
        var settings = window.ShowEnterpriseSettings(false);
        try
        {
            var tabs = settings.GetLogicalDescendants().OfType<TabControl>().Single();
            tabs.SelectedIndex = 0;
            var change = settings.GetLogicalDescendants().OfType<Button>().Distinct().SingleOrDefault(
                button => AutomationProperties.GetAutomationId(button) == "settings-install-location-change");
            if (managed || !OperatingSystem.IsWindows()) Assert.Null(change);
            else Assert.Equal(state == GeneralLauncherState.NotInstalled, Assert.IsType<Button>(change).IsEnabled);
            if (managed) Assert.Contains(settings.GetLogicalDescendants().OfType<TextBlock>(),
                text => text.Text == "업데이트 서비스에서 관리");
        }
        finally { settings.Close(); window.Close(); }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("uedt-location-");
        public string ConfigPath => Path.Combine(_directory.FullName, "launcher.json");
        public string OldRoot => Path.Combine(_directory.FullName, "app");
        public string StateRoot => Path.Combine(_directory.FullName, ".state");
        public string TargetRoot => Path.Combine(_directory.FullName, "new");

        public Fixture() => Directory.CreateDirectory(TargetRoot);

        public PortableInstallLocation.Destination Destination(long bytes = 16) => new(
            TargetRoot, TargetRoot, StateRoot, Path.Combine(StateRoot, "staging"), bytes,
            ["bin/game.exe"], [ConfigPath, StateRoot]);

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
