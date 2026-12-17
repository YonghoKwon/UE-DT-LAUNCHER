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
    public async Task H2_DelayedAsyncCompletionKeepsUiResponsiveAndBlocksActivationOnCloseOrConfigChange()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("h2-delayed-async");
        var executable = Path.Combine(root.Path, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, executable);
        using var fixture = new PortableLauncherUpdateTests.Fixture(root: root.Path);
        var configPath = EnrollmentWizard.WindowsUserConfiguration(root.Path);
        WindowsPortableStorage.EnsurePrivateDirectory(Path.GetDirectoryName(configPath)!);
        await JsonFiles.WriteAsync(configPath, fixture.Config, overwrite: true);
        using var cleanup = new CleanupFile(Path.GetDirectoryName(configPath)!);

        LauncherUpdateStartup.ResetStateForTest();
        try
        {
            // 1) Prove the old synchronous wait pattern blocks UI work on a single-threaded SynchronizationContext
            var syncBlockedUiWork = await RunOnSingleThreadSyncContextAsync(async () =>
            {
                var delay = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var uiWorkRan = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var syncContext = SynchronizationContext.Current!;
                syncContext.Post(_ => uiWorkRan.TrySetResult(true), null);
                // If we synchronously block the UI thread on delay.Task (the old bug), uiWorkRan cannot run before the release timer
                _ = Task.Delay(150).ContinueWith(_ => delay.TrySetResult(true));
                var ranBeforeBlock = uiWorkRan.Task.IsCompleted;
                delay.Task.GetAwaiter().GetResult();
                var ranDuringBlock = uiWorkRan.Task.IsCompleted;
                await uiWorkRan.Task.WaitAsync(TimeSpan.FromSeconds(2));
                return !ranBeforeBlock && !ranDuringBlock;
            });
            Assert.True(syncBlockedUiWork);

            // 2) Delayed async read: while suspended, other UI work runs on the SAME SynchronizationContext, then completion activates
            var readStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var readGate = new TaskCompletionSource<LauncherConfig>(TaskCreationOptions.RunContinuationsAsynchronously);
            var uiWorkRanDuringRead = false;
            var activated = await RunOnSingleThreadSyncContextAsync(async () =>
            {
                var uiContext = SynchronizationContext.Current!;
                var completionTask = LauncherUpdateStartup.OnFirstLaunchCompletedAsync(
                    configPath,
                    CancellationToken.None,
                    isStillCurrent: () => true,
                    readConfigAsync: async (_, _) =>
                    {
                        readStarted.TrySetResult(true);
                        return await readGate.Task.ConfigureAwait(false);
                    },
                    rootOverride: root.Path,
                    executableOverride: executable);

                await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var uiPing = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                uiContext.Post(_ =>
                {
                    uiWorkRanDuringRead = !completionTask.IsCompleted;
                    uiPing.TrySetResult(true);
                }, null);
                await uiPing.Task.WaitAsync(TimeSpan.FromSeconds(5));

                readGate.SetResult(await JsonFiles.ReadAsync<LauncherConfig>(configPath));
                return await completionTask.WaitAsync(TimeSpan.FromSeconds(5));
            });
            Assert.True(uiWorkRanDuringRead);
            Assert.True(activated);
            Assert.True(LauncherUpdateStartup.CanAutoApply);

            // 3) Window closed mid-read (cancelled while suspended) -> must NOT activate or hold session
            LauncherUpdateStartup.ResetStateForTest();
            using (var cts = new CancellationTokenSource())
            {
                var cancelStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var cancelGate = new TaskCompletionSource<LauncherConfig>(TaskCreationOptions.RunContinuationsAsynchronously);
                var task = LauncherUpdateStartup.OnFirstLaunchCompletedAsync(
                    configPath,
                    cts.Token,
                    isStillCurrent: () => !cts.IsCancellationRequested,
                    readConfigAsync: async (_, _) =>
                    {
                        cancelStarted.TrySetResult(true);
                        return await cancelGate.Task.ConfigureAwait(false);
                    },
                    rootOverride: root.Path,
                    executableOverride: executable);
                await cancelStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                cts.Cancel();
                cancelGate.SetResult(await JsonFiles.ReadAsync<LauncherConfig>(configPath));
                Assert.False(await task.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.False(LauncherUpdateStartup.CanAutoApply);
                Assert.True(fixture.Update.TrySession(out var sessionAfterCancel));
                sessionAfterCancel?.Dispose();
            }

            // 4) Registration config changed mid-read -> must NOT activate or hold session
            LauncherUpdateStartup.ResetStateForTest();
            {
                var switchStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var switchGate = new TaskCompletionSource<LauncherConfig>(TaskCreationOptions.RunContinuationsAsynchronously);
                var stillCurrent = true;
                var task = LauncherUpdateStartup.OnFirstLaunchCompletedAsync(
                    configPath,
                    CancellationToken.None,
                    isStillCurrent: () => stillCurrent,
                    readConfigAsync: async (_, _) =>
                    {
                        switchStarted.TrySetResult(true);
                        return await switchGate.Task.ConfigureAwait(false);
                    },
                    rootOverride: root.Path,
                    executableOverride: executable);
                await switchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                stillCurrent = false;
                switchGate.SetResult(await JsonFiles.ReadAsync<LauncherConfig>(configPath));
                Assert.False(await task.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.False(LauncherUpdateStartup.CanAutoApply);
                Assert.True(fixture.Update.TrySession(out var sessionAfterSwitch));
                sessionAfterSwitch?.Dispose();
            }
        }
        finally
        {
            LauncherUpdateStartup.ResetStateForTest();
        }
    }

    [Fact]
    public async Task M5_SelfUpdatePendingHoldReleasesAndRunsRealCatalogAndPayloadStaging()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("m5-real-staging");
        var executable = Path.Combine(root.Path, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, executable);
        var payloadBytes = await File.ReadAllBytesAsync(executable);
        using var fixture = new PortableLauncherUpdateTests.Fixture(root: root.Path);
        var configPath = EnrollmentWizard.WindowsUserConfiguration(root.Path);
        WindowsPortableStorage.EnsurePrivateDirectory(Path.GetDirectoryName(configPath)!);
        await JsonFiles.WriteAsync(configPath, fixture.Config, overwrite: true);
        using var cleanup = new CleanupFile(Path.GetDirectoryName(configPath)!);

        string? announced = null;
        void OnFailure(string notice) => announced = notice;
        LauncherUpdateStartup.ResetStateForTest();
        LauncherUpdateStartup.StartupCheckFailed += OnFailure;
        try
        {
            // While pending: manual check announces hold and does NOT start staging
            LauncherUpdateStartup.SetFirstLaunchPending(true);
            Assert.True(LauncherUpdateStartup.IsFirstLaunchPending);
            Assert.False(LauncherUpdateStartup.CanAutoApply);
            Assert.Equal(LauncherUpdateStartup.FirstLaunchPendingNotice, LauncherUpdateStartup.Notice());

            LauncherUpdateStartup.BeginStaging(manual: true);
            Assert.Equal(LauncherUpdateStartup.FirstLaunchPendingNotice, announced);
            Assert.Null(LauncherUpdateStartup.CurrentStagingTask);

            // Release hold with real config -> self-update activates
            var activated = await LauncherUpdateStartup.OnFirstLaunchCompletedAsync(
                configPath, CancellationToken.None, isStillCurrent: () => true, rootOverride: root.Path, executableOverride: executable);
            Assert.True(activated);
            Assert.False(LauncherUpdateStartup.IsFirstLaunchPending);
            Assert.True(LauncherUpdateStartup.CanAutoApply);

            // Attach real test HTTP handler and verify catalog query + launcher-build.json + UeDtLauncher.exe download actually execute
            var requestedFiles = new System.Collections.Concurrent.ConcurrentBag<string>();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var client = fixture.Client(null, deadline, version: "9.9.9", generalPayload: payloadBytes, fileResponse: (_, name) =>
            {
                requestedFiles.Add(name);
                return null;
            });
            LauncherUpdateStartup.StagingClientForTest = client;
            LauncherUpdateStartup.StagingVersionForTest = "1.2.1";
            LauncherUpdateStartup.BeginStaging(manual: true);

            var stagingTask = LauncherUpdateStartup.CurrentStagingTask;
            Assert.NotNull(stagingTask);
            await stagingTask.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Contains("launcher-build.json", requestedFiles);
            Assert.Contains("UeDtLauncher.exe", requestedFiles);
            Assert.Equal("9.9.9", fixture.Update.ReadState().Pending?.Version);
            Assert.Equal(PortableLauncherUpdate.ReadyNotice, LauncherUpdateStartup.Notice());
        }
        finally
        {
            if (LauncherUpdateStartup.CurrentStagingTask is { } active)
            {
                try { await active.WaitAsync(TimeSpan.FromSeconds(10)); }
                catch { }
            }
            LauncherUpdateStartup.StartupCheckFailed -= OnFailure;
            LauncherUpdateStartup.ResetStateForTest();
        }
    }

    private static Task<T> RunOnSingleThreadSyncContextAsync<T>(Func<Task<T>> action)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var queue = new System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback, object? State)>();
            var context = new SingleThreadSyncContext(queue);
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                var task = action();
                task.ContinueWith(_ => queue.CompleteAdding(), TaskScheduler.Default);
                foreach (var (callback, state) in queue.GetConsumingEnumerable())
                    callback(state);
                result.TrySetResult(task.GetAwaiter().GetResult());
            }
            catch (Exception error)
            {
                result.TrySetException(error);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(null);
            }
        }) { IsBackground = true };
        thread.Start();
        return result.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class SingleThreadSyncContext(System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback, object?)> queue)
        : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => queue.Add((d, state));
        public override void Send(SendOrPostCallback d, object? state) => throw new InvalidOperationException("Synchronous Send on UI thread is forbidden.");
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
    public async Task RecoveryRegistrationMustTargetTheRunningPlatform()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableLauncherUpdateTests.Fixture();
        fixture.Config.ClientProfile = LauncherBuildInfo.Profile;
        var configPath = Path.Combine(fixture.Root, "launcher.config.json");
        await JsonFiles.WriteAsync(configPath, fixture.Config, overwrite: true);
        var valid = await LauncherUpdateStartup.ReadRecoveryConfigAsync(configPath, CancellationToken.None);
        Assert.Equal(LauncherBuildInfo.Platform, valid.TargetPlatform);

        fixture.Config.TargetPlatform = "linux-x64";
        await JsonFiles.WriteAsync(configPath, fixture.Config, overwrite: true);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            LauncherUpdateStartup.ReadRecoveryConfigAsync(configPath, CancellationToken.None));
        Assert.Equal("Launcher recovery registration is ineligible.", error.Message);
    }

    [Fact]
    public async Task ApprovedBaseCanControlRecoveryAfterFirstStartupFailure()
    {
        if (!OperatingSystem.IsWindows() || LauncherBuildInfo.Edition != LauncherEdition.General) return;
        using var root = new TempPrivateDirectory("first-update-recovery");
        using var fixture = new PortableLauncherUpdateTests.Fixture(root: root.Path);
        var executable = Path.Combine(root.Path, "UeDtLauncher.exe");
        byte[] executableBytes = [1, 2, 3];
        await File.WriteAllBytesAsync(executable, executableBytes);
        var configPath = EnrollmentWizard.WindowsUserConfiguration(root.Path);
        WindowsPortableStorage.EnsurePrivateDirectory(Path.GetDirectoryName(configPath)!);
        using var cleanup = new CleanupFile(Path.GetDirectoryName(configPath)!);
        await JsonFiles.WriteAsync(configPath, fixture.Config, overwrite: true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = deadline.Token;
        using var published = fixture.Client(null, deadline, version: TestVersion, generalPayload: executableBytes);
        await WindowsFirstLaunch.VerifyAsync(root.Path, executable, configPath, token, published, TestBuild);
        const string next = "2.0.1";
        using var candidate = fixture.Client(null, deadline, version: next,
            generalPayload: await File.ReadAllBytesAsync(ConsoleStreamsTests.Launcher, token));
        Assert.Equal(LauncherUpdateReason.Ready, await fixture.Update.StageAsync(fixture.Config, TestVersion, token, candidate));
        var pending = fixture.Update.ReadState();
        var rejected = fixture.Update.Reject(pending, pending.Pending!, "startup-verification-failed", Guid.NewGuid().ToString("N"));
        Assert.Null(rejected.Active);
        Assert.Equal(LauncherUpdateReason.CandidateRejected, await fixture.Update.StageAsync(fixture.Config, TestVersion, token, candidate));
        await LauncherUpdateStartup.VerifyBaseRecoveryControllerAsync(fixture.Update, fixture.Config, rejected,
            root.Path, executable, configPath, TestBuild, token, published);
        var failure = Assert.Single(rejected.Failures!);
        var candidateSlot = failure.Slot;
        var receipt = LauncherUpdateStartup.SelectBaseRecovery(fixture.Update, fixture.Config, rejected, configPath, TestVersion, out var selected);
        Assert.Equal(failure, selected);
        Assert.Equal(PortableLauncherUpdate.RecoveryFor(candidateSlot, configPath), receipt);
        Assert.Equal(rejected.Failures, fixture.Update.ReadRecoveryState().Failures);
        Assert.Null((await LauncherUpdateStartup.CheckRecoveryCandidateAsync(fixture.Update, fixture.Config, candidateSlot, token,
            client: candidate)).Failure);
        using var changedRecommendation = fixture.Client("no-recommendation", deadline, version: next);
        Assert.Equal(LauncherReapplyFailure.RecommendationChanged,
            (await LauncherUpdateStartup.CheckRecoveryCandidateAsync(fixture.Update, fixture.Config, candidateSlot, token,
                client: changedRecommendation)).Failure);

        var slotExecutable = fixture.Update.Executable(candidateSlot);
        foreach (var path in new[] { slotExecutable, Path.Combine(Path.GetDirectoryName(slotExecutable)!, "manifest.sig") })
        {
            var original = await File.ReadAllBytesAsync(path, token);
            await File.WriteAllBytesAsync(path, [4, 5, 6], token);
            try
            {
                Assert.Equal(LauncherReapplyFailure.SlotVerification,
                    (await LauncherUpdateStartup.CheckRecoveryCandidateAsync(fixture.Update, fixture.Config, candidateSlot, token,
                        client: candidate)).Failure);
            }
            finally { await File.WriteAllBytesAsync(path, original, token); }
        }

        foreach (var inconsistent in new[] { rejected with { Pending = candidateSlot }, pending with { Trial = candidateSlot },
                     rejected with { Previous = candidateSlot }, rejected with { Active = candidateSlot },
                     rejected with { Failures = [failure, failure] },
                     rejected with { Failures = [failure with { Slot = candidateSlot with { Origin = "https://other.example" } }] } })
            Assert.Throws<InvalidDataException>(() => fixture.Update.ValidateFirstWindowsRecoveryState(fixture.Config, inconsistent,
                Version.Parse(TestVersion)));
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            if (OperatingSystem.IsWindows())
                await LauncherUpdateStartup.VerifyBaseRecoveryControllerAsync(fixture.Update, fixture.Config, rejected,
                    root.Path, executable, configPath + ".other", TestBuild, token, published);
        });

        // A second update cannot replace state during the explicit retry. A repeat startup failure returns to the base
        // with the rejected candidate preserved, and remains eligible for a new manual retry.
        Assert.True(fixture.Update.TryLock(out var lease));
        using (lease)
        {
            Assert.Equal(LauncherUpdateReason.UpdateBusy, await fixture.Update.StageAsync(fixture.Config, TestVersion, token, candidate));
            fixture.Update.RollBackFailure(failure, configPath, token);
            var rolledBack = fixture.Update.ReadRecoveryState();
            Assert.Null(LauncherUpdateStartup.SelectBaseRecovery(fixture.Update, fixture.Config, rolledBack,
                configPath + ".other", TestVersion, out _));
            var attempt = Guid.NewGuid().ToString("N");
            var trial = fixture.Update.QueueRecovery(receipt!, configPath, attempt, token);
            var failedAgain = fixture.Update.Reject(trial, candidateSlot, "candidate-exited", attempt);
            Assert.Null(failedAgain.Active);
            Assert.Null(failedAgain.Pending);
            Assert.Null(failedAgain.Trial);
            Assert.Equal(receipt, LauncherUpdateStartup.SelectBaseRecovery(fixture.Update, fixture.Config, failedAgain,
                configPath, TestVersion, out var newFailure));
            Assert.Equal(attempt, newFailure!.Attempt);
        }
        Assert.Equal(LauncherUpdateReason.CandidateRejected, await fixture.Update.StageAsync(fixture.Config, TestVersion, token, candidate));

        const string later = "2.0.2";
        using var newer = fixture.Client(null, deadline, version: later);
        Assert.Equal(LauncherUpdateReason.Ready, await fixture.Update.StageAsync(fixture.Config, TestVersion, token, newer));
        var newerState = fixture.Update.ReadRecoveryState();
        var multiple = fixture.Update.Reject(newerState, newerState.Pending!, "candidate-exited", Guid.NewGuid().ToString("N"));
        fixture.Update.ValidateFirstWindowsRecoveryState(fixture.Config, multiple, Version.Parse(TestVersion));
        Assert.Equal(later, LauncherUpdateStartup.SelectBaseRecovery(fixture.Update, fixture.Config, multiple,
            configPath, TestVersion, out _)!.Slot.Version);
        Assert.Throws<InvalidDataException>(() => fixture.Update.OtherProfile().ValidateFirstWindowsRecoveryState(fixture.Config,
            multiple, Version.Parse(TestVersion)));

        using var changedBase = fixture.Client(null, deadline, version: TestVersion, generalPayload: [6, 5, 4]);
        await Assert.ThrowsAsync<System.Security.Cryptography.CryptographicException>(async () =>
        {
            if (OperatingSystem.IsWindows())
                await LauncherUpdateStartup.VerifyBaseRecoveryControllerAsync(fixture.Update, fixture.Config, multiple,
                    root.Path, executable, configPath, TestBuild, token, changedBase);
        });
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

        // 1) Version absent from the authorized catalog -> no approval created
        using (var notPublished = fixture.Client("version-not-published", deadline, version: "1.0.0", generalPayload: exeBytes))
        {
            await Assert.ThrowsAsync<LauncherVersionNotListedException>(async () =>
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
            await Assert.ThrowsAsync<WindowsFirstLaunchApprovalMismatchException>(async () =>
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

    [Fact]
    public void FIX151_L4_DifferentShortcutIconOrMetadataStillCreatesNewBackup()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("fix151-l4-bytes");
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

        var first = WindowsIntegration.CreateLauncherShortcuts(config, newExecutable, desktop, programs, replaceVerified: true);
        Assert.Empty(first.Failures);
        Assert.Single(Directory.GetFiles(desktop, "DT Launcher - 이전 *.lnk"));

        // Recreate old link with identical 4 core fields but a different IconLocation and WindowStyle (different file bytes!)
        var shellType = Type.GetTypeFromProgID("WScript.Shell")!;
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic? shortcut = null;
        try
        {
            shortcut = shell.CreateShortcut(desktopLink);
            shortcut.TargetPath = oldExecutable;
            shortcut.WorkingDirectory = root.Path;
            shortcut.Arguments = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(config);
            shortcut.Description = "UE-DT Launcher per-user shortcut";
            shortcut.IconLocation = newExecutable + ",0";
            shortcut.WindowStyle = 7;
            shortcut.Save();
        }
        finally
        {
            if (shortcut is not null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
        SetCurrentOwner(desktopLink);

        var second = WindowsIntegration.CreateLauncherShortcuts(config, newExecutable, desktop, programs, replaceVerified: true);
        Assert.Empty(second.Failures);
        // Because the file bytes differ (different icon), a second backup MUST be created!
        Assert.Equal(2, Directory.GetFiles(desktop, "DT Launcher - 이전 *.lnk").Length);
    }

    [Fact]
    public void FIX151_M3_LongFolderNamesAreShortenedDeterministicallyAndDistinguished()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("fix151-m3-long");
        var prefix = new string('a', 90);
        var dirA = Path.Combine(root.Path, prefix + "-install-one");
        var dirB = Path.Combine(root.Path, prefix + "-install-two");
        var exeA = Path.Combine(dirA, "UeDtLauncher.exe");
        var exeB = Path.Combine(dirB, "UeDtLauncher.exe");

        var nameA = WindowsIntegration.DisambiguatedShortcutName("DT Launcher", exeA);
        var nameB = WindowsIntegration.DisambiguatedShortcutName("DT Launcher", exeB);

        Assert.True(nameA.Length <= 80, $"Expected shortened name <= 80 chars, got {nameA.Length}: {nameA}");
        Assert.True(nameB.Length <= 80, $"Expected shortened name <= 80 chars, got {nameB.Length}: {nameB}");
        Assert.NotEqual(nameA, nameB);
        Assert.Equal(nameA, WindowsIntegration.DisambiguatedShortcutName("DT Launcher", exeA));
    }

    [Fact]
    public async Task FIX151_2_ApprovalMismatchExplainsPathAndRecoveryWithoutOverwriting()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("fix151-approval");
        var executable = Path.Combine(root.Path, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, executable);
        var exeBytes = await File.ReadAllBytesAsync(executable);

        using var fixture = new PortableLauncherUpdateTests.Fixture(root: root.Path);
        var configPath = EnrollmentWizard.WindowsUserConfiguration(root.Path);
        WindowsPortableStorage.EnsurePrivateDirectory(Path.GetDirectoryName(configPath)!);
        await JsonFiles.WriteAsync(configPath, fixture.Config, overwrite: true);
        using var cleanup = new CleanupFile(Path.GetDirectoryName(configPath)!);

        var approvalPath = Path.Combine(root.Path, "launcher-base-approval.json");
        var existingRecord = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            executable,
            build = "1.2.1+" + new string('b', 40),
            sha256 = new string('1', 64)
        });
        File.WriteAllText(approvalPath, existingRecord);

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var client = fixture.Client(null, deadline, version: TestVersion, generalPayload: exeBytes);
        var error = await Assert.ThrowsAsync<WindowsFirstLaunchApprovalMismatchException>(async () =>
        {
            if (OperatingSystem.IsWindows())
                await WindowsFirstLaunch.VerifyAsync(root.Path, executable, configPath, deadline.Token, client, TestBuild);
        });
        Assert.Equal(existingRecord, File.ReadAllText(approvalPath));
        Assert.Contains(approvalPath, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1.2.1", error.Message, StringComparison.Ordinal);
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
