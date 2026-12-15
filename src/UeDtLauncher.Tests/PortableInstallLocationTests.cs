using System.Buffers.Binary;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Microsoft.Win32.SafeHandles;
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
        var longFile = new string('a', 235) + ".bin";
        var installError = Assert.Throws<InstallPathLengthException>(() => PortableInstallLocation.ValidateDestination(
            plan with { Files = [longFile] }, _ => long.MaxValue));
        Assert.Contains($"설치 파일 경로가 {Path.Combine(plan.InstallDirectory, longFile).Length}자로 한도 259자", installError.Message);
        Assert.Contains("더 짧은 설치 폴더", installError.Message);
        var conflict = Assert.Throws<InstallPathConflictException>(() => PortableInstallLocation.ValidateDestination(
            plan with { ProtectedPaths = [new("로그 폴더", Path.Combine(plan.InstallDirectory, "logs"))] }, _ => long.MaxValue));
        Assert.Equal("로그 폴더", conflict.Label);
        var existing = Path.Combine(plan.InstallDirectory, "payload.bin");
        File.WriteAllText(existing, "untouched");
        Assert.Throws<IOException>(() => PortableInstallLocation.ValidateDestination(plan, _ => long.MaxValue));
        Assert.Equal("untouched", File.ReadAllText(existing));
    }

    [Fact]
    public void DestinationUsesAShortScratchNameAndRejectsAnOverlongStagingComponent()
    {
        using var fixture = new Fixture();
        var plan = fixture.Destination();
        var shortInstallDirectory = Path.Combine(Path.GetPathRoot(plan.InstallDirectory)!, Guid.NewGuid().ToString("N"));
        var candidate = plan with { InstallDirectory = shortInstallDirectory, Files = [new string('a', 214)] };
        PortableInstallLocation.ValidateDestination(candidate, _ => long.MaxValue);
        var error = Assert.Throws<InstallPathLengthException>(() => PortableInstallLocation.ValidateDestination(
            candidate with { StagingDirectory = Path.Combine(plan.StagingDirectory, new string('s', 256)) }, _ => long.MaxValue));
        Assert.Contains(OperatingSystem.IsWindows()
            ? "설치 준비 경로의 폴더 또는 파일 이름이 256자로 한도 255자"
            : "설치 준비 경로의 폴더 또는 파일 이름이 256바이트로 한도 255바이트", error.Message);
        Assert.Contains("관리자에게 이름을 줄여 달라고", error.Message);
        Assert.DoesNotContain(shortInstallDirectory, error.Message);
    }

    [Theory]
    [InlineData(".", false)]
    [InlineData("candidate", false)]
    [InlineData("candidate/logs", false)]
    [InlineData("candidate.previous", true)]
    [InlineData("candidate.previous/logs", true)]
    public void SimpleSeparationIdentifiesTheProtectedFieldWithoutLeakingPaths(string relative, bool previous)
    {
        using var fixture = new Fixture();
        var root = Path.GetDirectoryName(fixture.TargetRoot)!;
        var candidate = Path.Combine(root, "candidate");
        var config = fixture.Destination().ExistingConfiguration;
        config.LogDir = Path.GetFullPath(Path.Combine(root, relative));
        var conflict = Assert.Throws<InstallPathConflictException>(() => SimpleInstallLayout.ValidateSeparation(config, candidate));
        Assert.Equal("로그 폴더", conflict.Label);
        Assert.Equal(previous, conflict.Previous);
        Assert.Equal(previous ? candidate + ".previous" : candidate, conflict.Candidate);
        Assert.Equal(config.LogDir, conflict.ProtectedPath);
        Assert.DoesNotContain(root, conflict.Message);

        config.LogDir = Path.Combine(root, "candidate-other");
        SimpleInstallLayout.ValidateSeparation(config, candidate);
        Assert.False(Directory.Exists(candidate));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".previous")]
    [InlineData(".launcher-lock")]
    public void SimpleSeparationRejectsReparsePoints(string suffix)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        var candidate = fixture.TargetRoot + "-candidate";
        var link = candidate + suffix;
        if (OperatingSystem.IsWindows())
            CreateWindowsJunction(link, fixture.TargetRoot);
        else Directory.CreateSymbolicLink(link, fixture.TargetRoot);
        try
        {
            if (OperatingSystem.IsWindows())
                Assert.Equal(fixture.TargetRoot, new DirectoryInfo(link).ResolveLinkTarget(returnFinalTarget: false)?.FullName,
                    SafePath.FileSystemComparer);
            var config = fixture.Destination().ExistingConfiguration;
            Assert.ThrowsAny<IOException>(() => SimpleInstallLayout.ValidateSeparation(config, candidate));
        }
        finally { Directory.Delete(link); }
    }

    [SupportedOSPlatform("windows")]
    private static void CreateWindowsJunction(string link, string target)
    {
        const uint mountPointTag = 0xA0000003;
        const uint setReparsePoint = 0x000900A4;
        const uint genericWrite = 0x40000000;
        const uint openReparsePoint = 0x00200000;
        const uint backupSemantics = 0x02000000;
        const int reparseHeaderSize = 8;
        const int pathBufferOffset = 16;

        var substituteName = Encoding.Unicode.GetBytes(@"\??\" + target);
        var printName = Encoding.Unicode.GetBytes(target);
        var printNameOffset = checked((ushort)(substituteName.Length + sizeof(char)));
        // MountPointReparseBuffer stores two null-terminated names with byte offsets relative to PathBuffer.
        var buffer = new byte[pathBufferOffset + printNameOffset + printName.Length + sizeof(char)];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, mountPointTag);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), checked((ushort)(buffer.Length - reparseHeaderSize)));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10), checked((ushort)substituteName.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12), printNameOffset);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14), checked((ushort)printName.Length));
        substituteName.CopyTo(buffer.AsSpan(pathBufferOffset));
        printName.CopyTo(buffer.AsSpan(pathBufferOffset + printNameOffset));

        Directory.CreateDirectory(link);
        using var handle = CreateFile(SafePath.ToWindowsExtendedPath(link), genericWrite, FileShare.None, IntPtr.Zero,
            FileMode.Open, openReparsePoint | backupSemantics, IntPtr.Zero);
        if (handle.IsInvalid)
            throw JunctionError("CreateFileW", link, target);
        if (!DeviceIoControl(handle, setReparsePoint, buffer, (uint)buffer.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw JunctionError("FSCTL_SET_REPARSE_POINT", link, target);
    }

    private static IOException JunctionError(string operation, string link, string target)
    {
        var error = new Win32Exception(Marshal.GetLastPInvokeError());
        return new IOException($"{operation} failed while creating the fixture junction '{link}' to '{target}' " +
            $"with Win32 error {error.NativeErrorCode} ({error.Message}).", error);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, uint inputSize,
        IntPtr output, uint outputSize, out uint bytesReturned, IntPtr overlapped);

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
    public void EffectiveInstallDirectoryProbeDetectsInheritedWriteDenial()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var root = new DirectoryInfo(fixture.TargetRoot);
        var effective = Path.Combine(root.FullName, "demo", "prod", "stable", "1.0.0", "windows-x64");
        PortableInstallLocation.ProbeInstallDirectory(root.FullName, effective);
        Assert.Empty(root.EnumerateFileSystemInfos());

        using var identity = WindowsIdentity.GetCurrent();
        var original = root.GetAccessControl();
        var restricted = root.GetAccessControl();
        restricted.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.CreateFiles,
            InheritanceFlags.ContainerInherit, PropagationFlags.InheritOnly, AccessControlType.Deny));
        try
        {
            root.SetAccessControl(restricted);
            PortableInstallLocation.ProbeWrite(root.FullName);
            Assert.Throws<UnauthorizedAccessException>(() => PortableInstallLocation.ProbeInstallDirectory(root.FullName, effective));
            Assert.Empty(root.EnumerateFileSystemInfos());
        }
        finally { root.SetAccessControl(original); }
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

    [Fact]
    public async Task LocationChangeAndSeparateInstallationsCannotUseDifferentGenerationsOfOneConfig()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        var displayed = new LauncherConfig { ProjectId = "demo" };
        await JsonFiles.WriteAsync(fixture.ConfigPath, displayed);
        var before = await File.ReadAllBytesAsync(fixture.ConfigPath);
        var stale = await LauncherPaths.LoadResolvedAsync(fixture.ConfigPath, readOnly: true);
        var other = await LauncherPaths.LoadResolvedAsync(fixture.ConfigPath, readOnly: true);
        other.ProjectId = "other";
        LauncherPaths.ResolveInPlace(other, fixture.ConfigPath);
        var context = new LauncherUiOperationContext(false, "demo", "prod", "stable", displayed.TargetPlatform, "latest", null, null);
        var change = await PortableInstallLocation.ReadAsync(fixture.ConfigPath, displayed, context, CancellationToken.None);
        var plan = fixture.Destination();

        using (var held = InstallationMutationLease.AcquireMaintenance(plan.ExistingConfiguration))
            Assert.Throws<InvalidOperationException>(() => change.Apply(plan, CancellationToken.None));
        using (var held = InstallationMutationLease.AcquireMaintenance(other))
            Assert.Throws<IOException>(() => change.Apply(plan, CancellationToken.None));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.ConfigPath));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.TargetRoot));

        change.Apply(plan, CancellationToken.None);
        Assert.Equal(fixture.TargetRoot, (await JsonFiles.ReadAsync<LauncherConfig>(fixture.ConfigPath)).InstallDir);
        Assert.Throws<InvalidOperationException>(() => InstallationMutationLease.Acquire(stale));
        Assert.False(File.Exists(RuntimeStore.RecordPath(stale)));
        Assert.False(Directory.Exists(fixture.OldRoot));
    }

    [Fact]
    public async Task LinuxRelocationPreservesConfigurationAccessAndChecksPathBytes()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        var displayed = new LauncherConfig { ProjectId = "demo" };
        await JsonFiles.WriteAsync(fixture.ConfigPath, displayed);
        var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        File.SetUnixFileMode(fixture.ConfigPath, mode);
        var context = new LauncherUiOperationContext(false, "demo", "prod", "stable", "linux-x64", "latest", null, null);
        var change = await PortableInstallLocation.ReadAsync(fixture.ConfigPath, displayed, context, CancellationToken.None);
        var plan = fixture.Destination(bytes: 1000);
        Assert.Throws<IOException>(() => PortableInstallLocation.ValidateDestination(plan, _ => 2199));
        Assert.Throws<InstallPathLengthException>(() => PortableInstallLocation.ValidateDestination(
            plan with { Files = [new string('각', 86)] }, _ => long.MaxValue));
        change.Apply(plan, CancellationToken.None);
        Assert.Equal(mode, File.GetUnixFileMode(fixture.ConfigPath));
        Assert.Equal(fixture.TargetRoot, (await JsonFiles.ReadAsync<LauncherConfig>(fixture.ConfigPath)).InstallDir);
    }

    [Fact]
    public void LinuxRelocationKeepsCaseDistinctTrackKeys()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        var selection = new ReleaseSelection("demo", "prod", "stable", "linux-x64", "1.0.0");
        var other = selection with { ProjectId = "Demo" };
        var document = new JsonObject();
        var generation = Guid.NewGuid().ToString("N");
        var destination = SafePath.ResolveInside(fixture.TargetRoot, selection.ReleaseId);
        var otherDestination = SafePath.ResolveInside(fixture.TargetRoot, other.ReleaseId);
        var first = JsonSerializer.SerializeToNode(new PortableInstallLocationOverride(otherDestination, generation), JsonFiles.Options)!;
        var second = JsonSerializer.SerializeToNode(new PortableInstallLocationOverride(destination, generation), JsonFiles.Options)!;

        PortableInstallLocation.UpdateMap(document, "portableInstallLocations", other.ReleaseId, first);
        PortableInstallLocation.UpdateMap(document, "portableInstallLocations", selection.ReleaseId, second);
        PortableInstallLocation.UpdateMap(document, "portableServiceStateGenerations", "Demo/prod/stable/linux-x64", JsonValue.Create(generation)!);
        var updated = Guid.NewGuid().ToString("N");
        PortableInstallLocation.UpdateMap(document, "portableServiceStateGenerations", "demo/prod/stable/linux-x64", JsonValue.Create(updated)!);

        var config = document.Deserialize<LauncherConfig>(JsonFiles.Options)!;
        Assert.Equal(otherDestination, PortableInstallLocations.Find(config, other.ReleaseId, "linux-x64")!.InstallDirectory);
        Assert.Equal(destination, PortableInstallLocations.Find(config, selection.ReleaseId, "linux-x64")!.InstallDirectory);
        Assert.Equal(generation, config.PortableServiceStateGenerations!["Demo/prod/stable/linux-x64"]);
        Assert.Equal(updated, config.PortableServiceStateGenerations["demo/prod/stable/linux-x64"]);
    }

    [Fact]
    public async Task LinuxConfigurationAliasLocksItsTargetAndRefusesStaleBindings()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        var bytes = """{"projectId":"demo","installDir":"before"}""";
        await File.WriteAllTextAsync(fixture.ConfigPath, bytes);
        var alias = Path.Combine(Path.GetDirectoryName(fixture.ConfigPath)!, "alias.json");
        File.CreateSymbolicLink(alias, fixture.ConfigPath);
        var fromAlias = await LauncherPaths.LoadResolvedAsync(alias, readOnly: true);
        using (fromAlias.PortableConfigGeneration!.OpenCurrent())
            Assert.Throws<IOException>(() =>
            {
                if (OperatingSystem.IsLinux())
                    using (PortableConfigGeneration.OpenLinux(fixture.ConfigPath, exclusive: true)) { }
            });

        await File.WriteAllTextAsync(fixture.ConfigPath, bytes.Replace("before", "after", StringComparison.Ordinal));
        Assert.Throws<InvalidOperationException>(() => fromAlias.PortableConfigGeneration.OpenCurrent());
        var fresh = await LauncherPaths.LoadResolvedAsync(alias, readOnly: true);
        var another = Path.Combine(Path.GetDirectoryName(alias)!, "another.json");
        File.Copy(fixture.ConfigPath, another);
        File.Delete(alias);
        File.CreateSymbolicLink(alias, another);
        Assert.Throws<IOException>(() => fresh.PortableConfigGeneration!.OpenCurrent());
    }

    [Fact]
    public async Task InstallLocationRejectsManagedConfigurationsWithoutReadingAgentStorage()
    {
        using var fixture = new Fixture();
        var config = new LauncherConfig { ProjectId = "demo", DeploymentMode = "managed-agent" };
        await JsonFiles.WriteAsync(fixture.ConfigPath, config);
        var before = await File.ReadAllBytesAsync(fixture.ConfigPath);
        Assert.Equal(2, await Program.MainAsync(["install-location", "show", "--config", fixture.ConfigPath]));
        Assert.Equal(2, await Program.MainAsync(["install-location", "set", fixture.TargetRoot, "--config", fixture.ConfigPath]));
        Assert.Equal(before, await File.ReadAllBytesAsync(fixture.ConfigPath));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.TargetRoot));
    }

    [Fact]
    public async Task TwoProjectsCannotSaveLocationChangesToTheSameConfigConcurrently()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var displayed = new LauncherConfig
        {
            Projects = [new() { ProjectId = "first", InstallPath = "old-first" },
                new() { ProjectId = "second", InstallPath = "old-second" }]
        };
        await JsonFiles.WriteAsync(fixture.ConfigPath, displayed);
        var before = await File.ReadAllBytesAsync(fixture.ConfigPath);
        var first = await PortableInstallLocation.ReadAsync(fixture.ConfigPath, displayed, Context("first"), CancellationToken.None);
        var second = await PortableInstallLocation.ReadAsync(fixture.ConfigPath, displayed, Context("second"), CancellationToken.None);
        var firstPlan = Plan("first");
        var secondPlan = Plan("second");
        Assert.NotEqual(LauncherPaths.UpdateLockPath(firstPlan.ExistingConfiguration),
            LauncherPaths.UpdateLockPath(secondPlan.ExistingConfiguration));

        using var entered = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var holding = Task.Run(() =>
        {
            using var settingLock = PortableInstallLocation.OpenConfigurationSaveMutex(fixture.ConfigPath);
            Assert.True(settingLock.WaitOne(TimeSpan.FromSeconds(5)));
            try
            {
                entered.Set();
                Assert.True(finish.Wait(TimeSpan.FromSeconds(5)));
                first.Apply(firstPlan, CancellationToken.None);
            }
            finally { settingLock.ReleaseMutex(); }
        });
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            var error = Assert.Throws<IOException>(() => second.Apply(secondPlan, CancellationToken.None));
            Assert.Contains("변경 중", error.Message);
            Assert.Equal(before, await File.ReadAllBytesAsync(fixture.ConfigPath));
        }
        finally
        {
            finish.Set();
            await holding;
        }

        Assert.Throws<InvalidOperationException>(() => second.Apply(secondPlan, CancellationToken.None));
        var saved = await JsonFiles.ReadAsync<LauncherConfig>(fixture.ConfigPath);
        Assert.Equal(firstPlan.Root, saved.Projects.Single(project => project.ProjectId == "first").InstallPath);
        Assert.Equal("old-second", saved.Projects.Single(project => project.ProjectId == "second").InstallPath);

        static LauncherUiOperationContext Context(string project) =>
            new(false, project, "prod", "stable", "windows-x64", "latest", null, null);
        PortableInstallLocation.Destination Plan(string project)
        {
            var root = Directory.CreateDirectory(Path.Combine(fixture.TargetRoot, project)).FullName;
            var existing = new LauncherConfig
            {
                ProjectId = project, StateRootDir = fixture.StateRoot,
                InstallDir = LauncherPaths.ResolveConfigRelative(fixture.ConfigPath, "old-" + project)
            };
            LauncherPaths.ResolveInPlace(existing, fixture.ConfigPath);
            return fixture.Destination() with
            {
                Root = root, InstallDirectory = root, StagingDirectory = existing.StagingDir,
                ExistingConfiguration = existing
            };
        }
    }
    [AvaloniaTheory]
    [InlineData(false, GeneralLauncherState.NotInstalled)]
    [InlineData(false, GeneralLauncherState.Ready)]
    [InlineData(true, GeneralLauncherState.NotInstalled)]
    public void WindowsSettingsAlwaysOfferTheSharedLocationDialog(bool managed, GeneralLauncherState state)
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
            if (!OperatingSystem.IsWindows()) Assert.Null(change);
            else Assert.True(Assert.IsType<Button>(change).IsEnabled);
            if (managed) Assert.Contains(settings.GetLogicalDescendants().OfType<TextBlock>(),
                text => text.Text == "업데이트 서비스에서 관리");
        }
        finally { settings.Close(); window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false, false, "선택된 폴더가 없습니다")]
    [InlineData(false, true, "현재 설정과 같은 폴더")]
    [InlineData(true, false, "업데이트 서비스에서 관리")]
    public async Task LocationDialogExplainsWhyItDidNotChangeTheConfiguration(bool managed, bool currentFolder, string message)
    {
        using var fixture = new Fixture();
        var config = new LauncherConfig
        {
            DeploymentMode = managed ? "managed-agent" : "portable",
            ProjectId = "demo", Projects = [new() { ProjectId = "demo" }]
        };
        await JsonFiles.WriteAsync(fixture.ConfigPath, config);
        var before = await File.ReadAllBytesAsync(fixture.ConfigPath);
        var model = new LauncherDashboardViewModel(LauncherEdition.General)
        {
            Config = config, GeneralState = GeneralLauncherState.NotInstalled
        };
        var window = new MainWindow(new(fixture.ConfigPath, LauncherConfigSource.Explicit, true), model, new(), false);
        window.Show();
        var picks = 0;
        var opened = window.ShowInstallLocationAsync(window, _ =>
        {
            picks++;
            return Task.FromResult<string?>(currentFolder ? fixture.OldRoot : null);
        });
        var dialog = Assert.Single(window.OwnedWindows);
        try
        {
            await window.ShowInstallLocationAsync(window);
            Assert.Same(dialog, Assert.Single(window.OwnedWindows));
            var change = dialog.GetLogicalDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "install-location-change");
            Assert.True(change.IsEnabled);
            change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var feedback = dialog.GetLogicalDescendants().OfType<TextBlock>().Single(text =>
                AutomationProperties.GetAutomationId(text) == "install-location-feedback");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            while (!change.IsEnabled || string.IsNullOrEmpty(feedback.Text))
                await Task.Delay(20, timeout.Token);
            Assert.Contains(message, feedback.Text, StringComparison.Ordinal);
            Assert.Equal(managed ? 0 : 1, picks);
            Assert.Equal(before, await File.ReadAllBytesAsync(fixture.ConfigPath));
            Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.TargetRoot));
        }
        finally
        {
            dialog.Close();
            await opened;
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task LocationDialogPreflightShowsOverlapWithoutOpeningConfirmationOrRequestingTheManifest()
    {
        using var fixture = new Fixture();
        var config = new LauncherConfig
        {
            ProjectId = "demo", Projects = [new() { ProjectId = "demo" }],
            LogDir = fixture.TargetRoot, ManifestUrl = "https://fixture.invalid/manifest.json"
        };
        await JsonFiles.WriteAsync(fixture.ConfigPath, config);
        var before = await File.ReadAllBytesAsync(fixture.ConfigPath);
        var model = new LauncherDashboardViewModel(LauncherEdition.General)
        { Config = config, GeneralState = GeneralLauncherState.NotInstalled };
        var window = new MainWindow(new(fixture.ConfigPath, LauncherConfigSource.Explicit, true), model, new(), false);
        window.Show();
        var opened = window.ShowInstallLocationAsync(window, _ => Task.FromResult<string?>(fixture.TargetRoot));
        var dialog = Assert.Single(window.OwnedWindows);
        try
        {
            var change = dialog.GetLogicalDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "install-location-change");
            var feedback = dialog.GetLogicalDescendants().OfType<TextBlock>().Single(text =>
                AutomationProperties.GetAutomationId(text) == "install-location-feedback");
            change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            while (!change.IsEnabled || string.IsNullOrEmpty(feedback.Text))
                await Task.Delay(20, timeout.Token);
            Assert.Contains("로그 폴더", feedback.Text);
            Assert.DoesNotContain(fixture.TargetRoot, feedback.Text);
            var details = dialog.GetLogicalDescendants().OfType<Expander>().Single(expander =>
                AutomationProperties.GetAutomationId(expander) == "install-location-path-details");
            Assert.False(details.IsExpanded);
            details.IsExpanded = true;
            Assert.Contains(fixture.TargetRoot, Assert.IsType<SelectableTextBlock>(details.Content).Text);
            Assert.Empty(dialog.OwnedWindows);
            Assert.Equal(before, await File.ReadAllBytesAsync(fixture.ConfigPath));
            Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.TargetRoot));
        }
        finally
        {
            dialog.Close();
            await opened;
            window.Close();
        }
    }

    [AvaloniaFact]
    public void StandaloneCatalogLocationUsesTheInstallationContextRatherThanTheDisplayedRelease()
    {
        using var fixture = new Fixture();
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var model = new LauncherDashboardViewModel(LauncherEdition.General)
        {
            Config = new()
            {
                ProjectId = "demo", CatalogUrl = "https://fixture.invalid/catalog",
                Projects = [new() { ProjectId = "demo" }]
            },
            Catalog = new()
            {
                Releases = [new()
                {
                    ProjectId = "demo", Environment = "prod", Channel = "stable", Version = "1.0.0",
                    Platform = platform, IsLatest = true
                }]
            }
        };
        var window = new MainWindow(new(fixture.ConfigPath, LauncherConfigSource.Explicit, false), model, new(), false);
        try
        {
            const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var context = Assert.IsType<LauncherUiOperationContext>(
                typeof(MainWindow).GetMethod("CaptureUiOperation", flags)!.Invoke(window, [null]));
            var display = Assert.IsType<LauncherUiOperationContext>(
                typeof(MainWindow).GetMethod("DisplaySelectionContext", flags, null, Type.EmptyTypes, null)!.Invoke(window, null));
            Assert.Null(context.Selection);
            Assert.Equal("1.0.0", display.Selection?.Version);
            var matches = typeof(MainWindow).GetMethod("IsSameInstallLocationSelection", flags)!;
            Assert.Equal(true, matches.Invoke(window, [model.Config, fixture.ConfigPath, context]));
            model.Config.Channel = "beta";
            Assert.Equal(false, matches.Invoke(window, [model.Config, fixture.ConfigPath, context]));
        }
        finally { window.Close(); }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("uedt-location-");
        public string ConfigPath => Path.Combine(_directory.FullName, "launcher.json");
        public string OldRoot => Path.Combine(_directory.FullName, "app");
        public string StateRoot => Path.Combine(_directory.FullName, ".state");
        public string TargetRoot => Path.Combine(_directory.FullName, "new");

        public Fixture() => Directory.CreateDirectory(TargetRoot);

        public PortableInstallLocation.Destination Destination(long bytes = 16)
        {
            var existing = new LauncherConfig { ProjectId = "demo", InstallDir = OldRoot, StateRootDir = StateRoot };
            LauncherPaths.ResolveInPlace(existing, ConfigPath);
            return new(TargetRoot, TargetRoot, StateRoot, existing.StagingDir, bytes,
                ["bin/game.exe"], [new("설정 파일", ConfigPath), new("상태 폴더", StateRoot)], existing);
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
