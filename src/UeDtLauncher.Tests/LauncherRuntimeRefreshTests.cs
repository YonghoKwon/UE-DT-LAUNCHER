using System.Reflection;
using Avalonia.Headless.XUnit;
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

    private static async Task AssertRefreshAsync(bool managed, int? supervisorDelay, int appExitCode,
        RuntimeState endingState = RuntimeState.Quiescent, bool reconcileFromSideRead = false, bool standaloneCatalog = false)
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
            model, new() { KeepInTray = false }, false, backend);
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
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task OlderRunningReleaseRechecksTheRecommendationWhenItStops()
    {
        using var fixture = new TempDirectory();
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var recommended = new ReleaseSelection("demo", "prod", "stable", platform, "1.0.0");
        var previous = recommended with { Version = "2.0.0" };
        LauncherConfig Config() => new()
        {
            ProjectId = "demo", TargetPlatform = platform, DistributionServerUrl = "https://fixture.invalid",
            InstallDir = Path.Combine(fixture.Path, "app"), StateRootDir = Path.Combine(fixture.Path, "state"),
            Projects = [new() { ProjectId = "demo", DisplayName = "Test project" }]
        };
        var model = new LauncherDashboardViewModel
        {
            Config = Config(),
            Catalog = new() { Releases = [new() { ProjectId = "demo", Environment = "prod", Channel = "stable",
                Platform = platform, Version = "1.0.0", IsLatest = true }] }
        };
        var backend = new Backend
        {
            Installed = new(true, "1.0.0", "1.0.0", false, 0, 0, false)
                { RecommendationHistory = new(previous) }
        };
        var window = new MainWindow(new(Path.Combine(fixture.Path, "launcher.json"), LauncherConfigSource.Explicit, true),
            model, new() { KeepInTray = false }, false, backend, runtimeConfigLoader: _ => Task.FromResult(Config()));
        try
        {
            await (Task)typeof(MainWindow).GetMethod("RefreshInstallStatusAsync", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [true])!;
            Assert.Equal(GeneralLauncherState.RuntimeBlocked, model.GeneralState);
            backend.Observation = new(RuntimeState.Quiescent, "stopped", "Older release stopped");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (model.GeneralState != GeneralLauncherState.Ready && !timeout.IsCancellationRequested)
                await Task.Delay(20);
            Assert.Equal(GeneralLauncherState.Ready, model.GeneralState);
            Assert.Equal(2, backend.InstallChecks);
            Assert.Equal(3, backend.RuntimeSelections.Count);
            Assert.All(backend.RuntimeSelections, selection => Assert.Equal(previous, selection));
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
        internal int InstallChecks;
        internal ManagedProjectStatus? Installed;
        internal readonly List<ReleaseSelection?> RuntimeSelections = [];

        public Task<RuntimeObservation?> ReadAuthorizedRuntimeAsync(LauncherUiOperationContext context,
            LauncherConfig config, CancellationToken token = default)
        {
            RuntimeReads++;
            RuntimeSelections.Add(context.Selection);
            return Task.FromResult<RuntimeObservation?>(Observation);
        }

        public Task<LauncherUiOperationResult> CheckAsync(LauncherUiOperationContext context, LauncherConfig config,
            Action<LauncherProgress> progress, CancellationToken token = default)
        {
            var status = Installed ?? throw new InvalidOperationException("A runtime refresh must not run a full install check.");
            InstallChecks++;
            config.SelectedRelease = context.Selection;
            return Task.FromResult(new LauncherUiOperationResult(config, context.Selection, status,
                new(RuntimeState.Quiescent, "stopped", "Recommended release is stopped")));
        }

        public Task<LauncherUiOperationResult> ExecuteAsync(LauncherUiOperationContext context, LauncherConfig config,
            bool repair, bool launch, Action<LauncherProgress> progress, FileLogger? logger, CancellationToken token = default) =>
            throw new InvalidOperationException("A runtime refresh must not mutate an installation.");
    }
}
