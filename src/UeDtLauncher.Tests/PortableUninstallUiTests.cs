using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class PortableUninstallUiTests
{
    private static UninstallPlan MakePlan(string confirmation, bool removeApps = false, bool removeLogs = false,
        string[]? blocks = null, UninstallEntry[]? entries = null) =>
        new(@"C:\test\launcher.config.json", @"C:\test\UeDtLauncher.exe", "TEST-PC-01",
            new(removeApps, removeLogs),
            entries ??
            [
                new(@"C:\test\UeDtLauncher.exe", "선택한 설치의 기본 런처", 1024, true),
                new(@"C:\test\launcher.config.json", "선택한 등록 설정", 256, true),
                new(@"C:\test\apps\demo", "3D 앱과 재사용에 필요한 설치 기록을 남깁니다.", 4096, false)
            ],
            blocks ?? [],
            confirmation);

    [Fact]
    public async Task SessionDefaultsChecksOff_AndRecalculatesWithNewConfirmationWhenToggled()
    {
        var seen = new List<UninstallOptions>();
        var session = new PortableUninstallSession(
            (options, _) =>
            {
                seen.Add(options);
                var conf = $"conf-{options.RemoveApps}-{options.RemoveSupportLogs}";
                return new(MakePlan(conf, options.RemoveApps, options.RemoveSupportLogs), null, null);
            },
            (_, _) => throw new InvalidOperationException("Executor must not run during planning."));

        Assert.False(session.RemoveApps);
        Assert.False(session.RemoveSupportLogs);
        Assert.False(session.CanRemove);

        await session.RecalculateAsync();
        Assert.True(session.CanRemove);
        Assert.Equal("conf-False-False", session.CurrentPlan?.Confirmation);

        await session.SetOptionsAsync(removeApps: true, removeSupportLogs: false);
        Assert.True(session.RemoveApps);
        Assert.False(session.RemoveSupportLogs);
        Assert.Equal("conf-True-False", session.CurrentPlan?.Confirmation);
        Assert.NotNull(session.CurrentPlan?.AppNotice);

        await session.SetOptionsAsync(removeApps: true, removeSupportLogs: true);
        Assert.Equal("conf-True-True", session.CurrentPlan?.Confirmation);
        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public async Task SessionDisablesRemoveWhileCalculatingAndWhenBlocked()
    {
        var gate = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var blocked = true;
        var session = new PortableUninstallSession(
            (_, _) =>
            {
                started.TrySetResult();
                gate.Task.GetAwaiter().GetResult();
                return new(MakePlan("conf-1", blocks: blocked ? [@"C:\apps\demo · 3D 앱 실행 중"] : []), null, null);
            },
            (_, _) => throw new InvalidOperationException());

        var calculating = session.RecalculateAsync();
        await started.Task;
        Assert.True(session.IsCalculating);
        Assert.False(session.CanRemove);

        gate.SetResult();
        await calculating;
        Assert.False(session.IsCalculating);
        Assert.False(session.CanRemove);
        Assert.Single(session.CurrentPlan!.Blocks);

        blocked = false;
        await session.RecalculateAsync();
        Assert.True(session.CanRemove);
        Assert.Empty(session.CurrentPlan!.Blocks);
    }

    [Fact]
    public async Task SessionIgnoresStaleLateCalculationResult()
    {
        var firstEntered = new TaskCompletionSource();
        var releaseFirst = new TaskCompletionSource();
        var call = 0;

        var session = new PortableUninstallSession(
            (options, _) =>
            {
                var current = Interlocked.Increment(ref call);
                if (current == 1)
                {
                    firstEntered.TrySetResult();
                    releaseFirst.Task.GetAwaiter().GetResult();
                    return new(MakePlan("stale-first", options.RemoveApps, options.RemoveSupportLogs), null, null);
                }
                return new(MakePlan("fresh-second", options.RemoveApps, options.RemoveSupportLogs), null, null);
            },
            (_, _) => throw new InvalidOperationException());

        var first = session.RecalculateAsync();
        await firstEntered.Task;
        var second = session.SetOptionsAsync(removeApps: true, removeSupportLogs: false);
        await second;
        Assert.Equal("fresh-second", session.CurrentPlan?.Confirmation);

        releaseFirst.SetResult();
        await first;
        Assert.Equal("fresh-second", session.CurrentPlan?.Confirmation);
        Assert.True(session.RemoveApps);
    }

    [Fact]
    public async Task SessionRefusesExecutionWhenPlanChangesBeforeConfirm_AndUpdatesToFreshPlan()
    {
        var readCount = 0;
        var executed = false;
        var session = new PortableUninstallSession(
            (options, _) =>
            {
                var n = Interlocked.Increment(ref readCount);
                return new(MakePlan(n == 1 ? "conf-v1" : "conf-v2", options.RemoveApps, options.RemoveSupportLogs), null, null);
            },
            (_, _) =>
            {
                executed = true;
                return new(0, "완료", @"C:\test\launcher.config.json", @"C:\test\UeDtLauncher.exe", "TEST-PC-01",
                    [], [], [], null, null, null, null);
            });

        await session.RecalculateAsync();
        Assert.Equal("conf-v1", session.CurrentPlan?.Confirmation);

        var outcome = await session.ConfirmAndExecuteAsync();
        Assert.Null(outcome);
        Assert.False(executed);
        Assert.Equal("conf-v2", session.CurrentPlan?.Confirmation);
        Assert.Contains("바뀌어", session.Notice ?? "");
    }

    [Fact]
    public async Task SessionCancelLeavesFilesUntouched()
    {
        var temp = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var marker = Path.Combine(temp, "sample.txt");
            await File.WriteAllTextAsync(marker, "keep-me", Encoding.UTF8);
            var before = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(marker)));

            var entered = new TaskCompletionSource();
            var session = new PortableUninstallSession(
                (_, token) =>
                {
                    entered.TrySetResult();
                    token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                    token.ThrowIfCancellationRequested();
                    return new(MakePlan("never"), null, null);
                },
                (_, _) => throw new InvalidOperationException("Must not execute on cancel."));

            var task = session.RecalculateAsync();
            await entered.Task;
            session.Cancel();
            await task;

            Assert.Null(session.CurrentPlan);
            Assert.True(File.Exists(marker));
            var after = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(marker)));
            Assert.Equal(before, after);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task SessionReturnsAllThreeOutcomes_Completed_Partial_Refused()
    {
        foreach (var (code, status, reason) in new (int, string, string?)[]
        {
            (0, "완료", null),
            (Program.UninstallPartial, "일부 남음", null),
            (Program.UninstallRefused, "시작 거부", "잠긴 파일")
        })
        {
            var session = new PortableUninstallSession(
                (_, _) => new(MakePlan("stable-conf"), null, null),
                (plan, _) => new(code, status, plan.Configuration, plan.Executable, plan.PcName,
                    [@"C:\test\UeDtLauncher.exe"],
                    status == "일부 남음" ? [@"C:\test\locked.dll"] : [],
                    [], @"C:\receipts\r.json", @"C:\receipts\helper", 90_000_000, reason));

            await session.RecalculateAsync();
            var outcome = await session.ConfirmAndExecuteAsync();
            Assert.NotNull(outcome);
            Assert.Equal(code, outcome!.ExitCode);
            Assert.Equal(status, outcome.Status);
            Assert.Equal(reason, outcome.Reason);
        }
    }

    [Fact]
    public void ReadSnapshotClassifiesUnregisteredAndBrokenConfig()
    {
        var temp = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-issue-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var exe = Path.Combine(temp, "UeDtLauncher.exe");
            var missingCfg = Path.Combine(temp, "launcher.config.json");
            var unregistered = PortableUninstallSession.ReadSnapshot(missingCfg, exe, new(false, false), CancellationToken.None);
            Assert.NotNull(unregistered.Issue);
            Assert.Equal(UninstallTargetIssueKind.Unregistered, unregistered.Issue!.Kind);
            Assert.Contains("직접 지워도", unregistered.Issue.NextSteps);

            File.WriteAllText(missingCfg, "{ broken json");
            var broken = PortableUninstallSession.ReadSnapshot(missingCfg, exe, new(false, false), CancellationToken.None);
            Assert.NotNull(broken.Issue);
            Assert.Equal(UninstallTargetIssueKind.BrokenConfig, broken.Issue!.Kind);

            // Valid JSON with null required sub-object (Security == null) must also classify as BrokenConfig, never NRE.
            File.WriteAllText(missingCfg, "{\"deploymentMode\":\"portable\",\"security\":null}");
            var nullSecurity = PortableUninstallSession.ReadSnapshot(missingCfg, exe, new(false, false), CancellationToken.None);
            Assert.NotNull(nullSecurity.Issue);
            Assert.Equal(UninstallTargetIssueKind.BrokenConfig, nullSecurity.Issue!.Kind);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void UninstallUiArgsAreIsolatedFromNormalGuiAndRejectMixedCommands()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.False(Program.StartsGui(["--uninstall-ui"]));
        Assert.False(Program.IsReadOnlyUninstall(["uninstall", "--plan", "--uninstall-ui"]));

        Assert.True(Program.TryParseUninstallUiArgs(["--uninstall-ui"], out var cfg, out var exe, out var err));
        Assert.Null(err);
        Assert.Null(cfg);
        Assert.Null(exe);

        Assert.True(Program.TryParseUninstallUiArgs(["--uninstall-ui", "--config", @"C:\a\cfg.json"], out cfg, out exe, out err));
        Assert.Null(err);
        Assert.Equal(@"C:\a\cfg.json", cfg);

        foreach (var bad in new[]
        {
            new[] { "uninstall", "--plan", "--uninstall-ui" },
            new[] { "--cli", "--uninstall-ui" },
            new[] { "--gui", "--uninstall-ui" },
            new[] { "--uninstall-ui", "--unknown" }
        })
        {
            Assert.True(Program.TryParseUninstallUiArgs(bad, out _, out _, out err));
            Assert.NotNull(err);
        }
    }

    [Fact]
    public void ExternalLockCheckDetectsHeldUpdateLockAndLiveRecheckClearsWhenReleased()
    {
        var temp = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-lock-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var lockPath = Path.Combine(temp, "update.lock");
            File.WriteAllBytes(lockPath, []);
            var plan = MakePlan("lock-test", entries:
            [
                new(lockPath, "제거가 끝난 뒤 정리할 전용 잠금 파일", 0, true) { Kind = "lock" }
            ]);

            using (var held = new FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var blocked = PortableUninstall.CheckExternalLocks(plan, skipSessionLocks: true);
                Assert.Single(blocked);
                Assert.Contains(lockPath, blocked[0]);
            }

            var cleared = PortableUninstall.CheckExternalLocks(plan, skipSessionLocks: true);
            Assert.Empty(cleared);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task ReadSnapshotDetectsHeldRealAppLockWithoutCreatingLockFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc");
        fixture.InstallSimpleApp(layout, "1.0.0");

        // Verify ReadSnapshot does NOT create any lock file when none exists yet
        var lockPath = SingleInstanceLock.LockPathFor(layout.Root);
        Assert.False(File.Exists(lockPath));
        var clean = PortableUninstallSession.ReadSnapshot(fixture.Configuration, fixture.Executable,
            new(false, false), CancellationToken.None, fixture.Account);
        Assert.Null(clean.Issue);
        Assert.Empty(clean.Plan!.Blocks);
        Assert.False(File.Exists(lockPath));

        // Now hold the actual app lock (as an active download/update does) and verify ReadSnapshot blocks BEFORE closing the window
        using (var held = new FileStream(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            var blocked = PortableUninstallSession.ReadSnapshot(fixture.Configuration, fixture.Executable,
                new(false, false), CancellationToken.None, fixture.Account);
            Assert.Null(blocked.Issue);
            Assert.Contains(blocked.Plan!.Blocks, b => b.Contains(lockPath, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void FinalConfirmationMessageUsesActualApprovedEntriesAndNamesSharedApps()
    {
        var sharedApp = new InstalledAppFolder("demo", "prod", "stable", "1.0.0", @"C:\apps\demo",
            Previous: false, InstalledAppStatus.Confirmed, Bytes: 4096, BlockedPaths: [], RecordConfirmed: true)
        {
            Metadata = @"C:\meta"
        };
        var inventory = new InstalledAppInventory([sharedApp], [], Supported: true, SharedFolders: true);
        var plan = MakePlan("shared-apps", removeApps: true, removeLogs: false, entries:
        [
            new(@"C:\test\UeDtLauncher.exe", "선택한 설치의 기본 런처", 100, true),
            new(@"C:\test\launcher.config.json", "선택한 등록 설정", 20, true),
            new(@"C:\test\update.lock", "제거가 끝난 뒤 정리할 전용 잠금 파일", 0, true) { Kind = "lock" },
            new(@"C:\apps\demo", "다른 등록과 함께 쓰거나 공유 여부를 확인할 수 없습니다.", 4096, false)
        ]);
        var summary = PortableUninstallSession.Summarize(plan, inventory);
        var message = PortableUninstallSession.BuildFinalConfirmationMessage(plan, summary);

        Assert.Contains("승인된 파일 2개", message);
        Assert.Equal(2, summary.RemoveFileCount);
        Assert.Contains("전용 잠금 1개", message);
        Assert.Contains("공유 등 사유로 남는 3D 앱 1개는 유지합니다", message);
        Assert.DoesNotContain("함께 삭제됩니다", message);
    }

    [AvaloniaFact]
    public void DangerButtonIgnoresEnterKeyWhenFocusedAndActivatesOnSpace()
    {
        if (!OperatingSystem.IsWindows()) return;
        var clicks = 0;
        var button = PortableUninstallUi.DangerButton("예, 제거합니다", 1.0, (_, _) => clicks++);
        var host = new Window { Content = button };
        host.Show();
        try
        {
            button.Focus();
            host.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Assert.Equal(0, clicks);

            host.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            host.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.Equal(1, clicks);
        }
        finally
        {
            host.Close();
        }
    }

    [AvaloniaFact]
    public void StartupDiagnosticsYieldOffTheAvaloniaThread()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var uiThread = Environment.CurrentManagedThreadId;
        Assert.NotNull(SynchronizationContext.Current);

        var diagnostic = Program.RunStartupDiagnostic(fixture.Configuration, fixture.Launcher, TimeSpan.FromSeconds(10),
            async token =>
            {
                Assert.NotEqual(uiThread, Environment.CurrentManagedThreadId);
                Assert.Null(SynchronizationContext.Current);
                await Task.Yield();
                return await LauncherDoctor.RunAsync(fixture.Configuration, online: true, cancellationToken: token);
            });

        Assert.Contains("런처 설정을 읽거나 검증할 수 없습니다.", diagnostic);
    }

    [AvaloniaFact]
    public void ResultWindowDisplaysAllThreeOutcomes_ReceiptFailure_AndUnknownPcName()
    {
        if (!OperatingSystem.IsWindows()) return;
        var prefs = new LauncherUiPreferences();

        static T FindById<T>(Window w, string id) where T : Control =>
            w.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == id);

        // 1. Completed + receipt saved
        var okOutcome = new PortableUninstall.UninstallOutcome(0, "완료", @"C:\cfg.json", @"C:\UeDtLauncher.exe",
            "REG-PC-01", [@"C:\UeDtLauncher.exe"], [], [@"C:\apps\demo", @"C:\staging\cache"], @"C:\r.json", @"C:\helper",
            90_000_000, null, ReceiptSaved: true, UnverifiedKept: [@"C:\staging\cache"]);
        var okWindow = PortableUninstallUi.CreateResultWindow(null, okOutcome, null, prefs);
        okWindow.Show();
        try
        {
            Assert.Contains("완료", FindById<TextBlock>(okWindow, "uninstall-result-title").Text);
            Assert.Contains("REG-PC-01", FindById<TextBlock>(okWindow, "uninstall-result-pc-name").Text);
            Assert.True(FindById<Button>(okWindow, "uninstall-result-copy-pc").IsEnabled);
            Assert.False(FindById<Button>(okWindow, "uninstall-result-retry").IsVisible);
            Assert.Contains("주의", FindById<TextBlock>(okWindow, "uninstall-result-unverified-notice").Text);
            Assert.Equal(@"C:\staging\cache", FindById<TextBox>(okWindow, "uninstall-result-unverified-paths").Text);
        }
        finally { okWindow.Close(); }

        // 2. Partial + receipt save failed + null PcName
        var partialOutcome = new PortableUninstall.UninstallOutcome(Program.UninstallPartial, "일부 남음",
            @"C:\cfg.json", @"C:\UeDtLauncher.exe", null, [@"C:\a"], [@"C:\locked.dll"], [@"C:\staging\cache"],
            null, @"C:\helper", 90_000_000, null, ReceiptSaved: false, UnverifiedKept: [@"C:\staging\cache"]);
        var partialWindow = PortableUninstallUi.CreateResultWindow(null, partialOutcome, null, prefs);
        partialWindow.Show();
        try
        {
            Assert.Contains("일부", FindById<TextBlock>(partialWindow, "uninstall-result-title").Text);
            Assert.Contains("확인 불가", FindById<TextBlock>(partialWindow, "uninstall-result-pc-name").Text);
            Assert.False(FindById<Button>(partialWindow, "uninstall-result-copy-pc").IsEnabled);
            Assert.Contains("제거 기록을 저장하지 못했습니다", FindById<TextBlock>(partialWindow, "uninstall-result-receipt-failed").Text);
            Assert.Contains(@"C:\locked.dll", FindById<TextBox>(partialWindow, "uninstall-result-remaining").Text);
            Assert.Equal(@"C:\staging\cache", FindById<TextBox>(partialWindow, "uninstall-result-unverified-paths").Text);
        }
        finally { partialWindow.Close(); }

        // 3. Refused
        var refusedOutcome = new PortableUninstall.UninstallOutcome(Program.UninstallRefused, "시작 거부",
            @"C:\cfg.json", @"C:\UeDtLauncher.exe", "REG-PC-02", [], [], [], @"C:\r.json", @"C:\helper", 90_000_000, "잠긴 파일", ReceiptSaved: true);
        var refusedWindow = PortableUninstallUi.CreateResultWindow(null, refusedOutcome, null, prefs);
        refusedWindow.Show();
        try
        {
            Assert.Contains("시작하지 못했습니다", FindById<TextBlock>(refusedWindow, "uninstall-result-title").Text);
        }
        finally { refusedWindow.Close(); }
    }

    [AvaloniaFact]
    public void WorkerWindowCallsOnWindowOpenedBeforeExecutingAndSkipsExecuteIfUncommitted()
    {
        if (!OperatingSystem.IsWindows()) return;
        var prefs = new LauncherUiPreferences();
        var events = new List<string>();
        var handoff = new PortableUninstall.Handoff(@"C:\cfg.json", @"C:\UeDtLauncher.exe", new(false, false), "abc", @"C:\r.json", ShowUi: true, PcName: "REG-PC");
        var launch = new PortableUninstallUi.WorkerLaunch(handoff, @"C:\helper", 1024,
            OnWindowOpened: () => { events.Add("opened-ack-rejected"); return false; },
            Execute: () => { events.Add("executed"); return new(0, "완료", @"C:\cfg.json", @"C:\UeDtLauncher.exe", "REG-PC", [], [], [], null, null, null, null); });

        var window = PortableUninstallUi.CreateResultWindow(null, initialOutcome: null, launch, prefs);
        var closed = new TaskCompletionSource();
        window.Closed += (_, _) => closed.TrySetResult();
        window.Show();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!closed.Task.IsCompleted && DateTime.UtcNow < deadline)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }
        Assert.True(closed.Task.IsCompleted);
        Assert.Equal(["opened-ack-rejected"], events);
    }

    [AvaloniaFact]
    public void ConfirmationToResultToRetryToHandoffPreservesParentExitCallback()
    {
        if (!OperatingSystem.IsWindows()) return;
        var temp = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-flow-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var cfgPath = Path.Combine(temp, "launcher.config.json");
        File.WriteAllText(cfgPath, "{}");
        try
        {
            var prefs = new LauncherUiPreferences();
            var events = new List<string>();
            var attempt = 0;
            var resultWindows = new List<Window>();
            var retryWindows = new List<Window>();
            var parentExited = false;

            static T FindById<T>(Window w, string id) where T : Control =>
                w.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == id);

            static void PumpUntil(Func<bool> condition, int timeoutMs = 5000)
            {
                var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (!condition() && DateTime.UtcNow < deadline)
                {
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(20);
                }
            }

            Func<UninstallOptions, CancellationToken, UninstallPlanSnapshot> reader = (_, _) =>
                new(new(cfgPath, Path.Combine(temp, "UeDtLauncher.exe"), "FLOW-PC", new(false, false),
                    [new(cfgPath, "선택한 등록 설정", 20, true)], [], "stable-flow"), null, null);
            Func<UninstallPlan, CancellationToken, PortableUninstall.UninstallOutcome> executor = (plan, _) =>
            {
                attempt++;
                if (attempt <= 2)
                    return new(Program.UninstallRefused, "시작 거부", plan.Configuration, plan.Executable,
                        plan.PcName, [], [], [], null, null, null, $"인계 실패 #{attempt}");
                return new(Program.UninstallHandedOff, "진행 중", plan.Configuration, plan.Executable,
                    plan.PcName, [], [], [], null, null, null, null);
            };
            Func<Window, UninstallPlan, UninstallSummary, LauncherUiPreferences, Task<bool>> autoConfirm =
                (_, _, _, _) => Task.FromResult(true);

            void OnHandedOff()
            {
                events.Add("parent-exit");
                parentExited = true;
            }

            var confirmWindow = PortableUninstallUi.CreateConfirmationWindow(
                cfgPath, Path.Combine(temp, "UeDtLauncher.exe"), null, prefs,
                extraBlockProvider: null, currentHelperDirectory: null,
                onHandedOff: OnHandedOff,
                onCompletedOutcome: outcome =>
                {
                    if (!OperatingSystem.IsWindows()) return;
                    events.Add("result-shown-1");
                    var rw = PortableUninstallUi.CreateResultWindow(null, outcome, null, prefs,
                        onRetryHandedOff: OnHandedOff,
                        readerOverride: reader,
                        executorOverride: executor,
                        confirmOverride: autoConfirm,
                        onRetryWindowCreated: w =>
                        {
                            events.Add("retry-created");
                            retryWindows.Add(w);
                        },
                        onResultWindowCreated: w =>
                        {
                            events.Add("result-shown-next");
                            resultWindows.Add(w);
                        });
                    resultWindows.Add(rw);
                    rw.Show();
                },
                readerOverride: reader,
                executorOverride: executor,
                confirmOverride: autoConfirm);
            confirmWindow.Closed += (_, _) => events.Add("confirm-closed");
            confirmWindow.Show();

            try
            {
                // Attempt 1 -> Refused -> Result Window 1 opens BEFORE Confirmation Window closes
                var removeBtn = FindById<Button>(confirmWindow, "uninstall-confirm");
                PumpUntil(() => removeBtn.IsEnabled);
                removeBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => resultWindows.Count == 1 && events.Contains("confirm-closed"));
                Assert.True(events.IndexOf("result-shown-1") < events.IndexOf("confirm-closed"),
                    "Result window must open before confirmation window closes.");

                // Click Retry on Result Window 1 -> Retry Confirmation Window 1
                var retryBtn1 = FindById<Button>(resultWindows[0], "uninstall-result-retry");
                retryBtn1.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => retryWindows.Count == 1);

                // Attempt 2 -> Refused -> Result Window 2 opens
                var retryRemoveBtn1 = FindById<Button>(retryWindows[0], "uninstall-confirm");
                PumpUntil(() => retryRemoveBtn1.IsEnabled);
                retryRemoveBtn1.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => resultWindows.Count == 2);

                // Click Retry on Result Window 2 -> Retry Confirmation Window 2
                var retryBtn2 = FindById<Button>(resultWindows[1], "uninstall-result-retry");
                retryBtn2.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => retryWindows.Count == 2);

                // Attempt 3 -> HandedOff -> original parent exit callback fires even after repeated retries!
                var retryRemoveBtn2 = FindById<Button>(retryWindows[1], "uninstall-confirm");
                PumpUntil(() => retryRemoveBtn2.IsEnabled);
                retryRemoveBtn2.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => parentExited);
                Assert.True(parentExited, "Repeated retry handoff must still invoke the original parent exit callback.");
            }
            finally
            {
                if (confirmWindow.IsVisible) confirmWindow.Close();
                foreach (var w in resultWindows) if (w.IsVisible) w.Close();
                foreach (var w in retryWindows) if (w.IsVisible) w.Close();
            }
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task SettingsUninstallDialogForwardsExitCallbackAndLiveWorkStateThroughResultRetry()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var prefs = new LauncherUiPreferences();
        var isWorking = false;
        var settingsExited = false;
        var attempt = 0;
        Window? resultWindow = null;
        Window? retryWindow = null;

        static T FindById<T>(Window w, string id) where T : Control =>
            w.GetVisualDescendants().OfType<T>().Single(c => AutomationProperties.GetAutomationId(c) == id);

        static T? TryFindById<T>(Window w, string id) where T : Control =>
            w.GetVisualDescendants().OfType<T>().SingleOrDefault(c => AutomationProperties.GetAutomationId(c) == id);

        static void PumpUntil(Func<bool> condition, int timeoutMs = 10_000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!condition() && DateTime.UtcNow < deadline)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Thread.Sleep(20);
            }
        }

        const string workBlockMessage = "설치 또는 업데이트 작업이 진행 중입니다. 작업이 끝난 뒤 다시 확인하세요.";
        Func<string?> extraBlock = () => isWorking ? workBlockMessage : null;
        Func<UninstallPlan, CancellationToken, PortableUninstall.UninstallOutcome> executor = (plan, _) =>
        {
            attempt++;
            if (attempt == 1)
                return new(Program.UninstallRefused, "시작 거부", plan.Configuration, plan.Executable,
                    plan.PcName, [], [], [], null, null, null, "첫 인계 실패");
            return new(Program.UninstallHandedOff, "진행 중", plan.Configuration, plan.Executable,
                plan.PcName, [], [], [], null, null, null, null);
        };

        // readerOverride is null so PortableUninstallUi uses the real ReadSnapshot path with extraBlockProvider
        var dialog = MainWindow.CreateSettingsUninstallDialog(
            fixture.Configuration, fixture.Executable, null, prefs,
            extraBlockProvider: extraBlock,
            onHandedOff: () => settingsExited = true,
            readerOverride: null,
            executorOverride: executor,
            confirmOverride: (_, _, _, _) => Task.FromResult(true),
            onResultWindowCreated: w => resultWindow = w,
            onRetryWindowCreated: w => retryWindow = w,
            windowsAccount: fixture.Account);
        dialog.Show();
        try
        {
            var removeBtn = FindById<Button>(dialog, "uninstall-confirm");
            PumpUntil(() => removeBtn.IsEnabled);
            Assert.True(removeBtn.IsEnabled);
            removeBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => resultWindow is not null);
            Assert.NotNull(resultWindow);

            // Start work before clicking Retry -> Retry window must show the forwarded work block banner and disable remove
            isWorking = true;
            var retryBtn = FindById<Button>(resultWindow!, "uninstall-result-retry");
            retryBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => retryWindow is not null);
            Assert.NotNull(retryWindow);

            var retryRemoveBtn = FindById<Button>(retryWindow!, "uninstall-confirm");
            var recheckBtn = FindById<Button>(retryWindow!, "uninstall-recheck");
            PumpUntil(() => TryFindById<TextBox>(retryWindow!, "uninstall-blocks")?.Text?.Contains(workBlockMessage, StringComparison.Ordinal) == true);
            var blocksBox = TryFindById<TextBox>(retryWindow!, "uninstall-blocks");
            Assert.NotNull(blocksBox);
            Assert.Contains(workBlockMessage, blocksBox!.Text);
            Assert.False(retryRemoveBtn.IsEnabled);

            // Finish work -> Recheck -> block clears, remove enables, handoff succeeds -> Settings exit callback fires!
            isWorking = false;
            recheckBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => retryRemoveBtn.IsEnabled && TryFindById<TextBox>(retryWindow!, "uninstall-blocks") is null);
            Assert.True(retryRemoveBtn.IsEnabled);
            Assert.Null(TryFindById<TextBox>(retryWindow!, "uninstall-blocks"));

            retryRemoveBtn.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => settingsExited);
            Assert.True(settingsExited);
        }
        finally
        {
            if (dialog.IsVisible) dialog.Close();
            if (resultWindow?.IsVisible == true) resultWindow.Close();
            if (retryWindow?.IsVisible == true) retryWindow.Close();
        }
    }

    [AvaloniaFact]
    public async Task ActiveSlotBootstrapExecutableDoesNotDeadlockOnAvaloniaUiThread()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.NotNull(SynchronizationContext.Current);
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var slotExe = CreateRecordedActiveSlot(fixture.Launcher, "1.2.2");

        // 1. Direct shared helper call on Avalonia UI thread must not deadlock
        var resolved = LauncherSlotPaths.BootstrapExecutable(slotExe);
        Assert.Equal(fixture.Executable, resolved, SafePath.FileSystemComparer);

        // 2. Settings button async opener with real recorded active slot opens within timeout,
        //    handles owner-close during background resolution, and shows failure message on error.
        var owner = new Window { Title = "설정" };
        var button = new Button { Content = "런처 제거..." };
        var feedback = new TextBlock { IsVisible = false };
        owner.Show();
        Window? opened = null;
        try
        {
            opened = await MainWindow.OpenPortableUninstallDialogAsync(
                owner, button, feedback, fixture.Configuration, slotExe, new LauncherUiPreferences(),
                () => null, () => { }, windowsAccount: fixture.Account).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(opened);
            Assert.True(button.IsEnabled);
            Assert.False(feedback.IsVisible);

            // Failure shows error feedback and re-enables button
            var failed = await MainWindow.OpenPortableUninstallDialogAsync(
                owner, button, feedback, fixture.Configuration, slotExe, new LauncherUiPreferences(),
                () => null, () => { },
                resolveExecutable: _ => throw new IOException("디스크 접근 오류")).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(failed);
            Assert.True(button.IsEnabled);
            Assert.True(feedback.IsVisible);
            Assert.Contains("디스크 접근 오류", feedback.Text);

            // Owner closed while background resolution is running -> returns null safely
            var gate = new ManualResetEventSlim(false);
            var pending = MainWindow.OpenPortableUninstallDialogAsync(
                owner, button, feedback, fixture.Configuration, slotExe, new LauncherUiPreferences(),
                () => null, () => { },
                resolveExecutable: _ => { gate.Wait(TimeSpan.FromSeconds(5)); return fixture.Executable; });
            Assert.False(button.IsEnabled);
            owner.Close();
            gate.Set();
            var cancelledByClose = await pending.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Null(cancelledByClose);
        }
        finally
        {
            if (opened?.IsVisible == true) opened.Close();
            if (owner.IsVisible) owner.Close();
        }
    }

    private static string CreateRecordedActiveSlot(string launcherRoot, string version)
    {
        var commit = new string('a', 40);
        var fullVersion = $"{version}+{commit}";
        var buildBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            version,
            commit,
            general = fullVersion,
            developer = fullVersion
        }, JsonFiles.Options));
        var exeBytes = new byte[256 * 1024];
        var devBytes = new byte[256 * 1024];
        Random.Shared.NextBytes(exeBytes);
        Random.Shared.NextBytes(devBytes);

        var manifest = new LauncherManifest
        {
            AppId = "ue-dt-launcher",
            Version = version,
            Platform = "windows-x64",
            Channel = "stable",
            EntryPoint = "UeDtLauncher.exe",
            Files =
            [
                new()
                {
                    Path = "UeDtLauncher.exe",
                    Sha256 = Convert.ToHexString(SHA256.HashData(exeBytes)).ToLowerInvariant(),
                    Size = exeBytes.Length
                },
                new()
                {
                    Path = "UeDtLauncher.Developer.exe",
                    Sha256 = Convert.ToHexString(SHA256.HashData(devBytes)).ToLowerInvariant(),
                    Size = devBytes.Length
                },
                new()
                {
                    Path = "launcher-build.json",
                    Sha256 = Convert.ToHexString(SHA256.HashData(buildBytes)).ToLowerInvariant(),
                    Size = buildBytes.Length
                }
            ]
        };
        var manifestBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest, JsonFiles.Options));
        var manifestHash = Convert.ToHexString(SHA256.HashData(manifestBytes)).ToLowerInvariant();

        var slotDir = Path.Combine(launcherRoot, "launcher-versions", $"{version}-{manifestHash}");
        Directory.CreateDirectory(slotDir);
        var slotExe = Path.Combine(slotDir, "UeDtLauncher.exe");
        File.WriteAllBytes(slotExe, exeBytes);
        File.WriteAllBytes(Path.Combine(slotDir, "UeDtLauncher.Developer.exe"), devBytes);
        File.WriteAllBytes(Path.Combine(slotDir, "launcher-build.json"), buildBytes);
        File.WriteAllBytes(Path.Combine(slotDir, "manifest.json"), manifestBytes);
        File.WriteAllText(Path.Combine(slotDir, "manifest.sig"), "test-signature");

        var stateDir = Path.Combine(launcherRoot, "launcher-update-state");
        Directory.CreateDirectory(stateDir);
        var attempt = Guid.NewGuid().ToString("N");
        var slotObj = new { version, manifestHash, origin = "http://127.0.0.1:1" };
        File.WriteAllText(Path.Combine(stateDir, "general.json"), JsonSerializer.Serialize(new
        {
            schema = 1,
            active = slotObj,
            acceptedAttempt = attempt
        }, JsonFiles.Options));
        File.WriteAllText(Path.Combine(stateDir, attempt + ".confirmed"), JsonSerializer.Serialize(new
        {
            attempt,
            slot = slotObj,
            pid = Environment.ProcessId
        }, JsonFiles.Options));
        return slotExe;
    }

    [Fact]
    public void WindowsPortableSupportFilesMatchesExactUninstallCmdAndRejectsModified()
    {
        var repoRoot = FindRepoRoot();
        var cmdPath = Path.Combine(repoRoot, "scripts", "uninstall-launcher.cmd");
        var raw = File.ReadAllText(cmdPath, Encoding.ASCII);
        var crlfSha = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(raw.ReplaceLineEndings("\r\n"))));
        var lfSha = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(raw.ReplaceLineEndings("\n"))));
        var modifiedSha = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(raw + "\r\nrem edited\r\n")));

        Assert.True(WindowsPortableSupportFiles.Matches(WindowsPortableSupportFiles.Uninstall, crlfSha));
        Assert.True(WindowsPortableSupportFiles.Matches(WindowsPortableSupportFiles.Uninstall, lfSha));
        Assert.False(WindowsPortableSupportFiles.Matches(WindowsPortableSupportFiles.Uninstall, modifiedSha));
    }

    [Fact]
    public void WindowsPortableZipInventoryIncludesUninstallAndPackCmdForBothEditions()
    {
        if (!OperatingSystem.IsWindows()) return;
        var repoRoot = FindRepoRoot();
        var modulePath = Path.Combine(repoRoot, "scripts", "WindowsPackaging.psm1");
        var temp = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-zip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var generalExe = Path.Combine(temp, "UeDtLauncher.exe");
            var devExe = Path.Combine(temp, "UeDtLauncher.Developer.exe");
            File.WriteAllText(generalExe, "synthetic-general");
            File.WriteAllText(devExe, "synthetic-developer");
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);

            var script = $"Import-Module '{modulePath}' -Force; " +
                $"New-LauncherPortableArchive '{generalExe}' '{outDir}' General | Out-Null; " +
                $"New-LauncherPortableArchive '{devExe}' '{outDir}' Developer | Out-Null";
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            // Avoid inheriting pwsh 7's PSModulePath into Windows PowerShell 5.1.
            psi.Environment.Remove("PSModulePath");
            using var proc = Process.Start(psi)!;
            var stderr = proc.StandardError.ReadToEnd();
            Assert.True(proc.WaitForExit(30_000), stderr);
            Assert.True(proc.ExitCode == 0, stderr);

            using (var genZip = ZipFile.OpenRead(Path.Combine(outDir, "launcher-win-x64.zip")))
            {
                var names = genZip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                Assert.Equal(["UeDtLauncher.exe", "prepare-launcher-folder.ps1", "uedt-update.ps1", "uninstall-launcher.cmd", WindowsPackEntry.FileName], names);
            }
            using (var devZip = ZipFile.OpenRead(Path.Combine(outDir, "launcher-win-x64-developer.zip")))
            {
                var names = devZip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                Assert.Equal(["UeDtLauncher.Developer.exe", "prepare-launcher-folder.ps1", "uninstall-launcher.cmd", WindowsPackEntry.FileName], names);
            }
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void UninstallCmdPassesUninstallUiInSpecialCharacterDirectoryAndReleasesWorkingDirectory()
    {
        if (!OperatingSystem.IsWindows()) return;
        var repoRoot = FindRepoRoot();
        var scriptSource = Path.Combine(repoRoot, "scripts", "uninstall-launcher.cmd");
        var baseDir = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-cmd-" + Guid.NewGuid().ToString("N"));
        var trickyDir = Path.Combine(baseDir, "한글 폴더 & 100% (test)");
        Directory.CreateDirectory(trickyDir);
        try
        {
            var copiedCmd = Path.Combine(trickyDir, "uninstall-launcher.cmd");
            File.Copy(scriptSource, copiedCmd);

            // 1. Missing EXE prints full quoted path + next steps, keeps stderr empty, and exits 1
            // Use /u (UTF-16LE stdout) so Korean directory names are preserved even on English CP437 CI runners.
            using (var missing = Process.Start(new ProcessStartInfo("cmd.exe", $"/u /d /c \"\"{copiedCmd}\"\"")
            {
                WorkingDirectory = trickyDir,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.Unicode,
                CreateNoWindow = true
            })!)
            {
                missing.StandardInput.WriteLine();
                missing.StandardInput.Close();
                var missingOut = missing.StandardOutput.ReadToEnd();
                var missingErr = missing.StandardError.ReadToEnd();
                Assert.True(missing.WaitForExit(10_000));
                Assert.Equal(1, missing.ExitCode);
                Assert.Equal("", missingErr.Trim());
                Assert.Contains("Launcher executable was not found", missingOut);
                Assert.Contains(trickyDir, missingOut);
                Assert.Contains("Settings - Uninstall", missingOut);
            }

            // 2. Compile a tiny harmless WinExe probe using the built-in Windows csc.exe so we run the UNMODIFIED uninstall-launcher.cmd
            var csc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe");
            Assert.True(File.Exists(csc), "Windows csc.exe is required to verify uninstall-launcher.cmd.");
            var probeCs = Path.Combine(baseDir, "Probe.cs");
            var probeExe = Path.Combine(baseDir, "Probe.exe");
            File.WriteAllText(probeCs, """
                using System;
                using System.Diagnostics;
                using System.IO;
                using System.Text;
                using System.Threading;
                class Probe {
                    static int Main(string[] args) {
                        var outPath = Environment.GetEnvironmentVariable("UEDT_CMD_PROBE_OUT");
                        var lines = new[] {
                            typeof(Probe).Assembly.Location,
                            Environment.CurrentDirectory,
                            string.Join("|", args),
                            Process.GetCurrentProcess().Id.ToString()
                        };
                        var temporary = outPath + ".tmp";
                        File.WriteAllLines(temporary, lines, Encoding.UTF8);
                        File.Move(temporary, outPath);
                        // Keep this probe alive until the test holds its process handle.
                        var wait = Stopwatch.StartNew();
                        while (!File.Exists(outPath + ".release") && wait.ElapsedMilliseconds < 20000)
                            Thread.Sleep(20);
                        return File.Exists(outPath + ".release") ? 0 : 1;
                    }
                }
                """, Encoding.UTF8);
            using (var compile = Process.Start(new ProcessStartInfo(csc, $"/nologo /target:winexe /out:\"{probeExe}\" \"{probeCs}\"")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
            })!)
            {
                var err = compile.StandardOutput.ReadToEnd() + compile.StandardError.ReadToEnd();
                Assert.True(compile.WaitForExit(20_000) && compile.ExitCode == 0, err);
            }

            // 3. Exercise UNMODIFIED uninstall-launcher.cmd for BOTH General and Developer editions in trickyDir
            foreach (var exeName in new[] { "UeDtLauncher.exe", "UeDtLauncher.Developer.exe" })
            {
                var targetExe = Path.Combine(trickyDir, exeName);
                var outFile = Path.Combine(baseDir, exeName + ".out.txt");
                File.Copy(probeExe, targetExe, overwrite: true);
                try
                {
                    var psi = new ProcessStartInfo("cmd.exe", $"/d /c \"\"{copiedCmd}\"\"")
                    {
                        WorkingDirectory = trickyDir,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    psi.Environment["UEDT_CMD_PROBE_OUT"] = outFile;
                    using var run = Process.Start(psi)!;
                    Assert.True(run.WaitForExit(10_000));
                    Assert.Equal(0, run.ExitCode);

                    var deadline = DateTime.UtcNow.AddSeconds(10);
                    while (!File.Exists(outFile) && DateTime.UtcNow < deadline) Thread.Sleep(50);
                    Assert.True(File.Exists(outFile), $"Stub {exeName} was not launched by uninstall-launcher.cmd.");
                    var lines = File.ReadAllLines(outFile, Encoding.UTF8);
                    Assert.Equal(4, lines.Length);
                    using var probe = Process.GetProcessById(int.Parse(lines[3], System.Globalization.CultureInfo.InvariantCulture));
                    _ = probe.SafeHandle;
                    File.WriteAllText(outFile + ".release", "");
                    Assert.True(probe.WaitForExit(10_000), $"Stub {exeName} did not exit.");
                    Assert.Equal(0, probe.ExitCode);
                    Assert.Equal(Path.GetFullPath(targetExe), Path.GetFullPath(lines[0]), StringComparer.OrdinalIgnoreCase);
                    Assert.DoesNotContain(trickyDir, lines[1], StringComparison.OrdinalIgnoreCase);
                    Assert.Equal("--uninstall-ui", lines[2]);
                }
                finally
                {
                    // Also release the probe if an assertion failed before the handshake.
                    if (!File.Exists(outFile + ".release")) File.WriteAllText(outFile + ".release", "");
                }
                // Both cmd.exe and its only child have exited and their handles are disposed.
                var deletion = Stopwatch.StartNew();
                while (true)
                {
                    try { File.Delete(targetExe); break; }
                    catch (Exception error) when (error.HResult is unchecked((int)0x80070005) or unchecked((int)0x80070020)
                        && deletion.Elapsed < TimeSpan.FromSeconds(3))
                    {
                        Thread.Sleep(50);
                    }
                }
            }
        }
        finally
        {
            if (Directory.Exists(baseDir)) Directory.Delete(baseDir, recursive: true);
        }
    }

    [Fact]
    public void CleanStaleHelpersRemovesOnlyVerifiedHelpersAndPreservesAllOtherFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-stale-" + Guid.NewGuid().ToString("N"));
        var receiptRoot = Path.Combine(root, "uninstall-receipts");
        Directory.CreateDirectory(receiptRoot);
        try
        {
            var account = new WindowsUninstallAccount(root, receiptRoot, "general", "", "", "");

            // 1. Valid completed helper -> SHOULD be cleaned along with its empty directory
            var id1 = "uedt-uninstall-" + Guid.NewGuid().ToString("N");
            var dir1 = Path.Combine(receiptRoot, id1);
            Directory.CreateDirectory(dir1);
            var exe1 = Path.Combine(dir1, "UeDtLauncher.exe");
            File.WriteAllBytes(exe1, Encoding.UTF8.GetBytes("verified-helper-1"));
            var sha1 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe1)));
            WriteReceipt(receiptRoot, id1, "완료", dir1, @"C:\inst\UeDtLauncher.exe", sha1);

            // 2. Valid helper with an extra user file inside -> helper EXE deleted, extra file & dir PRESERVED
            var id2 = "uedt-uninstall-" + Guid.NewGuid().ToString("N");
            var dir2 = Path.Combine(receiptRoot, id2);
            Directory.CreateDirectory(dir2);
            var exe2 = Path.Combine(dir2, "UeDtLauncher.exe");
            var extra2 = Path.Combine(dir2, "user-note.txt");
            File.WriteAllBytes(exe2, Encoding.UTF8.GetBytes("verified-helper-2"));
            File.WriteAllText(extra2, "keep-user-note");
            var sha2 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe2)));
            WriteReceipt(receiptRoot, id2, "일부 남음", dir2, @"C:\inst\UeDtLauncher.exe", sha2);

            // 3. Hash mismatch -> PRESERVED
            var id3 = "uedt-uninstall-" + Guid.NewGuid().ToString("N");
            var dir3 = Path.Combine(receiptRoot, id3);
            Directory.CreateDirectory(dir3);
            var exe3 = Path.Combine(dir3, "UeDtLauncher.exe");
            File.WriteAllBytes(exe3, Encoding.UTF8.GetBytes("tampered-helper-3"));
            WriteReceipt(receiptRoot, id3, "완료", dir3, @"C:\inst\UeDtLauncher.exe", new string('A', 64));

            // 4. In-progress receipt -> PRESERVED
            var id4 = "uedt-uninstall-" + Guid.NewGuid().ToString("N");
            var dir4 = Path.Combine(receiptRoot, id4);
            Directory.CreateDirectory(dir4);
            var exe4 = Path.Combine(dir4, "UeDtLauncher.exe");
            File.WriteAllBytes(exe4, Encoding.UTF8.GetBytes("running-helper-4"));
            var sha4 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe4)));
            WriteReceipt(receiptRoot, id4, "진행 중", dir4, @"C:\inst\UeDtLauncher.exe", sha4);

            // 5. Unrelated sibling file & folder -> PRESERVED
            var siblingFile = Path.Combine(receiptRoot, "unrelated.txt");
            var siblingDir = Path.Combine(receiptRoot, "other-folder");
            Directory.CreateDirectory(siblingDir);
            File.WriteAllText(siblingFile, "do-not-touch");
            File.WriteAllText(Path.Combine(siblingDir, "UeDtLauncher.exe"), "not-a-helper");

            var cleaned = PortableUninstall.CleanStaleHelpers(account);
            Assert.Equal(2, cleaned);

            Assert.False(File.Exists(exe1));
            Assert.False(Directory.Exists(dir1));

            Assert.False(File.Exists(exe2));
            Assert.True(File.Exists(extra2));
            Assert.True(Directory.Exists(dir2));

            Assert.True(File.Exists(exe3));
            Assert.True(File.Exists(exe4));
            Assert.True(File.Exists(siblingFile));
            Assert.True(File.Exists(Path.Combine(siblingDir, "UeDtLauncher.exe")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SummarizeClassifiesAllPortableUninstallReasonsDeterministically()
    {
        var entries = new UninstallEntry[]
        {
            // Remove entries from 4A
            new(@"C:\inst\UeDtLauncher.exe", "선택한 설치의 기본 런처", 100, true),
            new(@"C:\inst\prepare-launcher-folder.ps1", "휴대용 설치 보조 파일", 50, true),
            new(@"C:\inst\launcher-versions\1.2.2\UeDtLauncher.exe", "서명된 런처 업데이트 슬롯 파일", 100, true),
            new(@"C:\prof\launcher.config.json", "선택한 등록 설정", 20, true),
            new(@"C:\prof\enrollment-session.json", "선택한 등록 세션", 20, true),
            new(@"C:\prof\key.json", "이 등록만 쓰는 장치 키", 20, true),
            new(@"C:\prof\pub.pem", "이 등록의 서명 공개키 사본", 20, true),
            new(@"C:\prof\.first-launch-complete.json", "처음 설정 완료 기록", 20, true),
            new(@"C:\prof\launcher.config.json.enrollment.lock", "제거가 끝난 뒤 정리할 전용 잠금 파일", 0, true) { Kind = "lock" },
            new(@"C:\prof\logs\launcher.log", "이 등록의 일반 로그", 30, true),
            new(@"C:\prof\cache\part.partial", "3D 앱 다운로드의 전용 이어받기 파일", 30, true),
            new(@"C:\prof\cache\resume.json", "3D 앱 다운로드의 전용 이어받기 기록", 10, true),
            new(@"C:\prof\launcher.config.json.doctor.json", "선택한 등록의 확인·지원 로그", 30, true),
            new(@"C:\Users\u\Desktop\DT Launcher.lnk", "선택한 등록의 바로가기", 10, true),
            new(@"C:\apps\demo\app.pak", "3D 앱의 manifest 관리 파일", 500, true),
            new(@"C:\apps\demo\installed-manifest.json", "선택한 3D 앱의 설치 기록", 40, true),
            new(@"C:\apps\demo\swap.json", "완료된 설치 교체 기록", 10, true),
            new(@"C:\inst", "정리한 뒤 비어 있으면 폴더 제거", null, true) { Kind = "empty-directory" },
            // Keep entries from 4A
            new(@"C:\apps\keep", "3D 앱과 재사용에 필요한 설치 기록을 남깁니다.", 200, false),
            new(@"C:\apps\keep-meta", "3D 앱 설치·실행 기록", 20, false),
            new(@"C:\apps\shared", "다른 계정이 쓰거나 앱 폴더 소유를 확인할 수 없습니다.", 200, false),
            new(@"C:\prof\verify.log", "확인·지원 로그를 기본으로 남깁니다.", 15, false),
            new(@"C:\prof\diag.doctor.json", "등록 진단 보고서를 기본으로 남깁니다.", 15, false),
            new(@"C:\inst\user.txt", "이 설치의 소유를 확인할 수 없는 파일 또는 폴더", 5, false)
        };

        var plan = MakePlan("all-reasons", removeApps: true, removeLogs: true, entries: entries);
        var summary = PortableUninstallSession.Summarize(plan, null);

        var removeMap = summary.RemoveCategories.ToDictionary(c => c.Label, c => c.Count);
        Assert.Equal(3, removeMap["런처 파일"]);
        Assert.Equal(6, removeMap["등록 설정·키"]);
        Assert.Equal(4, removeMap["로그·임시 파일"]);
        Assert.Equal(1, removeMap["바로가기"]);
        Assert.Equal(3, removeMap["3D 앱"]);
        Assert.Equal(1, removeMap["비어 있으면 지울 폴더"]);

        var keepMap = summary.KeepCategories.ToDictionary(c => c.Label, c => c.Count);
        Assert.Equal(3, keepMap["3D 앱과 설치 기록"]);
        Assert.Equal(2, keepMap["확인·지원 로그"]);
        Assert.Equal(1, keepMap["그 외 남길 파일·폴더"]);
    }

    [Fact]
    public async Task SummarizeClassifiesRealPortableUninstallPlanEntriesAcrossAllCategories()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc");
        fixture.InstallSimpleApp(layout, "1.0.0");
        // Add real doctor log & verify log inside profile
        await fixture.AddDiagnosis("fixture-pc");
        await fixture.AddVerifyLog("fixture-pc");

        // Add real launcher transfer cache (PortableUninstallRegistrationFiles.cs:259,277)
        Directory.CreateDirectory(Path.Combine(fixture.Launcher, "launcher-update-state"));
        var transferDigest = new string('a', 64);
        var transferDir = Path.Combine(fixture.Launcher, "staging", "launcher", "transfer-windows-x64-general", transferDigest);
        Directory.CreateDirectory(transferDir);
        var transferManifest = Path.Combine(transferDir, "manifest.json");
        File.WriteAllText(transferManifest, "{}");

        // Add real 3D app resume cache (.partial + resume.json, PortableUninstall.cs:325-349)
        // Use a short private state root so the 3x64-hex resume-cache path stays below Windows MAX_PATH (260).
        var shortRoot = Path.Combine(Path.GetPathRoot(fixture.Path)!, "u" + Guid.NewGuid().ToString("N")[..3]);
        var shortInfo = Directory.CreateDirectory(shortRoot);
        var acl = shortInfo.GetAccessControl();
        acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            currentUser, System.Security.AccessControl.FileSystemRights.FullControl,
            System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
            System.Security.AccessControl.PropagationFlags.None,
            System.Security.AccessControl.AccessControlType.Allow));
        shortInfo.SetAccessControl(acl);
        try
        {
            var cfg = await JsonFiles.ReadAsync<LauncherConfig>(fixture.Configuration, CancellationToken.None);
            cfg.ProjectId = "a";
            cfg.StateRootDir = shortRoot;
            cfg.InstallDir = Path.Combine(shortRoot, "i");
            await JsonFiles.WriteAsync(fixture.Configuration, cfg);

            var shortAppDir = Directory.CreateDirectory(Path.Combine(cfg.InstallDir, "a", "prod", "stable", "1.0.0", "windows-x64")).FullName;
            var shortMeta = Directory.CreateDirectory(Path.Combine(shortRoot, "a", "prod", "stable", "1.0.0", "windows-x64")).FullName;
            var shortExe = Path.Combine(shortAppDir, "a.exe");
            File.WriteAllText(shortExe, "app");
            var shortManifest = new LauncherManifest
            {
                AppId = "a", Version = "1.0.0", Platform = "windows-x64", Channel = "stable", EntryPoint = "a.exe",
                Files = [new() { Path = "a.exe", Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(shortExe))), Size = new FileInfo(shortExe).Length }]
            };
            var shortManifestPath = Path.Combine(shortMeta, "installed-manifest.json");
            await JsonFiles.WriteAsync(shortManifestPath, shortManifest);
            await JsonFiles.WriteAsync(Path.Combine(shortMeta, "install-state.json"), new InstallState
            {
                Version = "1.0.0", Platform = "windows-x64", Channel = "stable", Environment = "prod",
                ManifestSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(shortManifestPath)))
            });

            var release = new ReleaseSelection("a", "prod", "stable", "windows-x64", "1.0.0");
            var owner = RuntimeIdentities.Current().Owner;
            var resumeDigest = new string('b', 64);
            var resumeDir = Path.Combine(shortMeta, "resume-cache", "v3",
                ResumeCache.Digest(owner + "\0" + release.ReleaseId), resumeDigest);
            Directory.CreateDirectory(resumeDir);
            var resumeRecord = Path.Combine(resumeDir, "resume.json");
            File.WriteAllText(resumeRecord, JsonSerializer.Serialize(
                new ResumeRecord(3, release.ReleaseId, resumeDigest, owner, "", 1024), JsonFiles.Options));
            var resumePartial = Path.Combine(resumeDir, new string('c', 64) + ".partial");
            File.WriteAllText(resumePartial, "partial-data");

            // Add real Windows desktop shortcut (PortableUninstall.cs:82)
            var desktopDir = Path.Combine(fixture.Path, "desktop");
            Directory.CreateDirectory(desktopDir);
            var shortcutPath = Path.Combine(desktopDir, "DT Launcher.lnk");
            using (var link = new WindowsShellLink
            {
                TargetPath = fixture.Executable,
                WorkingDirectory = Path.GetDirectoryName(fixture.Configuration)!,
                Arguments = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(fixture.Configuration),
                Description = "UE-DT Launcher per-user shortcut"
            })
            {
                link.Save(shortcutPath);
            }

            var account = fixture.Account with { Desktop = desktopDir };
            var plan = new PortableUninstall(fixture.Configuration, fixture.Executable, new(RemoveApps: true, RemoveSupportLogs: true), account)
                .Read(CancellationToken.None);
            Assert.Contains(plan.Entries, e => e.Remove && SafePath.FileSystemComparer.Equals(e.Path, transferManifest) && e.Reason.Contains("전송 캐시"));
            Assert.Contains(plan.Entries, e => e.Remove && SafePath.FileSystemComparer.Equals(e.Path, resumePartial) && e.Reason.Contains("이어받기 파일"));
            Assert.Contains(plan.Entries, e => e.Remove && SafePath.FileSystemComparer.Equals(e.Path, resumeRecord) && e.Reason.Contains("이어받기 기록"));
            Assert.Contains(plan.Entries, e => e.Remove && SafePath.FileSystemComparer.Equals(e.Path, shortcutPath) && e.Reason.Contains("바로가기"));

            var apps = InstalledAppInventory.Read(fixture.Configuration, CancellationToken.None);
            var summary = PortableUninstallSession.Summarize(plan, apps);
            var removeMap = summary.RemoveCategories.ToDictionary(c => c.Label, c => c.Count);

            Assert.True(removeMap.GetValueOrDefault("런처 파일") >= 1);
            Assert.True(removeMap.GetValueOrDefault("등록 설정·키") >= 2);
            Assert.True(removeMap.GetValueOrDefault("로그·임시 파일") >= 5); // transfer cache + resume partial + resume record + doctor + verify
            Assert.Equal(1, removeMap.GetValueOrDefault("바로가기"));
            Assert.True(removeMap.GetValueOrDefault("3D 앱") >= 2);
            Assert.True(removeMap.GetValueOrDefault("비어 있으면 지울 폴더") >= 1);
        }
        finally
        {
            if (Directory.Exists(shortRoot)) Directory.Delete(shortRoot, recursive: true);
        }
    }

    [Fact]
    public void HandoffPreservesApprovedPcNameAndAllowsNullWhenUnknown()
    {
        var withPc = new PortableUninstall.Handoff(@"C:\cfg.json", @"C:\UeDtLauncher.exe", new(false, false), "abc", @"C:\r.json", ShowUi: true, PcName: "REGISTERED-PC-99");
        Assert.Equal("REGISTERED-PC-99", withPc.PcName);
        var withoutPc = new PortableUninstall.Handoff(@"C:\cfg.json", @"C:\UeDtLauncher.exe", new(false, false), "abc", @"C:\r.json", ShowUi: true);
        Assert.Null(withoutPc.PcName);
    }

    private static void WriteReceipt(string receiptRoot, string id, string status, string helperDir, string executable, string helperSha)
    {
        var payload = new
        {
            status,
            configuration = @"C:\inst\launcher.config.json",
            executable,
            removed = Array.Empty<string>(),
            remaining = Array.Empty<string>(),
            kept = Array.Empty<string>(),
            helperDirectory = helperDir,
            diagnosisSha256 = (string?)null,
            helperSha256 = helperSha
        };
        File.WriteAllText(Path.Combine(receiptRoot, id + ".json"), JsonSerializer.Serialize(payload, JsonFiles.Options));
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "UeDtLauncher.sln"))) return dir.FullName;
        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
