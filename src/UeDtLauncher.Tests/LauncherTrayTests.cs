using System.Reflection;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class LauncherTrayTests
{
    [Fact]
    public async Task AutomaticLauncherApplyDefaultsOffAndPreservesLegacyUiPreferences()
    {
        using var fixture = new Fixture();
        File.WriteAllText(fixture.PreferencesPath, """{"textScale":1.25,"keepInTray":true,"trayCheckMinutes":60}""");
        var legacy = LauncherUiPreferences.Load(fixture.PreferencesPath);
        Assert.False(legacy.AutoApplyLauncherUpdate);
        await LauncherUiPreferences.UpdateAsync(fixture.PreferencesPath, value => value with { AutoApplyLauncherUpdate = true });
        var enabled = LauncherUiPreferences.Load(fixture.PreferencesPath);
        Assert.Equal(legacy with { AutoApplyLauncherUpdate = true }, enabled);
        await LauncherUiPreferences.UpdateAsync(fixture.PreferencesPath, value => value with { AutoApplyLauncherUpdate = false });
        Assert.Equal(legacy, LauncherUiPreferences.Load(fixture.PreferencesPath));
    }

    [Fact]
    public void LastCheckUsesTheRecordedOutcomeIndependentlyOfAgentConnection()
    {
        var noCheck = new LauncherTrayStatus([], ConnectionFailed: true);
        Assert.Equal("최근 확인", noCheck.LastCheckLabel);

        var success = new LauncherTrayStatus([]) { LastCheckedAt = DateTimeOffset.UnixEpoch };
        Assert.Equal("최근 확인", (success with { ConnectionFailed = true }).LastCheckLabel);

        var failure = success with { CheckFailed = true };
        Assert.Equal("최근 확인 시도", failure.LastCheckLabel);
        Assert.Equal("최근 확인 시도", (failure with { Checking = true }).LastCheckLabel);
    }

    [AvaloniaFact]
    public void PreparedUpdateWindowUsesTheRealPresentationWithItsServicesDeferred()
    {
        var directory = Directory.CreateTempSubdirectory("uedt-gui-trial-");
        try
        {
            var path = Path.Combine(directory.FullName, "launcher.config.json");
            File.WriteAllText(path, "{}");
            var window = new MainWindow(new LauncherStartupOptions(path, LauncherConfigSource.Portable, true),
                null, new LauncherUiPreferences(1.25), startServices: true, deferServices: true);
            window.EnableTray((_, _, _) => throw new InvalidOperationException("Trial tray checked before commit."));
            try
            {
                window.Show();
                Assert.True(window.CanConfirmLauncherStartup);
                Assert.True(window.IsVisible);
                Assert.NotNull(window.Content);
                Assert.False(window.StatusTimerRunning);
                Assert.True(window.StartupCompletion.IsCompletedSuccessfully);
            }
            finally { window.Close(); }
        }
        finally { directory.Delete(recursive: true); }
    }

    [AvaloniaFact]
    public void NativeCheckItemNamesTheProgramUpdate()
    {
        var item = LauncherTray.CreateCheckItem();
        Assert.Equal("새 버전 확인", item.Header);
        Assert.Equal("3D 프로그램 새 버전 확인", item.ToolTip);
        var presenter = new MenuFlyoutPresenter();
        var generated = new MenuItem { Header = item.Header };
        presenter.Items.Add(generated);
        var host = new Window { Content = presenter };
        try
        {
            host.Show();
            host.UpdateLayout();
            Assert.Equal(item.ToolTip, AutomationProperties.GetName(generated));
        }
        finally { host.Close(); }
    }

    [AvaloniaFact]
    public void NativeMenuShowsLauncherVersionAndSelfUpdateProgress()
    {
        var version = new NativeMenuItem();
        var status = new NativeMenuItem();
        var stages = new[]
        {
            (LauncherUpdateStartup.CheckingNotice, "확인 중"),
            (LauncherUpdateStartup.DownloadNotice(37), "받는 중 · 37%"),
            (LauncherUpdateStartup.CheckNotice(LauncherUpdateDiagnostics.Result(LauncherUpdateReason.Ready)), "준비됨 — 완전 종료"),
            (LauncherUpdateStartup.CheckNotice(LauncherUpdateDiagnostics.Result(LauncherUpdateReason.UpToDate)), "최신 버전 사용 중"),
            (LauncherUpdateStartup.CheckNotice(LauncherUpdateDiagnostics.Result(LauncherUpdateReason.CatalogAuthentication)), "실패 · Linux 패키징 배포 서버 인증")
        };
        foreach (var (notice, expected) in stages)
        {
            LauncherTray.RenderLauncherUpdateRows(version, status, notice, applied: false);
            Assert.Equal($"런처 {MainWindow.LauncherDisplayVersion}", version.Header);
            Assert.True(status.IsVisible);
            Assert.Contains(expected, status.Header);
        }
        var presenter = new MenuFlyoutPresenter();
        var updateRow = new MenuItem { Header = status.Header, IsEnabled = false };
        presenter.Items.Add(updateRow);
        var host = new Window { Content = presenter, SizeToContent = SizeToContent.WidthAndHeight };
        try
        {
            host.Show();
            host.UpdateLayout();
            var text = Assert.Single(updateRow.GetVisualDescendants().OfType<TextBlock>(),
                block => block.Text == "런처 업데이트 확인 실패 · Linux 패키징 배포 서버 인증 실패");
            Assert.InRange(text.TextLayout.Width, 1, text.Bounds.Width + 1);
            Assert.InRange(text.TextLayout.Height, 1, text.Bounds.Height + 1);
        }
        finally { host.Close(); }
        LauncherTray.RenderLauncherUpdateRows(version, status, null, applied: true);
        Assert.Equal($"런처 {MainWindow.LauncherDisplayVersion} · 업데이트 적용됨", version.Header);
        Assert.False(status.IsVisible);
    }

    [AvaloniaFact]
    public async Task TenCloseAndOpenCyclesKeepTheSameTimerUntilExplicitExit()
    {
        using var fixture = new Fixture();
        var window = fixture.Window;
        var timer = Field(window, "_agentStatusTimer");
        var cache = (Dictionary<string, Bitmap>)Field(window, "_projectVisualCache");
        cache.Add("fixture", new WriteableBitmap(new(1, 1), new(96, 96)));
        var closed = 0;
        window.Closed += (_, _) => closed++;
        window.Show();
        await window.StartupCompletion;
        for (var cycle = 0; cycle < 10; cycle++)
        {
            window.Close();
            Assert.False(window.IsVisible);
            Assert.Equal(0, closed);
            Assert.True(window.StatusTimerRunning);
            Assert.Same(timer, Field(window, "_agentStatusTimer"));
            Assert.Single(cache);
            window.OpenFromTray();
            Assert.True(window.IsVisible);
        }
        window.Close();
        await window.ExitFromTrayAsync();
        Assert.Equal(1, closed);
        Assert.False(window.StatusTimerRunning);
        Assert.Empty(cache);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PresentationCloseReleasesAssetsAndReopenUsesTheSameTraySession(bool reopen)
    {
        using var fixture = new Fixture(noticeSeen: false);
        var dashboard = fixture.CreateWindow(new(), startServices: false);
        Window? presentation = dashboard;
        var exits = 0;
        dashboard.EnablePresentationRelease(window => presentation = window, () => exits++);
        var cache = (Dictionary<string, Bitmap>)Field(dashboard, "_projectVisualCache");
        cache.Add("fixture", new WriteableBitmap(new(1, 1), new(96, 96)));
        try
        {
            dashboard.Show();
            dashboard.Close();
            Assert.Null(presentation);
            Assert.Null(dashboard.Content);
            Assert.Empty(cache);
            Assert.Equal(0, exits);
            await dashboard.TrayNoticeSaved;
            Assert.True(Assert.IsType<Window>(Field(dashboard, "_trayNotice")).IsVisible);

            await dashboard.CheckTrayUpdatesAsync();
            Assert.True(dashboard.TrayStatus.HasUpdate);
            Assert.Equal(0, fixture.Backend.Executions);

            if (reopen)
            {
                Assert.True(dashboard.OpenFromTray());
                var reopened = Assert.IsType<Window>(presentation);
                Assert.NotSame(dashboard, reopened);
                Assert.NotNull(reopened.Content);
                Assert.Null(FieldOrNull(dashboard, "_trayNotice"));
                reopened.Close();
                Assert.Null(reopened.Content);
                Assert.Null(presentation);
                Assert.Null(FieldOrNull(dashboard, "_trayNotice"));
            }
        }
        finally { await dashboard.ExitFromTrayAsync(); }
        Assert.Equal(1, exits);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FirstCloseAfterMissingOrCorruptPreferencesShowsOneNotice(bool corrupt)
    {
        using var fixture = new Fixture(noticeSeen: false);
        if (corrupt) File.WriteAllText(fixture.PreferencesPath, "{broken json");
        var window = fixture.CreateWindow(LauncherUiPreferences.Load(fixture.PreferencesPath), startServices: false);
        try
        {
            window.Show();
            window.Close();
            Assert.False(window.IsVisible);
            await window.TrayNoticeSaved;
            Assert.True(Assert.IsType<Window>(Field(window, "_trayNotice")).IsVisible);
            Assert.True(LauncherUiPreferences.Load(fixture.PreferencesPath).HasSeenTrayNotice);
            window.OpenFromTray();
            window.Close();
            Assert.False(window.IsVisible);
            Assert.Null(FieldOrNull(window, "_trayNotice"));
        }
        finally { await window.ExitFromTrayAsync(); }
    }

    [AvaloniaFact]
    public async Task ReopenBeforeNoticeClaimCompletesShowsItOnTheNextClose()
    {
        using var fixture = new Fixture(noticeSeen: false);
        var dashboard = fixture.CreateWindow(new(), startServices: false);
        Window? presentation = dashboard;
        dashboard.EnablePresentationRelease(view => presentation = view, () => { });
        try
        {
            dashboard.Show();
            using (SingleInstanceLock.Acquire(fixture.PreferencesPath + ".lock"))
            {
                dashboard.Close();
                Assert.True(dashboard.OpenFromTray());
            }
            await dashboard.TrayNoticeSaved;
            Assert.Null(FieldOrNull(dashboard, "_trayNotice"));
            presentation!.Close();
            Assert.True(Assert.IsType<Window>(Field(dashboard, "_trayNotice")).IsVisible);
        }
        finally { await dashboard.ExitFromTrayAsync(); }
    }

    [AvaloniaFact]
    public async Task TwoEditionsClaimTheSharedNoticeBeforeEitherShowsIt()
    {
        using var fixture = new Fixture(noticeSeen: false);
        var general = fixture.CreateWindow(new(), startServices: false, edition: LauncherEdition.General);
        var developer = fixture.CreateWindow(new(), startServices: false);
        try
        {
            general.Show();
            developer.Show();
            using (SingleInstanceLock.Acquire(fixture.PreferencesPath + ".lock"))
            {
                general.Close();
                developer.Close();
                Assert.Null(FieldOrNull(general, "_trayNotice"));
                Assert.Null(FieldOrNull(developer, "_trayNotice"));
            }
            await Task.WhenAll(general.TrayNoticeSaved, developer.TrayNoticeSaved);
            Assert.Single(new[] { general, developer }, window =>
                FieldOrNull(window, "_trayNotice") is Window { IsVisible: true });
            Assert.True(LauncherUiPreferences.Load(fixture.PreferencesPath).HasSeenTrayNotice);
        }
        finally
        {
            await general.ExitFromTrayAsync();
            await developer.ExitFromTrayAsync();
        }
    }

    [AvaloniaFact]
    public async Task TrayOptOutClosesWindowAndStopsPolling()
    {
        using var fixture = new Fixture(keepInTray: false);
        var window = fixture.Window;
        var closed = 0;
        window.Closed += (_, _) => closed++;
        window.Show();
        await window.StartupCompletion;
        window.Close();
        Assert.Equal(1, closed);
        Assert.False(window.StatusTimerRunning);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TimerAndManualPollOnlyCheckAllowedRecommendations(bool managed)
    {
        using var fixture = new Fixture(managed: managed);
        var window = fixture.CreateWindow(new() { TrayCheckMinutes = 15 }, startServices: false);
        try
        {
            var model = (LauncherDashboardViewModel)Field(window, "_viewModel");
            await window.CheckTrayUpdatesAsync();
            Assert.Equal(fixture.Clock.GetUtcNow(), window.TrayStatus.LastCheckedAt);
            Assert.False(window.TrayStatus.Checking);
            Assert.Equal("새 버전 있음", window.TrayStatus.UpdateLabel);
            Assert.Equal(["demo", "second"], fixture.Backend.Checks.Select(check => check.ProjectId));
            Assert.All(fixture.Backend.Checks, check => Assert.Equal("2.0.0", check.Selection?.Version));
            Assert.Equal(0, fixture.Backend.Executions);
            Assert.True(window.TrayStatus.HasUpdate);
            Assert.Equal(["업데이트 있음", "최신 상태", "실행 버전 지정 대기"], window.TrayStatus.Projects.Select(row => row.Status));
            Assert.Equal("1.0.0", model.Config.RequestedVersion);
            Assert.Equal("demo", model.Config.ProjectId);
            Assert.Null(model.ProjectStatus);
            if (!managed)
            {
                fixture.Clock.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
                await window.PollStatusAsync();
                Assert.Equal(2, fixture.Backend.Checks.Count);
                fixture.Clock.Advance(TimeSpan.FromSeconds(1));
                await window.PollStatusAsync();
                Assert.Equal(4, fixture.Backend.Checks.Count);
                Assert.Equal(fixture.Clock.GetUtcNow(), window.TrayStatus.LastCheckedAt);
                Assert.Equal(0, fixture.Backend.Executions);
            }
        }
        finally { await window.ExitFromTrayAsync(); }
    }

    [AvaloniaFact]
    public async Task StandaloneCatalogPinsTheRecommendedVersionWithoutMigratingLegacyFiles()
    {
        using var directory = new TempDirectory();
        var configPath = Path.Combine(directory.Path, "config.json");
        var legacy = Path.Combine(directory.Path, "installed-manifest.json");
        const string originalManifest = """{"version":"1.0.0"}""";
        File.WriteAllText(legacy, originalManifest);
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var configuration = new LauncherConfig
        {
            ProjectId = "demo", TargetPlatform = platform, CatalogUrl = "https://fixture.invalid/catalog.json",
            ManifestUrl = "https://fixture.invalid/manifest.json", StateRootDir = ".state",
            InstallDir = "apps", LogDir = "logs", InstalledManifestPath = "installed-manifest.json"
        };
        await JsonFiles.WriteAsync(configPath, configuration);
        var backend = new Backend();
        var window = new MainWindow(new(configPath, LauncherConfigSource.Explicit, true), null, new(), false, backend,
            preferencesPath: Path.Combine(directory.Path, "ui-preferences.json"));
        window.EnableTray((_, _, _) => Task.FromResult(new CatalogSnapshot
        {
            SelectionPolicy = CatalogRecommendation.ExplicitPolicy,
            Projects = [new() { ProjectId = "demo", DisplayName = "demo" }],
            Releases = [new() { ProjectId = "demo", Version = "2.0.0", Environment = "prod", Channel = "stable", Platform = platform, IsLatest = true }]
        }));
        try
        {
            await window.CheckTrayUpdatesAsync();
            var check = Assert.Single(backend.Checks);
            Assert.Null(check.Selection);
            Assert.Equal("exact", check.VersionPolicy);
            Assert.Equal("2.0.0", check.RequestedVersion);
            Assert.True(window.TrayStatus.HasUpdate);
            Assert.Equal(originalManifest, File.ReadAllText(legacy));
            Assert.False(Directory.Exists(Path.Combine(directory.Path, ".state")));
            Assert.Equal(0, backend.Executions);
        }
        finally { await window.ExitFromTrayAsync(); }
    }

    [AvaloniaFact]
    public async Task SettingsApplyChangesThePortableTimerAndPersistsUserPreference()
    {
        using var fixture = new Fixture();
        var window = fixture.Window;
        window.Show();
        await window.StartupCompletion;
        await window.CheckTrayUpdatesAsync();
        Assert.Equal(TimeSpan.FromMinutes(30), window.StatusTimerInterval);
        var dialog = window.ShowEnterpriseSettings(true);
        Find<CheckBox>(dialog, "keep-in-tray").IsChecked = false;
        Find<ComboBox>(dialog, "tray-check-interval").SelectedIndex = 2;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) => closed.TrySetResult();
        Find<Button>(dialog, "dialog-confirm").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromMinutes(60), window.StatusTimerInterval);
        var preferences = LauncherUiPreferences.Load(fixture.PreferencesPath);
        Assert.False(preferences.KeepInTray);
        Assert.Equal(60, preferences.TrayCheckMinutes);
    }

    [AvaloniaFact]
    public async Task PortableSettingsIgnoreAndPreserveLegacyProgramOptIn()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        const string legacyJson = """{"hasSeenFirstRunGuide":true,"hasSeenTrayNotice":true,"autoUpdateInstalledPrograms":true,"autoApplyLauncherUpdate":true}""";
        await File.WriteAllTextAsync(fixture.PreferencesPath, legacyJson);
        var window = fixture.CreateWindow(LauncherUiPreferences.Load(fixture.PreferencesPath), startServices: false);
        window.Show();
        try
        {
            var dialog = window.ShowEnterpriseSettings(developer: false);
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<CheckBox>(),
                check => AutomationProperties.GetAutomationId(check) == "auto-update-installed-programs");
            Assert.True(Find<CheckBox>(dialog, "auto-apply-launcher-update").IsChecked);
            Assert.Equal(legacyJson, await File.ReadAllTextAsync(fixture.PreferencesPath));

            Find<ComboBox>(dialog, "tray-check-interval").SelectedIndex = 2;
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Closed += (_, _) => closed.TrySetResult();
            Find<Button>(dialog, "dialog-confirm").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var saved = LauncherUiPreferences.Load(fixture.PreferencesPath);
            Assert.Equal(60, saved.TrayCheckMinutes);
            Assert.True(saved.AutoApplyLauncherUpdate);
            using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(fixture.PreferencesPath));
            Assert.True(json.RootElement.GetProperty("autoUpdateInstalledPrograms").GetBoolean());
        }
        finally { await window.ExitFromTrayAsync(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SlowProjectKeepsEarlierBadgeAndAllowsLaterProjects(bool managed)
    {
        using var fixture = new Fixture(managed: managed);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waitingAttempts = 0;
        fixture.Backend.BeforeCheck = async (context, token) =>
        {
            if (managed && context.ProjectId == "waiting" && ++waitingAttempts == 1)
                throw new AgentOperationException("busy", "fixture", "The previous read is draining.");
            if (context.ProjectId != "second") return;
            secondStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };
        var clock = new ControlledTimerClock();
        var window = fixture.CreateWindow(new(), startServices: false, queryTimeout: TimeSpan.FromSeconds(1),
            promoteWaiting: true, clock: clock);
        try
        {
            var scanning = window.CheckTrayUpdatesAsync();
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(window.TrayStatus.HasUpdate);
            Assert.True(window.TrayCheckAvailable);
            using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await clock.FireNextAsync(TimeSpan.FromSeconds(1), watchdog.Token);
            if (managed)
                await clock.FireNextAsync(TimeSpan.FromMilliseconds(250), watchdog.Token);
            await scanning.WaitAsync(watchdog.Token);
            string[] expected = managed ? ["demo", "second", "waiting", "waiting"] : ["demo", "second", "waiting"];
            Assert.Equal(expected, fixture.Backend.Checks.Select(check => check.ProjectId));
            Assert.Equal(["업데이트 있음", "확인 필요", "최신 상태"], window.TrayStatus.Projects.Select(row => row.Status));
            Assert.Equal(0, fixture.Backend.Executions);
        }
        finally { await window.ExitFromTrayAsync(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrayCatalogWaitShowsTheDelayUntilTheCheckFinishes(bool busy)
    {
        using var fixture = new Fixture(managed: false);
        var window = fixture.CreateWindow(new(), startServices: false);
        var clock = new ControlledTimerClock();
        var announced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = TimeSpan.FromSeconds(busy ? 2 : 60);
        window.EnableTrayWithProgress(async (_, _, progress, token) =>
        {
            progress(busy ? new(CatalogResolver.BusyWaitStage, "목록 자동 재시도 중") : DistributionReadRetry.WaitProgress(60));
            await Task.Delay(wait, clock, token);
            return new CatalogSnapshot();
        }, clock);
        window.TrayStatusChanged += () =>
        {
            if (busy ? window.TrayStatus.CatalogBusy : window.TrayStatus.RetryAfterSeconds == 60) announced.TrySetResult();
        };
        try
        {
            var check = window.CheckTrayUpdatesAsync();
            await announced.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(busy ? "서버가 잠시 바쁩니다 · 목록 다시 확인 중" : "서버 대기 (429) · 약 60초", window.TrayStatus.UpdateLabel);
            Assert.Equal(busy, clock.HasActiveTimer(TimeSpan.FromSeconds(30)));
            Assert.Equal(!busy, clock.HasActiveTimer(TimeSpan.FromSeconds(90)));
            using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await clock.FireNextAsync(wait, watchdog.Token);
            await check.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Null(window.TrayStatus.RetryAfterSeconds);
            Assert.False(window.TrayStatus.Checking);
            Assert.False(window.TrayStatus.CatalogBusy);
            Assert.False(clock.HasActiveTimer(TimeSpan.FromSeconds(90)));
        }
        finally
        {
            await window.ExitFromTrayAsync();
        }
    }

    [AvaloniaFact]
    public async Task TrayProjectCheckHonorsTheDelayAfterTheCatalogHasLoaded()
    {
        using var fixture = new Fixture(managed: false);
        var clock = new ControlledTimerClock();
        var window = fixture.CreateWindow(new(), startServices: false, clock: clock);
        var announced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Backend.ReportCheckProgress = async (context, progress, token) =>
        {
            if (context.ProjectId != "second") return;
            progress(DistributionReadRetry.WaitProgress(60));
            await Task.Delay(TimeSpan.FromSeconds(60), clock, token);
        };
        window.TrayStatusChanged += () =>
        {
            if (window.TrayStatus.RetryAfterSeconds == 60) announced.TrySetResult();
        };
        try
        {
            var check = window.CheckTrayUpdatesAsync();
            await announced.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(window.TrayStatus.HasUpdate);
            Assert.Equal("서버 대기 (429) · 약 60초", window.TrayStatus.UpdateLabel);
            Assert.False(clock.HasActiveTimer(TimeSpan.FromSeconds(30)));
            Assert.True(clock.HasActiveTimer(TimeSpan.FromSeconds(90)));
            using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await clock.FireNextAsync(TimeSpan.FromSeconds(60), watchdog.Token);
            await check.WaitAsync(watchdog.Token);
            Assert.False(window.TrayStatus.CheckFailed);
            Assert.Contains(window.TrayStatus.Projects, row => row.Name == "second" && row.Status == "최신 상태");
            Assert.Null(window.TrayStatus.RetryAfterSeconds);
        }
        finally { await window.ExitFromTrayAsync(); }
    }

    [AvaloniaFact]
    public async Task ManualCheckPressedDuringStatusProbeRunsWhenProbeFinishes()
    {
        using var fixture = new Fixture(managed: true);
        var status = new TaskCompletionSource<ManagedAgentResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = fixture.CreateWindow(new(), startServices: false, statusProbe: () => status.Task);
        try
        {
            window.Show();
            var poll = window.PollStatusAsync();
            await window.CheckTrayUpdatesAsync();
            Assert.Empty(fixture.Backend.Checks);
            status.SetResult(new() { Success = true });
            await poll.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(["demo", "second"], fixture.Backend.Checks.Select(check => check.ProjectId));
            Assert.Equal(0, fixture.Backend.Executions);
        }
        finally { await window.ExitFromTrayAsync(); }
    }

    [Fact]
    public async Task ContenderWaitsPastFiveSecondsForDisplayAcknowledgement()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "ui-preferences.json");
        using (var owner = Assert.IsType<LauncherGuiInstance>(LauncherGuiInstance.AcquireOrActivate(path, LauncherEdition.General)))
        {
            var contender = Task.Run(() => LauncherGuiInstance.AcquireOrActivate(path, LauncherEdition.General));
            await Task.Delay(TimeSpan.FromMilliseconds(5200));
            Assert.False(contender.IsCompleted);
            var display = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var invoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            owner.SetActivationHandler(token =>
            {
                invoked.TrySetResult();
                return display.Task.WaitAsync(token);
            });
            await invoked.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(contender.IsCompleted);
            display.SetResult(true);
            Assert.Null(await contender.WaitAsync(TimeSpan.FromSeconds(5)));
            using var developer = Assert.IsType<LauncherGuiInstance>(LauncherGuiInstance.AcquireOrActivate(path, LauncherEdition.Developer));
        }
        using var restarted = Assert.IsType<LauncherGuiInstance>(LauncherGuiInstance.AcquireOrActivate(path, LauncherEdition.General));
    }

    [Fact]
    public async Task ClosingOwnerDoesNotAcknowledgeAndContenderAcquiresItsLease()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "ui-preferences.json");
        Task<LauncherGuiInstance?> contender;
        using (var owner = Assert.IsType<LauncherGuiInstance>(LauncherGuiInstance.AcquireOrActivate(path, LauncherEdition.General)))
        {
            var invoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            owner.SetActivationHandler(async token =>
            {
                invoked.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
                return false;
            });
            contender = Task.Run(() => LauncherGuiInstance.AcquireOrActivate(path, LauncherEdition.General));
            await invoked.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(contender.IsCompleted);
        }
        using var replacement = Assert.IsType<LauncherGuiInstance>(await contender.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private static T Find<T>(Window window, string id) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(control => AutomationProperties.GetAutomationId(control) == id);

    private static object Field(MainWindow window, string name) => FieldOrNull(window, name)!;
    private static object? FieldOrNull(MainWindow window, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window);

    private sealed class TempDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("uedt-tray-");
        internal string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly TempDirectory _directory = new();
        private readonly LauncherConfig _config;
        private MainWindow? _window;
        private readonly LauncherUiPreferences _preferences;
        internal readonly ManualClock Clock = new();
        internal readonly Backend Backend = new();
        private string ConfigPath => Path.Combine(_directory.Path, "config.json");
        internal string PreferencesPath => Path.Combine(_directory.Path, "ui-preferences.json");
        internal MainWindow Window => _window ??= CreateWindow(_preferences, startServices: true);

        internal Fixture(bool managed = false, bool noticeSeen = true, bool keepInTray = true)
        {
            _preferences = new() { HasSeenTrayNotice = noticeSeen, KeepInTray = keepInTray };
            _config = new()
            {
                DeploymentMode = managed ? "managed-agent" : "portable", ProjectId = "demo",
                DistributionServerUrl = "https://fixture.invalid", Environment = "prod", Channel = "stable",
                VersionPolicy = "exact", RequestedVersion = "1.0.0",
                Projects =
                [
                    new() { ProjectId = "demo", DisplayName = "first" },
                    new() { ProjectId = "hidden", DisplayName = "hidden", VisibleToProfiles = ["general"] }
                ]
            };
            File.WriteAllText(ConfigPath, "{}");
        }

        internal MainWindow CreateWindow(LauncherUiPreferences preferences, bool startServices,
            TimeSpan? queryTimeout = null, bool promoteWaiting = false,
            Func<Task<ManagedAgentResponse>>? statusProbe = null, LauncherEdition edition = LauncherEdition.Developer,
            TimeProvider? clock = null)
        {
            var catalog = new CatalogSnapshot
            {
                SelectionPolicy = CatalogRecommendation.ExplicitPolicy,
                Projects = new[] { "demo", "second", "waiting", "hidden", "other-track" }.Select(id =>
                    new CatalogProjectOption { ProjectId = id, DisplayName = id }).ToList(),
                Releases = [Release("demo"), Release("second"), Release("waiting", latest: promoteWaiting), Release("hidden"), Release("other-track", environment: "dev")]
            };
            var model = new LauncherDashboardViewModel(edition) { Config = _config };
            var window = new MainWindow(new(ConfigPath, LauncherConfigSource.Explicit, true), model, preferences,
                startServices, Backend, catalogLoader: (_, _, _) => Task.FromResult(new CatalogSnapshot()),
                runtimeConfigLoader: _ => Task.FromResult(new LauncherConfig { LogDir = Path.Combine(_directory.Path, "logs") }),
                preferencesPath: PreferencesPath, agentStatusProbe: statusProbe);
            window.EnableTray((_, _, _) => Task.FromResult(catalog), clock ?? Clock, queryTimeout);
            return window;
        }

        private static CatalogReleaseOption Release(string project, bool latest = true, string environment = "prod") => new()
        {
            ProjectId = project, Environment = environment, Channel = "stable", Version = "2.0.0",
            Platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64", IsLatest = latest
        };

        public void Dispose()
        {
            _window?.ExitFromTrayAsync().GetAwaiter().GetResult();
            _directory.Dispose();
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(_timestamp);
        internal void Advance(TimeSpan time) => _timestamp += time.Ticks;
    }

    [Fact]
    public void NamedActivationMatchesTheSettingsWithoutChangingTheLegacyEndpoint()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var temp = new TempDirectory();
        var preferences = Path.Combine(temp.Path, "preferences.json");
        var config = Path.Combine(temp.Path, "설정.json");
        using var owner = LauncherGuiInstance.TryReserve(preferences, LauncherEdition.General, configPath: config);
        Assert.NotNull(owner);
        var activations = 0;
        owner.SetActivationHandler(_ => { Interlocked.Increment(ref activations); return Task.FromResult(true); });
        Assert.True(LauncherGuiInstance.ActivateExisting(preferences, LauncherEdition.General, config));
        Assert.False(LauncherGuiInstance.ActivateExisting(preferences, LauncherEdition.General,
            Path.Combine(temp.Path, "other.json"), TimeSpan.FromMilliseconds(250)));
        Assert.True(LauncherGuiInstance.ActivateExisting(preferences, LauncherEdition.General));
        Assert.Equal(2, activations);
    }

    private sealed class Backend : ILauncherUiBackend
    {
        internal readonly List<LauncherUiOperationContext> Checks = [];
        internal Func<LauncherUiOperationContext, CancellationToken, Task>? BeforeCheck;
        internal Func<LauncherUiOperationContext, Action<LauncherProgress>, CancellationToken, Task>? ReportCheckProgress;
        internal int Executions;

        public async Task<LauncherUiOperationResult> CheckAsync(LauncherUiOperationContext context, LauncherConfig config,
            Action<LauncherProgress> progress, CancellationToken token = default)
        {
            Checks.Add(context);
            if (BeforeCheck is { } before) await before(context, token);
            if (ReportCheckProgress is { } report) await report(context, progress, token);
            var selection = context.Selection;
            config.SelectedRelease = selection;
            var version = selection?.Version ?? context.RequestedVersion;
            var previous = context.ProjectId == "demo" && selection is not null
                ? new PreviousInstallation(selection with { Version = "1.0.0" }, "") : null;
            var installedVersion = previous is not null ? null : context.ProjectId == "demo" ? "1.0.0" : version;
            return new(config, selection,
                new(previous is null, installedVersion, version, previous is not null || installedVersion != version, 0, 0, false, previous), null);
        }

        public Task<LauncherUiOperationResult> ExecuteAsync(LauncherUiOperationContext context, LauncherConfig config,
            bool repair, bool launch, Action<LauncherProgress> progress, FileLogger? logger, CancellationToken token = default)
        {
            Executions++;
            throw new InvalidOperationException("Tray polling attempted a mutation.");
        }
    }
}
