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

    private static async Task AssertRefreshAsync(bool managed, int? supervisorDelay, int appExitCode,
        RuntimeState endingState = RuntimeState.Quiescent)
    {
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var release = new ReleaseSelection("demo", "prod", "stable", platform, "1.0.0");
        var config = new LauncherConfig
        {
            ProjectId = release.ProjectId, TargetPlatform = platform, DistributionServerUrl = "https://fixture.invalid",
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
            var context = new LauncherUiOperationContext(managed, "demo", "prod", "stable", platform, "latest", null, release);
            var bound = new LauncherConfig
            {
                DeploymentMode = config.DeploymentMode, ProjectId = release.ProjectId,
                TargetPlatform = platform, SelectedRelease = release
            };
            var done = supervisorDelay is null ? null : new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var afterExit = new RuntimeObservation(endingState, "after-exit", "Test supervisor ended");
            if (supervisorDelay == 0)
            {
                backend.Observation = afterExit;
                done!.SetResult(appExitCode);
            }
            typeof(MainWindow).GetMethod("SetTrayStatus", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [new LauncherTrayStatus([new("Test project", "최신 상태") { Target = context }])]);
            var observed = new LauncherUiOperationResult(bound, release,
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
                done!.SetResult(appExitCode);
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

    private sealed class Backend : ILauncherUiBackend
    {
        internal RuntimeObservation Observation = new(RuntimeState.Running, "running", "Running");
        internal int RuntimeReads;

        public Task<RuntimeObservation?> ReadAuthorizedRuntimeAsync(LauncherUiOperationContext context,
            LauncherConfig config, CancellationToken token = default)
        {
            RuntimeReads++;
            return Task.FromResult<RuntimeObservation?>(Observation);
        }

        public Task<LauncherUiOperationResult> CheckAsync(LauncherUiOperationContext context, LauncherConfig config,
            Action<LauncherProgress> progress, CancellationToken token = default) =>
            throw new InvalidOperationException("A runtime refresh must not run a full install check.");

        public Task<LauncherUiOperationResult> ExecuteAsync(LauncherUiOperationContext context, LauncherConfig config,
            bool repair, bool launch, Action<LauncherProgress> progress, FileLogger? logger, CancellationToken token = default) =>
            throw new InvalidOperationException("A runtime refresh must not mutate an installation.");
    }
}
