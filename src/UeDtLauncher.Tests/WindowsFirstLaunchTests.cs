using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class WindowsFirstLaunchTests
{
    private const string TestVersion = "2.0.0";
    private static readonly string TestCommit = new('a', 40);
    private static readonly string TestBuild = TestVersion + "+" + TestCommit;

    [AvaloniaFact]
    public async Task H2_MainScreenUpdateCheckCompletesPendingFirstLaunch()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("h2-main-check");
        var config = Path.Combine(root.Path, "launcher.config.json");
        await File.WriteAllTextAsync(config, "{}");
        var profile = Path.Combine(root.Path, "company-enrollment.json");
        await File.WriteAllTextAsync(profile, "{}");
        await WindowsFirstLaunch.RememberProfileAsync(config, profile);
        Assert.True(WindowsFirstLaunch.IsPending(config));

        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new MainWindow(new(config, LauncherConfigSource.Explicit, true), null, new(), false,
            preferencesPath: Path.Combine(root.Path, "ui.json"));
        window.VerifyUpdateForTest = (_, _) =>
        {
            done.TrySetResult(true);
            return Task.FromResult(new Program.UpdateCheckResult(0, Slot: "base", Doctor: "ok", CheckedVersion: "1.2.1"));
        };
        try
        {
            window.Show();
            window.ShowLauncherUpdateCheck(requireFirstLaunchBase: false);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (var i = 0; i < 20 && WindowsFirstLaunch.IsPending(config); i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(25);
            }
            Assert.False(WindowsFirstLaunch.IsPending(config));
            Assert.True(WindowsFirstLaunch.IsKnown(config));
        }
        finally
        {
            LauncherUpdateStartup.SetFirstLaunchPending(false);
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task H2_FirstLaunchDialogUpdateCheckCompletesPendingAndUnverifiedMainCheckDoesNot()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("h2-both-paths");
        var config = Path.Combine(root.Path, "launcher.config.json");
        await File.WriteAllTextAsync(config, "{}");
        var profile = Path.Combine(root.Path, "company-enrollment.json");
        await File.WriteAllTextAsync(profile, "{}");
        await WindowsFirstLaunch.RememberProfileAsync(config, profile);

        var window = new MainWindow(new(config, LauncherConfigSource.Explicit, true), null, new(), false,
            preferencesPath: Path.Combine(root.Path, "ui.json"));
        try
        {
            window.Show();

            // 1) Main screen check when base approval is missing (slot=absent, rc=5) must NOT complete
            var unverifiedDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            window.VerifyUpdateForTest = (_, _) =>
            {
                unverifiedDone.TrySetResult(true);
                return Task.FromResult(new Program.UpdateCheckResult(5, Slot: "absent", Doctor: "skipped"));
            };
            window.ShowLauncherUpdateCheck(requireFirstLaunchBase: false);
            await unverifiedDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (var i = 0; i < 10; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(20);
            }
            Assert.True(WindowsFirstLaunch.IsPending(config));
            foreach (var owned in window.OwnedWindows.ToArray()) owned.Close();

            // 2) First-launch dialog check (requireFirstLaunchBase: true) with slot=base, doctor=ok completes
            var firstLaunchDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            window.VerifyUpdateForTest = (_, _) =>
            {
                firstLaunchDone.TrySetResult(true);
                return Task.FromResult(new Program.UpdateCheckResult(0, Slot: "base", Doctor: "ok", CheckedVersion: "1.2.1"));
            };
            window.ShowLauncherUpdateCheck(requireFirstLaunchBase: true);
            await firstLaunchDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (var i = 0; i < 20 && WindowsFirstLaunch.IsPending(config); i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(25);
            }
            Assert.False(WindowsFirstLaunch.IsPending(config));
            Assert.True(WindowsFirstLaunch.IsKnown(config));
        }
        finally
        {
            LauncherUpdateStartup.SetFirstLaunchPending(false);
            window.Close();
        }
    }

    [Fact]
    public void H2_SelfUpdatePendingHoldAnnouncesOnManualCheckAndReleasesOnCompletion()
    {
        if (!OperatingSystem.IsWindows()) return;
        string? announced = null;
        void OnFailure(string notice) => announced = notice;
        LauncherUpdateStartup.StartupCheckFailed += OnFailure;
        try
        {
            LauncherUpdateStartup.SetFirstLaunchPending(true);
            Assert.True(LauncherUpdateStartup.IsFirstLaunchPending);
            Assert.Equal(LauncherUpdateStartup.FirstLaunchPendingNotice, LauncherUpdateStartup.Notice());

            LauncherUpdateStartup.BeginStaging(manual: true);
            Assert.Equal(LauncherUpdateStartup.FirstLaunchPendingNotice, announced);

            LauncherUpdateStartup.OnFirstLaunchCompleted("");
            Assert.False(LauncherUpdateStartup.IsFirstLaunchPending);
            Assert.NotEqual(LauncherUpdateStartup.FirstLaunchPendingNotice, LauncherUpdateStartup.Notice());
        }
        finally
        {
            LauncherUpdateStartup.StartupCheckFailed -= OnFailure;
            LauncherUpdateStartup.SetFirstLaunchPending(false);
        }
    }

    [Fact]
    public void M3_OtherRegistrationConflictCreatesFolderNamedLinkAndDeletedTargetIsConflict()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("new-install");
        var desktop = Directory.CreateDirectory(Path.Combine(root.Path, "desktop")).FullName;
        var programs = Directory.CreateDirectory(Path.Combine(root.Path, "programs")).FullName;
        var startup = Directory.CreateDirectory(Path.Combine(root.Path, "startup")).FullName;
        var oldFolder = Directory.CreateDirectory(Path.Combine(root.Path, "old-install")).FullName;
        var deletedFolder = Directory.CreateDirectory(Path.Combine(root.Path, "deleted-install")).FullName;
        var oldExecutable = Path.Combine(oldFolder, "UeDtLauncher.exe");
        var deletedExecutable = Path.Combine(deletedFolder, "UeDtLauncher.exe");
        var newExecutable = Path.Combine(root.Path, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, oldExecutable);
        File.Copy(ConsoleStreamsTests.Launcher, deletedExecutable);
        File.Copy(ConsoleStreamsTests.Launcher, newExecutable);

        var config = Path.Combine(root.Path, "launcher.config.json");
        var otherConfig = Path.Combine(oldFolder, "launcher.config.json");
        File.WriteAllText(config, "{}");
        File.WriteAllText(otherConfig, "{}");

        // Desktop: same registration link whose target EXE was deleted -> should be shortcut-conflict, not storage-failed
        var desktopLink = Path.Combine(desktop, "DT Launcher.lnk");
        WriteLink(desktopLink, deletedExecutable, config, root.Path);
        File.Delete(deletedExecutable);

        // Start Menu: another registration's link -> should preserve original and create folder-named link
        var programsLink = Path.Combine(programs, "DT Launcher.lnk");
        WriteLink(programsLink, oldExecutable, otherConfig, oldFolder);
        var originalOtherBytes = File.ReadAllBytes(programsLink);

        var result = WindowsIntegration.CreateLauncherShortcuts(config, newExecutable, desktop, programs, replaceVerified: true);

        Assert.Contains(new LauncherShortcutFailure("desktop", "shortcut-conflict"), result.Failures);
        Assert.Equal(originalOtherBytes, File.ReadAllBytes(programsLink));
        Assert.Equal(programsLink, result.PreservedPaths["start-menu"]);
        var expectedFallback = Path.Combine(programs, $"DT Launcher ({Path.GetFileName(root.Path)}).lnk");
        Assert.Contains(expectedFallback, result.Paths);
        Assert.True(File.Exists(expectedFallback));

        // Idempotent re-run recognizes the folder-named link without creating backups
        var repeated = WindowsIntegration.CreateLauncherShortcuts(config, newExecutable, desktop, programs, replaceVerified: true);
        Assert.Contains(expectedFallback, repeated.Paths);
        Assert.Empty(repeated.BackupPaths);

        // Auto-apply restart lookup recognizes folder-named link in Start Menu and Startup folder
        Assert.True(WindowsIntegration.WithRegisteredLauncherShortcut(newExecutable, config,
            shortcut => SafePath.FileSystemComparer.Equals(shortcut, expectedFallback), desktop, programs, startup));

        var startupFallback = Path.Combine(startup, Path.GetFileName(expectedFallback));
        File.Copy(expectedFallback, startupFallback);
        SetCurrentOwner(startupFallback);
        var emptyDir = Directory.CreateDirectory(Path.Combine(root.Path, "empty")).FullName;
        Assert.True(WindowsIntegration.WithRegisteredLauncherShortcut(newExecutable, config,
            shortcut => SafePath.FileSystemComparer.Equals(shortcut, startupFallback), emptyDir, emptyDir, startup));
    }

    [Fact]
    public void M3_FallbackNameAlsoOccupiedPreservesBothAndReportsFallbackConflict()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("conflict-folder");
        var desktop = Directory.CreateDirectory(Path.Combine(root.Path, "desktop")).FullName;
        var programs = Directory.CreateDirectory(Path.Combine(root.Path, "programs")).FullName;
        var otherFolder = Directory.CreateDirectory(Path.Combine(root.Path, "other-a")).FullName;
        var thirdFolder = Directory.CreateDirectory(Path.Combine(root.Path, "other-b")).FullName;
        var otherExecutable = Path.Combine(otherFolder, "UeDtLauncher.exe");
        var thirdExecutable = Path.Combine(thirdFolder, "UeDtLauncher.exe");
        var newExecutable = Path.Combine(root.Path, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, otherExecutable);
        File.Copy(ConsoleStreamsTests.Launcher, thirdExecutable);
        File.Copy(ConsoleStreamsTests.Launcher, newExecutable);

        var config = Path.Combine(root.Path, "launcher.config.json");
        var otherConfig = Path.Combine(otherFolder, "launcher.config.json");
        var thirdConfig = Path.Combine(thirdFolder, "launcher.config.json");
        File.WriteAllText(config, "{}");
        File.WriteAllText(otherConfig, "{}");
        File.WriteAllText(thirdConfig, "{}");

        var primary = Path.Combine(desktop, "DT Launcher.lnk");
        var fallback = Path.Combine(desktop, $"DT Launcher ({Path.GetFileName(root.Path)}).lnk");
        WriteLink(primary, otherExecutable, otherConfig, otherFolder);
        WriteLink(fallback, thirdExecutable, thirdConfig, thirdFolder);
        var primaryBefore = File.ReadAllBytes(primary);
        var fallbackBefore = File.ReadAllBytes(fallback);

        var result = WindowsIntegration.CreateLauncherShortcuts(config, newExecutable, desktop, programs, replaceVerified: true);

        Assert.Contains(new LauncherShortcutFailure("desktop", "shortcut-fallback-conflict"), result.Failures);
        Assert.Equal(primary, result.PreservedPaths["desktop"]);
        Assert.Equal(fallback, result.ConflictPaths["desktop"]);
        Assert.Equal(primaryBefore, File.ReadAllBytes(primary));
        Assert.Equal(fallbackBefore, File.ReadAllBytes(fallback));
        Assert.Single(result.Paths); // start-menu still succeeded
    }

    [Fact]
    public async Task M4_RememberProfileUpdatesWhenNoActiveSessionAfterResetAndProtectsActiveSession()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("m4-reset");
        var config = Path.Combine(root.Path, "launcher.config.json");
        var profileA = Path.Combine(root.Path, "company-enrollment-a.json");
        var profileB = Path.Combine(root.Path, "company-enrollment-b.json");
        File.WriteAllText(profileA, "{}");
        File.WriteAllText(profileB, "{}");

        await WindowsFirstLaunch.RememberProfileAsync(config, profileA);
        Assert.Equal(profileA, WindowsFirstLaunch.RememberedProfile(config));

        // Clear on reset returns null for RememberedProfile while keeping IsPending true
        await WindowsFirstLaunch.ClearRememberedProfileAsync(config);
        Assert.True(WindowsFirstLaunch.IsPending(config));
        Assert.Null(WindowsFirstLaunch.RememberedProfile(config));

        // After reset (no session.json), selecting a different profile updates the remembered profile
        await WindowsFirstLaunch.RememberProfileAsync(config, profileB);
        Assert.Equal(profileB, WindowsFirstLaunch.RememberedProfile(config));

        // When an active session.json exists, RememberProfileAsync must NOT overwrite the remembered profile
        var sessionDir = Directory.CreateDirectory(config + ".enrollment").FullName;
        File.WriteAllText(Path.Combine(sessionDir, EnrollmentWizard.SessionFileName), "{}");
        await WindowsFirstLaunch.RememberProfileAsync(config, profileA);
        Assert.Equal(profileB, WindowsFirstLaunch.RememberedProfile(config));
    }

    [Fact]
    public void L4_RecreatingSameReplaceableShortcutDoesNotCreateDuplicateBackup()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("l4-backup");
        var desktop = Directory.CreateDirectory(Path.Combine(root.Path, "desktop")).FullName;
        var programs = Directory.CreateDirectory(Path.Combine(root.Path, "programs")).FullName;
        var oldFolder = Directory.CreateDirectory(Path.Combine(root.Path, "old")).FullName;
        var oldExecutable = Path.Combine(oldFolder, "UeDtLauncher.exe");
        var newExecutable = Path.Combine(root.Path, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, oldExecutable);
        File.Copy(ConsoleStreamsTests.Launcher, newExecutable);
        var config = Path.Combine(root.Path, "launcher.config.json");
        File.WriteAllText(config, "{}");

        var desktopLink = Path.Combine(desktop, "DT Launcher.lnk");
        WriteLink(desktopLink, oldExecutable, config, root.Path);
        var oldLinkBytes = File.ReadAllBytes(desktopLink);

        var first = WindowsIntegration.CreateLauncherShortcuts(config, newExecutable, desktop, programs, replaceVerified: true);
        Assert.Empty(first.Failures);
        var firstBackup = Assert.Single(first.BackupPaths).Value;
        Assert.True(File.Exists(firstBackup));
        var firstBackupBytes = File.ReadAllBytes(firstBackup);

        // Simulate the same replaceable link reappearing
        File.WriteAllBytes(desktopLink, oldLinkBytes);
        SetCurrentOwner(desktopLink);

        var second = WindowsIntegration.CreateLauncherShortcuts(config, newExecutable, desktop, programs, replaceVerified: true);
        Assert.Empty(second.Failures);
        var backups = Directory.GetFiles(desktop, "DT Launcher - 이전 *.lnk");
        Assert.Single(backups);
        Assert.True(File.Exists(firstBackup));
        Assert.Equal(firstBackupBytes, File.ReadAllBytes(firstBackup));
        using var current = new WindowsShellLink(desktopLink);
        Assert.Equal(newExecutable, current.TargetPath, ignoreCase: true);
    }

    [Fact]
    public async Task M5_VerifyAsyncCreatesReusesAndPreservesMismatchedApprovalRecord()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("m5-verify");
        var executable = Path.Combine(root.Path, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, executable);
        var exeBytes = await File.ReadAllBytesAsync(executable);

        using var fixture = new PortableLauncherUpdateTests.Fixture(root: root.Path);
        var configPath = EnrollmentWizard.WindowsUserConfiguration(root.Path);
        WindowsPortableStorage.EnsurePrivateDirectory(Path.GetDirectoryName(configPath)!);
        await JsonFiles.WriteAsync(configPath, fixture.Config, overwrite: true);
        using var cleanup = new CleanupFile(Path.GetDirectoryName(configPath)!);

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var approvalPath = Path.Combine(root.Path, "launcher-base-approval.json");

        // 1) Version not published -> InvalidDataException, no approval created
        using (var notPublished = fixture.Client("version-not-published", deadline, version: "1.0.0", generalPayload: exeBytes))
        {
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
            {
                if (OperatingSystem.IsWindows())
                    await WindowsFirstLaunch.VerifyAsync(root.Path, executable, configPath, deadline.Token, notPublished, TestBuild);
            });
            Assert.False(File.Exists(approvalPath));
        }

        // 2) Published hash mismatch -> CryptographicException, no approval created
        using (var mismatchedHash = fixture.Client(null, deadline, version: TestVersion, generalPayload: [1, 2, 3]))
        {
            await Assert.ThrowsAsync<CryptographicException>(async () =>
            {
                if (OperatingSystem.IsWindows())
                    await WindowsFirstLaunch.VerifyAsync(root.Path, executable, configPath, deadline.Token, mismatchedHash, TestBuild);
            });
            Assert.False(File.Exists(approvalPath));
        }

        // 3) Matching signed server metadata -> creates launcher-base-approval.json
        using (var matching = fixture.Client(null, deadline, version: TestVersion, generalPayload: exeBytes))
        {
            await WindowsFirstLaunch.VerifyAsync(root.Path, executable, configPath, deadline.Token, matching, TestBuild);
            Assert.True(File.Exists(approvalPath));
            Assert.True(WindowsFirstLaunch.MatchesApproval(executable, configPath, TestVersion, TestCommit, TestBuild));
        }

        // 4) Reuse existing valid approval record without calling the server
        var requests = 0;
        using (var counting = fixture.Client(null, deadline, version: TestVersion, generalPayload: exeBytes, fileResponse: (_, _) =>
        {
            requests++;
            return null;
        }))
        {
            await WindowsFirstLaunch.VerifyAsync(root.Path, executable, configPath, deadline.Token, counting, TestBuild);
            Assert.Equal(0, requests);
        }

        // 5) Mismatched existing approval record -> CryptographicException AND original file preserved untouched
        var tamperedContent = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            executable,
            build = TestBuild,
            sha256 = new string('0', 64)
        });
        File.WriteAllText(approvalPath, tamperedContent);
        using (var matching = fixture.Client(null, deadline, version: TestVersion, generalPayload: exeBytes))
        {
            await Assert.ThrowsAsync<CryptographicException>(async () =>
            {
                if (OperatingSystem.IsWindows())
                    await WindowsFirstLaunch.VerifyAsync(root.Path, executable, configPath, deadline.Token, matching, TestBuild);
            });
            Assert.Equal(tamperedContent, File.ReadAllText(approvalPath));
        }
    }

    [Fact]
    public async Task M5_LauncherStartupOptionsDiscoverTracksPendingAndCompletedRegistrations()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("m5-discover");
        var configPath = EnrollmentWizard.WindowsUserConfiguration(root.Path);
        WindowsPortableStorage.EnsurePrivateDirectory(Path.GetDirectoryName(configPath)!);
        using var cleanup = new CleanupFile(Path.GetDirectoryName(configPath)!);

        // Before registration (no marker, no config) -> Missing
        var before = LauncherStartupOptions.Discover([], baseDirectory: root.Path);
        Assert.Equal(LauncherConfigSource.Missing, before.ConfigSource);
        Assert.False(before.ConfigExists);

        // Pending marker + config -> discovers user registration
        await File.WriteAllTextAsync(configPath, "{}");
        var profile = Path.Combine(root.Path, "company-enrollment.json");
        await File.WriteAllTextAsync(profile, "{}");
        await WindowsFirstLaunch.RememberProfileAsync(configPath, profile);

        var pending = LauncherStartupOptions.Discover([], baseDirectory: root.Path);
        Assert.Equal(LauncherConfigSource.Portable, pending.ConfigSource);
        Assert.True(pending.ConfigExists);
        Assert.Equal(configPath, pending.ConfigPath, ignoreCase: true);

        // Complete marker + config -> still discovers user registration
        WindowsFirstLaunch.Complete(configPath);
        Assert.False(WindowsFirstLaunch.IsPending(configPath));
        Assert.True(WindowsFirstLaunch.IsKnown(configPath));

        var completed = LauncherStartupOptions.Discover([], baseDirectory: root.Path);
        Assert.Equal(LauncherConfigSource.Portable, completed.ConfigSource);
        Assert.True(completed.ConfigExists);
        Assert.Equal(configPath, completed.ConfigPath, ignoreCase: true);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void WriteLink(string path, string target, string config, string workingDirectory)
    {
        using var link = new WindowsShellLink
        {
            TargetPath = target,
            WorkingDirectory = workingDirectory,
            Arguments = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(config),
            Description = "UE-DT Launcher per-user shortcut"
        };
        link.Save(path);
        SetCurrentOwner(path);
    }

    private static void SetCurrentOwner(string path)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = WindowsIdentity.GetCurrent();
        var file = new FileInfo(path);
        var acl = file.GetAccessControl(AccessControlSections.Owner);
        if (identity.User!.Equals(acl.GetOwner(typeof(SecurityIdentifier)))) return;
        acl.SetOwner(identity.User);
        file.SetAccessControl(acl);
    }

    private sealed class TempPrivateDirectory : IDisposable
    {
        private readonly DirectoryInfo _root;
        internal string Path { get; }

        internal TempPrivateDirectory(string leafName)
        {
            var baseDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "uedt-fl-test-" + Guid.NewGuid().ToString("N"));
            if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(baseDir);
            else Directory.CreateDirectory(baseDir);
            _root = new DirectoryInfo(baseDir);
            var leaf = System.IO.Path.Combine(baseDir, leafName);
            if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(leaf);
            else Directory.CreateDirectory(leaf);
            Path = leaf;
        }

        public void Dispose()
        {
            try { _root.Delete(recursive: true); }
            catch { }
        }
    }

    private sealed class CleanupFile(string directory) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
            }
            catch { }
        }
    }
}
