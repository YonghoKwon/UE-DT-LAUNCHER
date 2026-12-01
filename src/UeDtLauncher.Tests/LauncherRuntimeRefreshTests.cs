using System.Reflection;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class LauncherRuntimeRefreshTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RunningStatusReturnsToReadyWithoutAUserRefresh(bool managed) =>
        AssertRefreshAsync(managed, null, 0);

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RecreatedWindowUsesTheRuntimeStateReconciledInTheTray(bool managed) =>
        AssertRefreshAsync(managed, 150, 0, releasePresentation: true);

    [AvaloniaTheory]
    [InlineData(false, 1500, 0)]
    [InlineData(true, 21000, 0)]
    [InlineData(false, 120, 9)]
    [InlineData(true, 0, 0)]
    public Task SupervisorExitRefreshesAfterShortLongAbnormalOrImmediateExit(bool managed, int delay, int appExitCode) =>
        AssertRefreshAsync(managed, delay, appExitCode);

    [AvaloniaFact]
    public Task SupervisorExitWithoutAnAuthoritativeStoppedStateKeepsActionsBlocked() =>
        AssertRefreshAsync(false, 0, 9, RuntimeState.Unknown);

    [AvaloniaFact]
    public Task ATrayObservationOfExitCannotLeaveTheForegroundRunning() =>
        AssertRefreshAsync(false, 100, 0, reconcileFromSideRead: true);

    [AvaloniaFact]
    public Task AStandaloneCatalogRefreshesTheExactInstalledTarget() =>
        AssertRefreshAsync(false, null, 0, standaloneCatalog: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrackedAgentRuntimeRejectsUnboundOrMismatchedSelection(bool differentVersion)
    {
        var target = new ReleaseSelection("demo", "prod", "stable", "windows-x64", "1.0.0");
        var context = new LauncherUiOperationContext(true, "demo", "prod", "stable", target.Platform, "exact",
            target.Version, target);
        var config = new LauncherConfig
        {
            DeploymentMode = "managed-agent", ProjectId = target.ProjectId, TargetPlatform = target.Platform,
            SelectedRelease = differentVersion ? target with { Version = "2.0.0" } : null
        };
        // The guard must fail before IPC is attempted, even when the request has been cancelled.
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            LauncherUiOperations.ReadTrackedRuntimeAsync(context, config, new CancellationToken(canceled: true)));
    }

    private static async Task AssertRefreshAsync(bool managed, int? supervisorDelay, int appExitCode,
        RuntimeState endingState = RuntimeState.Quiescent, bool reconcileFromSideRead = false, bool standaloneCatalog = false,
        bool releasePresentation = false)
    {
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var release = new ReleaseSelection("demo", "prod", "stable", platform, "1.0.0");
        var config = new LauncherConfig
        {
            ProjectId = release.ProjectId, TargetPlatform = platform,
            DistributionServerUrl = standaloneCatalog ? null : "https://fixture.invalid",
            CatalogUrl = standaloneCatalog ? "https://fixture.invalid/catalog.json" : null,
            DeploymentMode = managed ? "managed-agent" : "portable"
        };
        config.Projects.Add(new() { ProjectId = release.ProjectId, DisplayName = "Test project" });
        var model = new LauncherDashboardViewModel
        {
            Config = config,
            Catalog = new() { Releases = [new() { ProjectId = release.ProjectId, Environment = release.Environment,
                Channel = release.Channel, Platform = platform, Version = release.Version, IsLatest = true }] }
        };
        var backend = new Backend();
        var window = new MainWindow(new("runtime-refresh.json", LauncherConfigSource.Explicit, true),
            model, new() { KeepInTray = releasePresentation, HasSeenTrayNotice = true }, false, backend);
        Avalonia.Controls.Window? recreated = null;
        if (releasePresentation)
        {
            window.EnableTray((_, _, _) => Task.FromResult(model.Catalog));
            window.EnablePresentationRelease(view => recreated = view, () => { });
            window.Show();
        }
        try
        {
            var selection = standaloneCatalog ? null : release;
            var context = new LauncherUiOperationContext(managed, "demo", "prod", "stable", platform, "latest", null, selection);
            var bound = new LauncherConfig
            {
                DeploymentMode = config.DeploymentMode, ProjectId = release.ProjectId,
                TargetPlatform = platform, SelectedRelease = selection
            };
            var done = supervisorDelay is null ? null : new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var afterExit = new RuntimeObservation(endingState, "after-exit", "Test supervisor ended");
            if (supervisorDelay == 0)
            {
                backend.Observation = afterExit;
                done!.SetResult(appExitCode);
            }
            typeof(MainWindow).GetMethod("SetTrayStatus", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [new LauncherTrayStatus([new("Test project", "최신 상태")
                { Target = context with { VersionPolicy = "exact", RequestedVersion = release.Version } }])]);
            var observed = new LauncherUiOperationResult(bound, selection,
                new(true, release.Version, release.Version, false, 0, 0, false),
                new(RuntimeState.Running, "running", "Test application running"),
                SupervisorExited: done?.Task);
            typeof(MainWindow).GetMethod("ApplyUiResult", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [context, observed]);
            Assert.Equal(GeneralLauncherState.RuntimeBlocked, model.GeneralState);
            Assert.Equal("실행 중", Assert.Single(window.TrayStatus.Projects).Status);
            if (releasePresentation)
            {
                window.Close();
                Assert.Null(window.Content);
            }
            if (supervisorDelay is > 0)
            {
                await Task.Delay(supervisorDelay.Value);
                Assert.Equal(0, backend.RuntimeReads);
                Assert.Equal(PrimaryActionKind.Disabled, model.PrimaryAction);
                backend.Observation = afterExit;
                if (reconcileFromSideRead)
                    typeof(MainWindow).GetMethod("TrackRuntime", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(window, [context, observed with { Runtime = afterExit, SupervisorExited = null }, false]);
                else done!.SetResult(appExitCode);
            }
            else if (supervisorDelay is null) backend.Observation = afterExit;

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var expectedLabel = endingState == RuntimeState.Quiescent ? "최신 상태" : "실행 상태 확인 필요";
            while ((model.InstallState != expectedLabel || Assert.Single(window.TrayStatus.Projects).Status != expectedLabel)
                && !timeout.IsCancellationRequested)
                await Task.Delay(20);

            Assert.Equal(endingState == RuntimeState.Quiescent ? GeneralLauncherState.Ready : GeneralLauncherState.RuntimeBlocked,
                model.GeneralState);
            Assert.Equal(endingState == RuntimeState.Quiescent ? PrimaryActionKind.Launch : PrimaryActionKind.Disabled,
                model.PrimaryAction);
            Assert.Equal(expectedLabel, Assert.Single(window.TrayStatus.Projects).Status);
            Assert.Equal(1, backend.RuntimeReads);
            if (releasePresentation)
            {
                Assert.True(window.OpenFromTray());
                Assert.NotNull(recreated);
                Assert.NotSame(window, recreated);
                Assert.True(recreated.IsVisible);
            }
        }
        finally
        {
            if (releasePresentation) await window.ExitFromTrayAsync();
            else window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(RuntimeState.Running, RuntimeState.Quiescent, false, false, false, false)]
    [InlineData(RuntimeState.Running, RuntimeState.Unknown, false, false, false, false)]
    [InlineData(RuntimeState.Unknown, RuntimeState.Unknown, false, false, false, false)]
    [InlineData(RuntimeState.Running, RuntimeState.Running, true, false, false, false)]
    [InlineData(RuntimeState.Running, RuntimeState.Running, true, true, false, false)]
    [InlineData(RuntimeState.Running, RuntimeState.Unknown, false, false, true, false)]
    [InlineData(RuntimeState.Running, RuntimeState.Running, true, true, true, false)]
    [InlineData(RuntimeState.Running, RuntimeState.Quiescent, false, false, false, true)]
    [InlineData(RuntimeState.Running, RuntimeState.Quiescent, false, true, true, true)]
    [InlineData(RuntimeState.Unknown, RuntimeState.Quiescent, false, true, false, true)]
    public async Task RecommendationStaysBlockedUntilBothReleasesAreQuiescent(RuntimeState initialPrior,
        RuntimeState finalPrior, bool recommendedRunsFirst, bool managed, bool projectCard, bool trayChecksFirst)
    {
        using var fixture = new TempDirectory();
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var recommended = new ReleaseSelection("demo", "prod", "stable", platform, "1.0.0");
        var previous = recommended with { Version = "2.0.0" };
        LauncherConfig Config() => new()
        {
            ProjectId = "demo", TargetPlatform = platform, DistributionServerUrl = "https://fixture.invalid",
            DeploymentMode = managed ? "managed-agent" : "portable",
            InstallDir = Path.Combine(fixture.Path, "app"), StateRootDir = Path.Combine(fixture.Path, "state"),
            Projects = [new() { ProjectId = "demo", DisplayName = "Test project" }]
        };
        var displayConfig = Config();
        if (projectCard)
        {
            displayConfig.Projects.Insert(0, new() { ProjectId = "other", DisplayName = "Other project" });
            displayConfig.ProjectId = "other";
        }
        var model = new LauncherDashboardViewModel
        {
            Config = displayConfig,
            Catalog = new() { Projects = [new() { ProjectId = "demo", DisplayName = "Test project" }],
                Releases = [new() { ProjectId = "demo", Environment = "prod", Channel = "stable",
                    Platform = platform, Version = "1.0.0", IsLatest = true }] }
        };
        var backend = new Backend
        {
            Installed = new(true, "1.0.0", "1.0.0", false, 0, 0, false)
                { RecommendationHistory = new(previous) },
            Recommendation = recommended,
            RecommendedRuntime = new(recommendedRunsFirst ? RuntimeState.Running : RuntimeState.Quiescent, "recommended", ""),
            Observation = new(initialPrior, "previous", ""),
            FailBeforeBinding = managed && trayChecksFirst && initialPrior == RuntimeState.Unknown
        };
        var window = new MainWindow(new(Path.Combine(fixture.Path, "launcher.json"), LauncherConfigSource.Explicit, true),
            model, new() { KeepInTray = false }, false, backend, runtimeConfigLoader: _ => Task.FromResult(Config()));
        var clock = new ControlledTimerClock();
        window.RuntimeReadClock = clock;
        const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
        var cardStatuses = (System.Collections.IDictionary)typeof(MainWindow).GetField("_projectCardStatuses", fields)!.GetValue(window)!;
        string? ReadInstallState()
        {
            if (!projectCard) return model.InstallState;
            var card = cardStatuses["demo"];
            return (string?)card?.GetType().GetProperty("Label")!.GetValue(card);
        }
        try
        {
            var target = new LauncherUiOperationContext(managed, "demo", "prod", "stable", platform, "exact",
                recommended.Version, recommended);
            if (trayChecksFirst)
                window.EnableTray((_, _, _) => Task.FromResult(model.Catalog));
            else
                typeof(MainWindow).GetMethod("SetTrayStatus", fields)!
                    .Invoke(window, [new LauncherTrayStatus([new("Test project", "권장 버전 변경") { Target = target }])]);
            if (projectCard)
                typeof(MainWindow).GetField("_hasAuthorizedCatalog", fields)!.SetValue(window, true);
            var check = projectCard ? "RefreshProjectCardsAsync" : "RefreshInstallStatusAsync";
            await (Task)typeof(MainWindow).GetMethod(check, fields)!.Invoke(window, [!projectCard])!;
            Assert.Equal(LauncherDashboardViewModel.RuntimeLabel(recommendedRunsFirst ? RuntimeState.Running : initialPrior),
                ReadInstallState());
            backend.Observation = new(finalPrior, "previous", "");
            backend.RecommendedRuntime = new(RuntimeState.Quiescent, "stopped", "");
            if (trayChecksFirst)
            {
                Assert.Equal(previous, Assert.Single(backend.RuntimeSelections));
                await window.CheckTrayUpdatesAsync();
                Assert.Equal(new[] { previous, previous }, backend.RuntimeSelections);
                Assert.Single(window.TrayStatus.Projects);
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var expected = finalPrior == RuntimeState.Quiescent ? "최신 상태" : LauncherDashboardViewModel.RuntimeLabel(finalPrior);
            while (!backend.RuntimeSelections.Contains(previous) || ReadInstallState() != expected)
                await TickAsync();
            Assert.Contains(previous, backend.RuntimeSelections);
            if (trayChecksFirst)
                Assert.Contains((previous, previous), backend.TrackedBindings);
            Assert.Equal(expected, ReadInstallState());
            if (!projectCard)
                Assert.Equal(finalPrior == RuntimeState.Quiescent ? PrimaryActionKind.Launch : PrimaryActionKind.Disabled,
                    model.PrimaryAction);
            Assert.Equal(finalPrior == RuntimeState.Quiescent ? "권장 버전 변경" : expected,
                Assert.Single(window.TrayStatus.Projects).Status);
            if (recommendedRunsFirst)
            {
                Assert.Contains(recommended, backend.RuntimeSelections);
                backend.Observation = new(RuntimeState.Quiescent, "stopped", "");
                while (ReadInstallState() != "최신 상태")
                    await TickAsync();
                Assert.Equal("최신 상태", ReadInstallState());
            }

            async Task TickAsync()
            {
                await clock.FireNextAsync(TimeSpan.FromSeconds(1), timeout.Token);
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, timeout.Token);
            }
        }
        finally { window.Close(); }
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("uedt-runtime-refresh-");
        internal string Path => directory.FullName;
        public void Dispose() => directory.Delete(recursive: true);
    }

    private sealed class Backend : ILauncherUiBackend
    {
        internal RuntimeObservation Observation = new(RuntimeState.Running, "running", "Running");
        internal int RuntimeReads;
        internal ManagedProjectStatus? Installed;
        internal ReleaseSelection? Recommendation;
        internal bool FailBeforeBinding;
        internal RuntimeObservation RecommendedRuntime = new(RuntimeState.Quiescent, "stopped", "Recommended release is stopped");
        internal readonly List<ReleaseSelection?> RuntimeSelections = [];
        internal readonly List<(ReleaseSelection? Target, ReleaseSelection? Bound)> TrackedBindings = [];

        public Task<RuntimeObservation?> ReadAuthorizedRuntimeAsync(LauncherUiOperationContext context,
            LauncherConfig config, CancellationToken token = default, Action<LauncherProgress>? progress = null)
        {
            RuntimeReads++;
            RuntimeSelections.Add(context.Selection);
            if (FailBeforeBinding)
            {
                FailBeforeBinding = false;
                throw new IOException("The first Agent catalog read failed before binding.");
            }
            config.SelectedRelease = context.Selection;
            return Task.FromResult<RuntimeObservation?>(Recommendation is not null && context.Selection == Recommendation
                ? RecommendedRuntime : Observation);
        }

        public Task<RuntimeObservation?> ReadTrackedRuntimeAsync(LauncherUiOperationContext context,
            LauncherConfig config, CancellationToken token = default)
        {
            TrackedBindings.Add((context.Selection, config.SelectedRelease));
            Assert.Equal(context.Selection, config.SelectedRelease);
            return ReadAuthorizedRuntimeAsync(context, config, token);
        }

        public Task<LauncherUiOperationResult> CheckAsync(LauncherUiOperationContext context, LauncherConfig config,
            Action<LauncherProgress> progress, CancellationToken token = default)
        {
            var status = Installed ?? throw new InvalidOperationException("A runtime refresh must not run a full install check.");
            config.SelectedRelease = context.Selection;
            return Task.FromResult(new LauncherUiOperationResult(config, context.Selection, status,
                RecommendedRuntime));
        }

        public Task<LauncherUiOperationResult> ExecuteAsync(LauncherUiOperationContext context, LauncherConfig config,
            bool repair, bool launch, Action<LauncherProgress> progress, FileLogger? logger, CancellationToken token = default) =>
            throw new InvalidOperationException("A runtime refresh must not mutate an installation.");
    }
}
