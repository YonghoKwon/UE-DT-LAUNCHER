using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Xunit;

namespace UeDtLauncher.Tests;

// CrashReporter skips concurrent reports process-wide, including reports from other CLI tests.
[Collection(ProcessAndStorageCollection.Name)]
public sealed class LauncherShortcutTests
{
    [Fact]
    public void EnrollmentDisambiguatesOnlyVerifiedDifferentLauncher()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory(privateStorage: true);
        var desktop = Directory.CreateDirectory(Path.Combine(root.Path, "desktop")).FullName;
        var programs = Directory.CreateDirectory(Path.Combine(root.Path, "programs")).FullName;
        var previous = Directory.CreateDirectory(Path.Combine(root.Path, "general")).FullName;
        var incoming = Directory.CreateDirectory(Path.Combine(root.Path, "developer")).FullName;
        var general = Path.Combine(previous, "UeDtLauncher.exe");
        var developer = Path.Combine(incoming, "UeDtLauncher.Developer.exe");
        File.Copy(ConsoleStreamsTests.Launcher, general);
        File.Copy(ConsoleStreamsTests.Launcher, developer);
        var generalConfig = Path.Combine(previous, "launcher.config.json");
        var developerConfig = Path.Combine(incoming, "launcher.config.json");
        File.WriteAllText(generalConfig, """{"clientProfile":"general"}""");
        File.WriteAllText(developerConfig, """{"clientProfile":"developer"}""");
        foreach (var path in new[] { general, developer, generalConfig, developerConfig }) SetCurrentOwner(path);

        var desktopOriginal = Path.Combine(desktop, "DT Launcher.lnk");
        using (var link = new WindowsShellLink
        {
            TargetPath = general, Arguments = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(generalConfig),
            WorkingDirectory = previous, Description = "UE-DT Launcher per-user shortcut"
        }) link.Save(desktopOriginal);
        SetCurrentOwner(desktopOriginal);
        var preserved = File.ReadAllBytes(desktopOriginal);
        var other = Path.Combine(programs, "DT Launcher (개발자).lnk");
        using (var link = new WindowsShellLink
        {
            TargetPath = general, WorkingDirectory = previous, Description = "unknown existing link"
        }) link.Save(other);
        var unknown = File.ReadAllBytes(other);
        var notice = EnrollmentWizard.CompleteWindowsShortcuts(developerConfig, diagnosticRoot: root.Path,
            disambiguateRegistration: true, locations: (developer, desktop, programs));
        var fallback = Path.Combine(desktop, WindowsIntegration.DisambiguatedShortcutName("DT Launcher", developer));
        Assert.Contains(desktopOriginal, notice.Notice);
        Assert.Contains("shortcut-conflict", notice.Notice);
        Assert.Equal(preserved, File.ReadAllBytes(desktopOriginal));
        Assert.Equal(unknown, File.ReadAllBytes(other));
        Assert.Contains(fallback, notice.Notice);
        Assert.True(WindowsIntegration.WithRegisteredLauncherShortcut(developer, developerConfig,
            path => path == fallback, desktop, programs));
        var registered = new UninstallRegistrations(developerConfig, incoming);
        registered.ReadShortcuts(desktop, recursive: false);
        Assert.Contains(registered.Shortcuts, entry => entry.Path == fallback && entry.ProductLink &&
            entry.Configuration == developerConfig && entry.Executable == developer);

    }

    [Fact]
    public void CorruptedOrUnreadableOtherRegistrationConfigPreservesOriginalAndCreatesNamedLinkWithReason()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory(privateStorage: true);
        var desktop = Directory.CreateDirectory(Path.Combine(root.Path, "desktop")).FullName;
        var programs = Directory.CreateDirectory(Path.Combine(root.Path, "programs")).FullName;
        var corruptedFolder = Directory.CreateDirectory(Path.Combine(root.Path, "old-corrupted")).FullName;
        var missingFolder = Directory.CreateDirectory(Path.Combine(root.Path, "old-missing")).FullName;
        var wrongEditionFolder = Directory.CreateDirectory(Path.Combine(root.Path, "old-wrong-edition")).FullName;
        var incoming = Directory.CreateDirectory(Path.Combine(root.Path, "new-install")).FullName;

        var oldExe1 = Path.Combine(corruptedFolder, "UeDtLauncher.exe");
        var oldExe2 = Path.Combine(missingFolder, "UeDtLauncher.exe");
        var oldExe3 = Path.Combine(wrongEditionFolder, "UeDtLauncher.exe");
        var newExe = Path.Combine(incoming, "UeDtLauncher.exe");
        foreach (var exe in new[] { oldExe1, oldExe2, oldExe3, newExe })
        {
            File.Copy(ConsoleStreamsTests.Launcher, exe);
            SetCurrentOwner(exe);
        }

        var corruptedConfig = Path.Combine(corruptedFolder, "launcher.config.json");
        var missingConfig = Path.Combine(missingFolder, "launcher.config.json");
        var wrongEditionConfig = Path.Combine(wrongEditionFolder, "launcher.config.json");
        var newConfig = Path.Combine(incoming, "launcher.config.json");
        File.WriteAllText(corruptedConfig, "{not-valid-json");
        File.WriteAllText(wrongEditionConfig, """{"clientProfile":"developer"}""");
        File.WriteAllText(newConfig, """{"clientProfile":"general"}""");
        foreach (var cfg in new[] { corruptedConfig, wrongEditionConfig, newConfig }) SetCurrentOwner(cfg);

        var desktopOriginal = Path.Combine(desktop, "DT Launcher.lnk");
        var programsOriginal = Path.Combine(programs, "DT Launcher.lnk");
        WriteProductLink(desktopOriginal, oldExe1, corruptedConfig, corruptedFolder);
        WriteProductLink(programsOriginal, oldExe2, missingConfig, missingFolder);
        var desktopBefore = File.ReadAllBytes(desktopOriginal);
        var programsBefore = File.ReadAllBytes(programsOriginal);

        // 1) Enrollment disambiguation path (disambiguateRegistration: true)
        var notice = EnrollmentWizard.CompleteWindowsShortcuts(newConfig, diagnosticRoot: root.Path,
            disambiguateRegistration: true, locations: (newExe, desktop, programs));
        var desktopFallback = Path.Combine(desktop, WindowsIntegration.DisambiguatedShortcutName("DT Launcher", newExe, desktop));
        var programsFallback = Path.Combine(programs, WindowsIntegration.DisambiguatedShortcutName("DT Launcher", newExe, programs));

        Assert.NotNull(notice.Notice);
        Assert.DoesNotContain("shortcut-conflict", notice.Notice);
        Assert.Contains(desktopOriginal, notice.Notice);
        Assert.Contains(programsOriginal, notice.Notice);
        Assert.Contains(desktopFallback, notice.Notice);
        Assert.Contains(programsFallback, notice.Notice);
        Assert.Contains("손상", notice.Notice);
        Assert.Contains("정리", notice.Notice);
        Assert.Equal(desktopBefore, File.ReadAllBytes(desktopOriginal));
        Assert.Equal(programsBefore, File.ReadAllBytes(programsOriginal));
        Assert.True(File.Exists(desktopFallback));
        Assert.True(File.Exists(programsFallback));
        Assert.Equal((newExe, "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(newConfig), incoming), ReadShortcut(desktopFallback));
        Assert.Equal((newExe, "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(newConfig), incoming), ReadShortcut(programsFallback));

        // 2) First-launch replaceVerified path with corrupted + wrong-edition configs
        var desktop2 = Directory.CreateDirectory(Path.Combine(root.Path, "desktop2")).FullName;
        var programs2 = Directory.CreateDirectory(Path.Combine(root.Path, "programs2")).FullName;
        var desktopOriginal2 = Path.Combine(desktop2, "DT Launcher.lnk");
        var programsOriginal2 = Path.Combine(programs2, "DT Launcher.lnk");
        WriteProductLink(desktopOriginal2, oldExe1, corruptedConfig, corruptedFolder);
        WriteProductLink(programsOriginal2, oldExe3, wrongEditionConfig, wrongEditionFolder);
        var desktop2Before = File.ReadAllBytes(desktopOriginal2);
        var programs2Before = File.ReadAllBytes(programsOriginal2);

        var result = WindowsIntegration.CreateLauncherShortcuts(newConfig, newExe, desktop2, programs2, replaceVerified: true);
        Assert.Empty(result.Failures);
        Assert.Equal(desktopOriginal2, result.PreservedPaths["desktop"]);
        Assert.Equal(programsOriginal2, result.PreservedPaths["start-menu"]);
        Assert.Equal(corruptedConfig, result.UnreadableRegistrationPaths["desktop"]);
        Assert.Equal(wrongEditionConfig, result.UnreadableRegistrationPaths["start-menu"]);
        Assert.Equal(desktop2Before, File.ReadAllBytes(desktopOriginal2));
        Assert.Equal(programs2Before, File.ReadAllBytes(programsOriginal2));
        Assert.Equal(2, result.Paths.Count);

        void WriteProductLink(string path, string target, string cfg, string workDir)
        {
            using var link = new WindowsShellLink
            {
                TargetPath = target,
                Arguments = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(cfg),
                WorkingDirectory = workDir,
                Description = "UE-DT Launcher per-user shortcut"
            };
            link.Save(path);
            SetCurrentOwner(path);
        }
    }

    [Fact]
    public void FirstLaunchBacksUpOnlyVerifiedSameRegistrationShortcut()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory(privateStorage: true);
        var desktop = Directory.CreateDirectory(Path.Combine(root.Path, "desktop")).FullName;
        var programs = Directory.CreateDirectory(Path.Combine(root.Path, "programs")).FullName;
        var oldFolder = Directory.CreateDirectory(Path.Combine(root.Path, "old")).FullName;
        var oldExecutable = Path.Combine(oldFolder, "UeDtLauncher.exe");
        var newExecutable = Path.Combine(root.Path, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, oldExecutable);
        File.Copy(ConsoleStreamsTests.Launcher, newExecutable);
        var config = Path.Combine(root.Path, "launcher.config.json");
        var otherConfig = Path.Combine(root.Path, "other.json");
        File.WriteAllText(config, "{}");
        File.WriteAllText(otherConfig, "{}");

        var desktopLink = Path.Combine(desktop, "DT Launcher.lnk");
        var programsLink = Path.Combine(programs, "DT Launcher.lnk");
        WriteLink(desktopLink, config);
        WriteLink(programsLink, otherConfig);
        var original = File.ReadAllBytes(desktopLink);
        var other = File.ReadAllBytes(programsLink);

        var result = WindowsIntegration.CreateLauncherShortcuts(config, newExecutable, desktop, programs, replaceVerified: true);
        var expectedProgramsFallback = Path.Combine(programs, WindowsIntegration.DisambiguatedShortcutName("DT Launcher", newExecutable));
        Assert.Empty(result.Failures);
        Assert.Equal([desktopLink, expectedProgramsFallback], result.Paths);
        Assert.Equal(programsLink, result.PreservedPaths["start-menu"]);
        Assert.Equal(original, File.ReadAllBytes(Assert.Single(result.BackupPaths).Value));
        Assert.Equal(other, File.ReadAllBytes(programsLink));
        using var current = new WindowsShellLink(desktopLink);
        Assert.Equal(newExecutable, current.TargetPath, ignoreCase: true);
        using var fallback = new WindowsShellLink(expectedProgramsFallback);
        Assert.Equal(newExecutable, fallback.TargetPath, ignoreCase: true);

        void WriteLink(string path, string registration)
        {
            using var link = new WindowsShellLink
            {
                TargetPath = oldExecutable, WorkingDirectory = root.Path,
                Arguments = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(registration),
                Description = "UE-DT Launcher per-user shortcut"
            };
            link.Save(path);
            SetCurrentOwner(path);
        }
    }

    [Fact]
    public async Task ShortcutMigratesMatchingLegacyLinksAndTargetsTheFixedEntry()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory();
        var desktop = Path.Combine(root.Path, "desktop");
        var programs = Path.Combine(root.Path, "programs");
        var first = MakeFile("처음 설치", "UeDtLauncher.exe");
        using var update = new PortableLauncherUpdateTests.Fixture(root: Path.GetDirectoryName(first)!);
        var slot = await CreateConfirmedSlotAsync(update);
        var second = MakeFile("새 설치", "UeDtLauncher.exe");
        var config = MakeFile("설정 폴더", "사용자.json");
        var arguments = "shortcut-gui --config \"" + config + "\"";
        Directory.CreateDirectory(desktop);
        Directory.CreateDirectory(programs);
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config.ToUpperInvariant())));
        var legacyName = $"DT Launcher - {digest[..12]}.lnk";
        var desktopLegacy = Path.Combine(desktop, legacyName);
        var unrelatedLegacy = Path.Combine(programs, legacyName);
        using (var legacy = new WindowsShellLink { TargetPath = first, Arguments = "gui --config \"" + config + "\"",
            WorkingDirectory = Path.GetDirectoryName(config)!, Description = "UE-DT Launcher per-user shortcut" })
            legacy.Save(desktopLegacy);
        SetCurrentOwner(desktopLegacy);
        using (var unrelated = new WindowsShellLink { TargetPath = first, Arguments = "gui --config \"" + config + "\"",
            WorkingDirectory = Path.GetDirectoryName(config)! })
            unrelated.Save(unrelatedLegacy);

        var registered = WindowsIntegration.CreateLauncherShortcuts(config, slot, desktop, programs);
        Assert.Empty(registered.Failures);
        Assert.Equal(2, registered.Paths.Count);
        Assert.False(File.Exists(desktopLegacy));
        Assert.True(File.Exists(unrelatedLegacy));
        foreach (var path in registered.Paths)
        {
            Assert.Equal("DT Launcher.lnk", Path.GetFileName(path));
            Assert.Equal((first, arguments, Path.GetDirectoryName(config)), ReadShortcut(path));
        }
        Assert.True(WindowsIntegration.WithRegisteredLauncherShortcut(first, config,
            shortcut => shortcut == registered.Paths[0], desktop, programs));

        var repeated = WindowsIntegration.CreateLauncherShortcuts(config, slot, desktop, programs);
        Assert.Empty(repeated.Failures);
        Assert.Equal(registered.Paths, repeated.Paths);
        var workingDirectory = Path.Combine(root.Path, "custom");
        using (var previousLink = new WindowsShellLink(registered.Paths[0]))
        {
            previousLink.WorkingDirectory = workingDirectory;
            previousLink.Save(registered.Paths[0]);
        }
        var moved = WindowsIntegration.CreateLauncherShortcuts(config, second, desktop, programs);
        Assert.Equal(2, moved.Failures.Count);
        Assert.All(moved.Failures, failure => Assert.Equal("shortcut-conflict", failure.Code));
        Assert.Empty(moved.Paths);
        Assert.Equal((first, arguments, workingDirectory), ReadShortcut(registered.Paths[0]));
        Assert.Equal((first, arguments, Path.GetDirectoryName(config)), ReadShortcut(registered.Paths[1]));
        Assert.True(WindowsIntegration.WithRegisteredLauncherShortcut(first, config,
            shortcut => shortcut == registered.Paths[1], desktop, programs));

        var collision = File.ReadAllBytes(registered.Paths[0]);
        File.Delete(registered.Paths[0]);
        using (var other = new WindowsShellLink { TargetPath = first, Arguments = arguments, WorkingDirectory = Path.GetDirectoryName(config)! })
            other.Save(registered.Paths[0]);
        var differentLink = File.ReadAllBytes(registered.Paths[0]);
        Assert.NotEqual(collision, differentLink);
        var partial = WindowsIntegration.CreateLauncherShortcuts(config, first, desktop, programs);
        Assert.Equal(new LauncherShortcutFailure("desktop", "shortcut-conflict"), Assert.Single(partial.Failures));
        Assert.Equal(registered.Paths[1], Assert.Single(partial.Paths));
        Assert.Equal(differentLink, File.ReadAllBytes(registered.Paths[0]));

        var otherConfig = MakeFile("다른 설정", "config.json");
        Assert.False(WindowsIntegration.WithRegisteredLauncherShortcut(first, otherConfig,
            _ => throw new InvalidOperationException("Unexpected shortcut dispatch."), desktop, programs));
        var kept = WindowsIntegration.CreateLauncherShortcuts(otherConfig, first, desktop, programs);
        Assert.Empty(kept.Paths);
        Assert.Contains(new LauncherShortcutFailure("start-menu", "shortcut-profile-conflict"), kept.Failures);
        Assert.Equal((first, arguments, Path.GetDirectoryName(config)), ReadShortcut(registered.Paths[1]));
        var switched = WindowsIntegration.CreateLauncherShortcuts(otherConfig, first, desktop, programs, switchProfile: true);
        Assert.Empty(switched.Paths);
        Assert.Contains(new LauncherShortcutFailure("start-menu", "shortcut-profile-conflict"), switched.Failures);
        Assert.Equal((first, arguments, Path.GetDirectoryName(config)), ReadShortcut(registered.Paths[1]));
        Assert.Equal(differentLink, File.ReadAllBytes(registered.Paths[0]));
        var enrollment = WindowsIntegration.CreateLauncherShortcuts(otherConfig, first, desktop, programs,
            disambiguateRegistration: true);
        Assert.Empty(enrollment.Paths);
        Assert.Contains(new LauncherShortcutFailure("start-menu", "shortcut-profile-conflict"), enrollment.Failures);
        Assert.Equal((first, arguments, Path.GetDirectoryName(config)), ReadShortcut(registered.Paths[1]));

        var developer = MakeFile("개발자 설치", "UeDtLauncher.Developer.exe");
        var developerLinks = WindowsIntegration.CreateLauncherShortcuts(config, developer, desktop, programs);
        Assert.Equal(new LauncherShortcutFailure("desktop", "shortcut-conflict"), Assert.Single(developerLinks.Failures));
        Assert.Equal(differentLink, File.ReadAllBytes(registered.Paths[0]));
        Assert.All(developerLinks.Paths, path => Assert.Equal("DT Launcher (개발자).lnk", Path.GetFileName(path)));
        var emptyDesktop = Directory.CreateDirectory(Path.Combine(root.Path, "developer-desktop")).FullName;
        var oldDeveloperDesktop = Path.Combine(emptyDesktop, "DT Launcher (개발자).lnk");
        File.Copy(Assert.Single(developerLinks.Paths), oldDeveloperDesktop);
        SetCurrentOwner(oldDeveloperDesktop);
        var developerDesktop = WindowsIntegration.CreateLauncherShortcuts(config, developer, emptyDesktop, programs);
        Assert.Empty(developerDesktop.Failures);
        Assert.Contains(Path.Combine(emptyDesktop, "DT Launcher.lnk"), developerDesktop.Paths);
        Assert.False(File.Exists(oldDeveloperDesktop));

        string MakeFile(string folder, string name)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root.Path, folder));
            var file = Path.Combine(directory.FullName, name);
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) File.Copy(ConsoleStreamsTests.Launcher, file);
            else File.WriteAllText(file, "{}");
            return file;
        }
    }

    internal static void SetCurrentOwner(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = WindowsIdentity.GetCurrent();
        var file = new FileInfo(path);
        var acl = file.GetAccessControl(AccessControlSections.Owner);
        if (identity.User!.Equals(acl.GetOwner(typeof(SecurityIdentifier)))) return;
        acl.SetOwner(identity.User);
        file.SetAccessControl(acl);
    }

    [Fact]
    public void StartupCleansOnlyOwnedTemporaryLinksForThisLauncher()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory();
        var executable = Path.Combine(root.Path, "UeDtLauncher.exe");
        var foreign = Path.Combine(root.Path, "other.exe");
        var config = Path.Combine(root.Path, "launcher.json");
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User!;
        File.Copy(ConsoleStreamsTests.Launcher, executable);
        File.Copy(ConsoleStreamsTests.Launcher, foreign);
        var legacy = WriteLink(Guid.NewGuid().ToString("N"), executable, "UE-DT Launcher per-user shortcut");
        var current = WriteLink(".dt-launcher-" + Guid.NewGuid().ToString("N"), executable, "UE-DT Launcher per-user shortcut");
        var regular = WriteLink("DT Launcher", executable, "UE-DT Launcher per-user shortcut");
        var unrelated = WriteLink(Guid.NewGuid().ToString("N"), executable, "Unrelated");
        var differentTarget = WriteLink(Guid.NewGuid().ToString("N"), foreign, "UE-DT Launcher per-user shortcut");

        WindowsIntegration.CleanInterruptedLinks(root.Path, executable);
        Assert.False(File.Exists(legacy));
        Assert.False(File.Exists(current));
        Assert.True(File.Exists(regular));
        Assert.True(File.Exists(unrelated));
        Assert.True(File.Exists(differentTarget));

        string WriteLink(string name, string target, string description)
        {
            var path = Path.Combine(root.Path, name + ".lnk");
            using var link = new WindowsShellLink { TargetPath = target, Description = description,
                Arguments = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(config), WorkingDirectory = root.Path };
            link.Save(path);
            var file = new FileInfo(path);
            var security = file.GetAccessControl(AccessControlSections.Owner);
            if (!owner.Equals(security.GetOwner(typeof(SecurityIdentifier))))
            {
                security.SetOwner(owner);
                file.SetAccessControl(security);
            }
            Assert.Equal(owner, file.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
            return path;
        }
    }

    [Fact]
    public void AShortcutReplacedAfterInspectionIsPreserved()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory();
        using var identity = WindowsIdentity.GetCurrent();
        var path = Path.Combine(root.Path, "shortcut.lnk");
        var previous = Path.Combine(root.Path, "old.lnk");
        var executable = Path.Combine(root.Path, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, executable);
        Write("UE-DT Launcher per-user shortcut");
        byte[]? replacement = null;
        Assert.False(WindowsIntegration.ChangeVerifiedLink(path,
            link => OperatingSystem.IsWindows() && link.TargetPath == executable &&
                link.Description == "UE-DT Launcher per-user shortcut",
            identity.User, null, WindowsPathLease.DeleteVerifiedFile, afterInspection: () =>
            {
                File.Move(path, previous);
                Write("user edited");
                replacement = File.ReadAllBytes(path);
            }));
        Assert.Equal(replacement, File.ReadAllBytes(path));
        Assert.True(File.Exists(previous));

        void Write(string description)
        {
            using var link = new WindowsShellLink { TargetPath = executable, Description = description };
            link.Save(path);
            SetCurrentOwner(path);
        }
    }

    [Fact]
    public void LegacyLinkFromAnotherInstallationOrWithAUserEditedWorkingDirectoryIsKept()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory();
        var desktop = Directory.CreateDirectory(Path.Combine(root.Path, "desktop")).FullName;
        var programs = Directory.CreateDirectory(Path.Combine(root.Path, "programs")).FullName;
        var first = Path.Combine(root.Path, "UeDtLauncher.exe");
        var second = Path.Combine(Directory.CreateDirectory(Path.Combine(root.Path, "other")).FullName, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, first);
        File.Copy(ConsoleStreamsTests.Launcher, second);
        var config = Path.Combine(root.Path, "registered.json");
        File.WriteAllText(config, "{}");
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config.ToUpperInvariant())));
        var legacyName = $"DT Launcher - {digest[..12]}.lnk";
        var sameConfig = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(config);
        var otherInstall = Path.Combine(desktop, legacyName);
        var userEdited = Path.Combine(programs, legacyName);
        using (var link = new WindowsShellLink { TargetPath = second, Arguments = sameConfig, WorkingDirectory = root.Path })
            link.Save(otherInstall);
        using (var link = new WindowsShellLink { TargetPath = first, Arguments = sameConfig, WorkingDirectory = desktop })
            link.Save(userEdited);
        var otherBefore = File.ReadAllBytes(otherInstall);
        var editedBefore = File.ReadAllBytes(userEdited);

        var result = WindowsIntegration.CreateLauncherShortcuts(config, first, desktop, programs);
        Assert.Empty(result.Failures);
        Assert.Equal(2, result.Paths.Count);
        Assert.Equal(otherBefore, File.ReadAllBytes(otherInstall));
        Assert.Equal(editedBefore, File.ReadAllBytes(userEdited));
    }

    [Fact]
    public async Task CurrentSlotRejectsAnOlderFixedEntryAndExplicitShortcutSkipsOlderSlots()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory();
        using var update = new PortableLauncherUpdateTests.Fixture(root: Path.Combine(root.Path, "fixed"));
        var old = Path.Combine(update.Root, "UeDtLauncher.exe");
        File.Copy(Environment.ProcessPath!, old);
        var slot = await CreateConfirmedSlotAsync(update);
        var config = Path.Combine(root.Path, "selection.json");
        File.WriteAllText(config, "{}");
        var desktop = Path.Combine(root.Path, "desktop");
        var programs = Path.Combine(root.Path, "programs");

        var result = WindowsIntegration.CreateLauncherShortcuts(config, slot, desktop, programs);
        Assert.Empty(result.Paths);
        Assert.Equal(new LauncherShortcutFailure("launcher", "shortcut-launcher-upgrade-required"), Assert.Single(result.Failures));
        Assert.False(Directory.Exists(desktop));
        Assert.False(Directory.Exists(programs));
        Assert.False(LauncherUpdateStartup.CanDelegateLauncherStart(old, configBoundShortcut: true));
        Assert.True(LauncherUpdateStartup.CanDelegateLauncherStart(slot, configBoundShortcut: true));
        Assert.True(LauncherUpdateStartup.CanDelegateLauncherStart(old, configBoundShortcut: false));

        var shortcutArgs = new[] { "shortcut-gui", "--config", config };
        Assert.True(LauncherUpdateStartup.WantsGui(shortcutArgs));
        Assert.Equal(new[] { "--config", config }, Program.GuiArgs(shortcutArgs));
        Assert.False(LauncherUpdateStartup.WantsGui(["shortcut-gui"]));
    }

    private static async Task<string> CreateConfirmedSlotAsync(PortableLauncherUpdateTests.Fixture fixture)
    {
        using var timeout = new CancellationTokenSource();
        using var client = fixture.Client(null, timeout, generalPayload: await File.ReadAllBytesAsync(ConsoleStreamsTests.Launcher));
        await fixture.Update.StageAsync(fixture.Config, "1.0.0", timeout.Token, client);
        var slot = Assert.IsType<LauncherUpdateSlot>(fixture.Update.ReadState().Pending);
        fixture.Update.Save(fixture.Update.ReadState() with { Trial = slot });
        var attempt = Guid.NewGuid().ToString("N");
        fixture.WriteCandidateProof(slot, attempt);
        fixture.ConfirmAndCommit(slot, attempt);
        return fixture.Update.Executable(slot);
    }

    [Fact]
    public void OrdinaryPortableShortcutKeepsItsEntryInsideLauncherVersions()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempDirectory();
        File.Copy(Environment.ProcessPath!, Path.Combine(root.Path, "UeDtLauncher.exe"));
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "launcher-versions", "portable")).FullName;
        var executable = Path.Combine(directory, "UeDtLauncher.exe");
        var config = Path.Combine(directory, "launcher.config.json");
        File.Copy(ConsoleStreamsTests.Launcher, executable);
        File.WriteAllText(config, "{}");
        var result = WindowsIntegration.CreateLauncherShortcuts(config, executable,
            Path.Combine(root.Path, "desktop"), Path.Combine(root.Path, "programs"));
        Assert.Empty(result.Failures);
        Assert.Equal(2, result.Paths.Count);
        foreach (var link in result.Paths) Assert.Equal(executable, ReadShortcut(link).Item1);
    }

    [Fact]
    public void ShortcutFailuresRecordTheSameSupportIdAndOnlyTheFixedCodes()
    {
        using var root = new TempDirectory();
        using var errors = new StringWriter();
        Program.WriteShortcutFailures([new("desktop", "file-access-denied"), new("start-menu", "storage-failed")], errors, root.Path);
        var log = Assert.Single(Directory.EnumerateFiles(root.Path, "crash-*.json"));
        using var document = JsonDocument.Parse(File.ReadAllText(log));
        var lines = errors.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        var id = Regex.Match(lines[0], "지원 ID: ([a-f0-9]{32})$").Groups[1].Value;
        Assert.NotEmpty(id);
        Assert.EndsWith(id, lines[1]);
        Assert.Equal("shortcuts-create:" + id, document.RootElement.GetProperty("source").GetString());
        Assert.Equal("desktop/file-access-denied, start-menu/storage-failed", document.RootElement.GetProperty("message").GetString());
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (string, string, string?) ReadShortcut(string path)
    {
        using var shortcut = new WindowsShellLink(path);
        return (shortcut.TargetPath, shortcut.Arguments, shortcut.WorkingDirectory);
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory;

        internal TempDirectory(bool privateStorage = false)
        {
            if (privateStorage && OperatingSystem.IsWindows())
            {
                var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "uedt-shortcut-" + Guid.NewGuid().ToString("N"));
                WindowsPortableStorage.EnsurePrivateDirectory(path);
                _directory = new DirectoryInfo(path);
            }
            else _directory = Directory.CreateTempSubdirectory("uedt-shortcut-");
        }

        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }
}
