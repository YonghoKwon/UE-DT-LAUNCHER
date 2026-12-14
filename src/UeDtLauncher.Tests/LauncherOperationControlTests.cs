using System.Reflection;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public class LauncherOperationControlTests
{
    public static IEnumerable<object[]> Cases => from managed in new[]{false,true}
        from developer in new[]{false,true} from outcome in new[]{"success","cancel","early-cancel","failure","committed"}
        select new object[]{managed,developer,outcome};

    [AvaloniaTheory][MemberData(nameof(Cases))]
    public async Task ControlsFollowActualBackendLifetimeAndDiscardLateProgress(bool managed,bool developer,string outcome)
    {
        using var fixture=new Fixture(managed,developer);
        var window=fixture.Window;window.Show();
        try
        {
            var operation=Invoke(window,"RunAsync",true,false,null);
            await fixture.Backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotNull(Button(window,"cancel-operation"));
            Assert.True(fixture.Model.Running);
            if(outcome is "cancel" or "early-cancel")
            {
                Button(window,"cancel-operation")!.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
                Assert.True(fixture.Backend.Token.IsCancellationRequested);
                Assert.False(operation.IsCompleted);
                Assert.False(Button(window,"cancel-operation")!.IsEnabled);
                Assert.Contains("중단 요청 중",Presentation(window).Title);
                fixture.Backend.Terminal.SetException(new LauncherUiCancelledException(fixture.Record(outcome=="cancel")));
            }
            else if(outcome=="failure")fixture.Backend.Terminal.SetException(new IOException("synthetic failure"));
            else fixture.Backend.Terminal.SetResult(fixture.Result(outcome=="committed"?LauncherUiCompletion.CommittedLaunchSkipped:LauncherUiCompletion.Completed));
            await operation;
            Dispatcher.UIThread.RunJobs();
            Assert.False(fixture.Model.Running);
            Assert.Null(Button(window,"cancel-operation"));
            Assert.Equal(outcome=="cancel",Button(window,"resume-operation") is not null);
            if(outcome=="early-cancel")Assert.DoesNotContain("이어받",Presentation(window).Title);
            if(outcome=="committed")Assert.Contains("실행은 생략",Presentation(window).Title);
            var completed=Presentation(window).Title;
            await Task.Run(()=>fixture.Backend.Progress!(new("DownloadProgress","late bytes",12)));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(completed,Presentation(window).Title);
            if(outcome=="cancel")
            {
                fixture.Backend.Terminal=new(TaskCreationOptions.RunContinuationsAsynchronously);
                fixture.Backend.Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
                var oldProgress=fixture.Backend.Progress!;
                var resumed=Invoke(window,"ResumeUiOperationAsync");
                await fixture.Backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var title=Presentation(window).Title;
                await Task.Run(()=>oldProgress(new("Download","old operation",5)));
                Dispatcher.UIThread.RunJobs();Assert.Equal(title,Presentation(window).Title);
                Assert.False(fixture.Backend.Launch);
                fixture.Backend.Terminal.SetResult(fixture.Result());await resumed;
                Assert.Null(Button(window,"resume-operation"));Assert.Null(Button(window,"cancel-operation"));
                Assert.Contains("재개 및 검증 완료",Presentation(window).Title);
            }
        }
        finally{foreach(var dialog in (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.ToArray()??[])if(dialog!=window)dialog.Close();window.Close();}
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CloseToTrayPreservesDownloadAndPendingCancellation(bool managed, bool releasePresentation)
    {
        using var fixture = new Fixture(managed, false, tray: true);
        var window = fixture.Window;
        Window? presentation = window;
        if (releasePresentation) window.EnablePresentationRelease(view => presentation = view, () => { });
        window.Show();
        try
        {
            var operation = Invoke(window, "RunAsync", true, false, null);
            await fixture.Backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            fixture.Backend.Progress!(new("Download", "synthetic transfer", 10));
            Dispatcher.UIThread.RunJobs();
            window.Close();
            Assert.False(window.IsVisible);
            Assert.True(fixture.Model.Running);
            Assert.False(fixture.Backend.Token.IsCancellationRequested);
            Assert.False(operation.IsCompleted);
            var titleBeforeHiddenProgress = Presentation(window).Title;
            fixture.Backend.Progress!(new("Manifest", "synthetic manifest", 20));
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(titleBeforeHiddenProgress, Presentation(window).Title);
            window.OpenFromTray();
            Button(presentation!, "cancel-operation")!.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            presentation!.Close();
            Assert.False(presentation?.IsVisible ?? false);
            Assert.True(fixture.Model.Running);
            Assert.True(fixture.Backend.Token.IsCancellationRequested);
            Assert.False(operation.IsCompleted);
            window.OpenFromTray();
            Assert.False(Button(presentation!, "cancel-operation")!.IsEnabled);
            Assert.Contains("중단 요청 중", Presentation(window).Title);
            fixture.Backend.Terminal.SetException(new LauncherUiCancelledException(fixture.Record(true)));
            await operation;
            Assert.False(fixture.Model.Running);
            Assert.NotNull(Button(presentation!, "resume-operation"));
        }
        finally { await window.ExitFromTrayAsync(); }
    }

    [AvaloniaTheory]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public async Task TrayShowsMeasuredBytesAndOneTerminalResultAfterHiding(bool managed, bool completed, bool shellFailure)
    {
        using var fixture = new Fixture(managed, false, tray: true, useInMemoryRuntimeConfig: true);
        var window = fixture.Window;
        using var icon = new TrayIcon();
        var notifications = new List<(string Project, bool Completed)>();
        var failures = new List<string>();
        using var tray = new LauncherTray(Avalonia.Application.Current!, window, icon,
            notify: (project, succeeded, _) => WindowsTrayNotification.RunGuarded(() =>
            {
                notifications.Add((project, succeeded));
                if (shellFailure) throw new UnauthorizedAccessException("shell-fixture-private-reason");
            }, failures.Add));
        window.Show();
        var updates = new List<string?>();
        window.TrayWorkChanged += () => updates.Add(window.TrayWorkLabel);
        var operation = Invoke(window, "RunAsync", false, false, null);
        try
        {
            var started = fixture.Backend.Started.Task;
            Assert.Same(started, await Task.WhenAny(started, operation).WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal("synthetic · 설치 중", window.TrayWorkLabel);
            window.Close();
            var progress = fixture.Backend.Progress!;
            progress(new("DownloadProgress", "received", 90) { BytesDownloaded = 42, TotalBytes = 100 });
            var row = Assert.Single(icon.Menu!.Items.OfType<NativeMenuItem>(), item => item.Header == "synthetic · 다운로드 42%");
            Assert.Equal($"런처 {MainWindow.LauncherDisplayVersion}", Assert.IsType<NativeMenuItem>(icon.Menu.Items[0]).Header);
            Assert.Equal("런처 열기", Assert.IsType<NativeMenuItem>(icon.Menu.Items[1]).Header);
            Assert.Same(row, icon.Menu.Items[2]);
            Assert.True(row.IsVisible);
            Assert.False(row.IsEnabled);
            progress(new("DownloadProgress", "same percentage") { BytesDownloaded = 42, TotalBytes = 100 });
            Assert.Equal(1, updates.Count(label => label == "synthetic · 다운로드 42%"));
            Assert.True(window.OpenFromTray());
            Assert.Equal("synthetic · 다운로드 42%", row.Header);
            window.Close();
            progress(new("RateLimitWait", "backoff"));
            Assert.Equal("synthetic · 서버 요청 한도 대기 중", row.Header);
            progress(new("RateLimitWait", "backoff", RetryAfterSeconds: 15));
            Assert.Equal("synthetic · 서버 대기 (429) · 약 15초", row.Header);
            progress(new("DownloadProgress", "denominator unavailable", 72) { BytesDownloaded = 73 });
            Assert.Equal("synthetic · 다운로드 중", row.Header);
            progress(new("DownloadProgress", "verification") { BytesDownloaded = 100, TotalBytes = 100 });
            Assert.Equal("synthetic · 파일 검증 중", row.Header);
            progress(new("Retry", "failed verification"));
            Assert.Equal("synthetic · 다운로드 재시도 중", row.Header);
            progress(new("DownloadProgress", "retransmitting") { BytesDownloaded = 100, TotalBytes = 100, CurrentBytesDownloaded = 31 });
            Assert.Equal("synthetic · 다운로드 31%", row.Header);
            progress(new("Apply", "applying"));
            Assert.Equal("synthetic · 설치 마무리 중", row.Header);

            if (completed) fixture.Backend.Terminal.SetResult(fixture.Result(LauncherUiCompletion.CommittedRefreshRequired));
            else fixture.Backend.Terminal.SetException(new AgentOperationException("authentication-failed", "fixture", "fixture rejection"));
            await operation;
            var terminal = completed ? "synthetic · 설치 완료" : "synthetic · 설치 실패";
            Assert.Equal(terminal, row.Header);
            await Task.Run(() => progress(new("DownloadProgress", "late") { BytesDownloaded = 9, TotalBytes = 100 }));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(terminal, row.Header);
            Assert.Equal(1, updates.Count(label => label == terminal));
            Assert.Equal(("synthetic", completed), Assert.Single(notifications));
            if (shellFailure)
            {
                var error = Assert.Single(failures);
                Assert.Contains(nameof(UnauthorizedAccessException), error);
                Assert.DoesNotContain("shell-fixture-private-reason", error);
            }
            else Assert.Empty(failures);
        }
        finally
        {
            fixture.Backend.Terminal.TrySetResult(fixture.Result());
            await operation;
            await window.ExitFromTrayAsync();
        }
    }

    [AvaloniaTheory]
    [InlineData(false, "cancel")]
    [InlineData(true, "cancel")]
    [InlineData(false, "apply")]
    [InlineData(true, "apply-race")]
    [InlineData(false, "commit-after-cancel")]
    [InlineData(true, "before-send")]
    [InlineData(true, "unknown")]
    public async Task CompleteExitUsesDefaultAndWaitsForTheCapturedOperation(bool managed, string outcome)
    {
        using var fixture = new Fixture(managed, false, tray: true);
        var window = fixture.Window;
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        var operation = Invoke(window, "RunAsync", false, false, null);
        try
        {
            await fixture.Backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            window.Close();
            var stay = window.ExitFromTrayAsync();
            Dispatcher.UIThread.RunJobs();
            var confirmation = FindDialog(window, "완전 종료 확인");
            var keep = Assert.IsType<Button>(Button(confirmation, "dialog-cancel"));
            Assert.Equal("계속 설치", AutomationProperties.GetName(keep));
            Assert.Same(keep, confirmation.FocusManager!.GetFocusedElement());
            await window.ExitFromTrayAsync();
            confirmation.KeyPressQwerty(Avalonia.Input.PhysicalKey.Escape, Avalonia.Input.RawInputModifiers.None);
            await stay.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(fixture.Backend.Token.IsCancellationRequested);
            Assert.False(closed);
            Assert.False(window.IsVisible);

            if (outcome == "apply") fixture.Backend.Progress!(new("Apply", "fixture apply"));
            var exit = window.ExitFromTrayAsync();
            Dispatcher.UIThread.RunJobs();
            confirmation = FindDialog(window, "완전 종료 확인");
            var confirm = Assert.IsType<Button>(Button(confirmation, "dialog-confirm"));
            Assert.Equal(outcome == "apply" ? "작업이 끝나면 종료" : "설치 중단 후 종료", AutomationProperties.GetName(confirm));
            if (outcome == "apply-race")
                await Task.Run(() => fixture.Backend.Progress!(new("Apply", "fixture apply while confirming")));
            confirm.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(outcome is "cancel" or "before-send" or "unknown" or "commit-after-cancel", fixture.Backend.Token.IsCancellationRequested);
            Assert.False(exit.IsCompleted);
            Assert.False(closed);

            if (outcome == "cancel") fixture.Backend.Terminal.SetException(new LauncherUiCancelledException(fixture.Record(true)));
            else if (outcome == "before-send") fixture.Backend.Terminal.SetException(new OperationCanceledException(fixture.Backend.Token));
            else if (outcome == "unknown") fixture.Backend.Terminal.SetException(new LauncherUiManagedResultUnknownException(new AgentConnectionException(new IOException())));
            else fixture.Backend.Terminal.SetResult(fixture.Result(outcome == "commit-after-cancel"
                ? LauncherUiCompletion.CommittedLaunchSkipped : LauncherUiCompletion.CommittedRefreshRequired));
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();
            if (outcome == "unknown")
            {
                Assert.False(closed);
                Assert.False(exit.IsCompleted);
                var warning = FindDialog(window, "설치 결과 확인 필요");
                Assert.Equal(LauncherUiOperation.Check, Presentation(window).Retry?.Operation);
                Button(warning, "dialog-cancel")!.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            }
            await exit.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(outcome != "unknown", closed);
        }
        finally
        {
            fixture.Backend.Terminal.TrySetResult(fixture.Result());
            await operation;
            foreach (var dialog in Dialogs(window).ToArray()) dialog.Close();
            await window.ExitFromTrayAsync();
        }
    }

    [AvaloniaFact]
    public async Task TrayExitTimeoutShowsCleanupReasonWithoutClosingTheLauncher()
    {
        using var fixture = new Fixture(false, false, tray: true);
        var clock = new ControlledTimerClock();
        var window = fixture.Window;
        window.EnableTray((_, _, _) => throw new InvalidOperationException("Unexpected tray check"), clock);
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        var operation = Invoke(window, "RunAsync", false, false, null);
        try
        {
            await fixture.Backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            window.Close();
            var exit = window.ExitFromTrayAsync();
            Dispatcher.UIThread.RunJobs();
            var confirmation = FindDialog(window, "완전 종료 확인");
            Button(confirmation, "dialog-confirm")!.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(fixture.Backend.Token.IsCancellationRequested);
            Assert.Contains("준비 파일을 정리", window.TrayWorkLabel);

            using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await clock.FireNextAsync(TimeSpan.FromSeconds(30), watchdog.Token);
            Dispatcher.UIThread.RunJobs();
            var timeout = FindDialog(window, "종료 대기 시간 초과");
            Assert.Contains("30초 안에 설치 중단과 파일 정리가 끝나지 않았습니다", window.TrayWorkLabel);
            Button(timeout, "dialog-confirm")!.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            await exit.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(closed);
        }
        finally
        {
            foreach (var dialog in Dialogs(window).ToArray()) dialog.Close();
            fixture.Backend.Terminal.TrySetException(new OperationCanceledException(fixture.Backend.Token));
            await operation;
            await window.ExitFromTrayAsync();
        }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingWithoutTrayContinuationConfirmsBeforeCancelling(bool trayAvailable)
    {
        using var fixture = new Fixture(false, false, tray: trayAvailable, keepInTray: false);
        var window = fixture.Window;
        window.Show();
        var operation = Invoke(window, "RunAsync", false, false, null);
        try
        {
            await fixture.Backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            window.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsVisible);
            var confirmation = FindDialog(window, "완전 종료 확인");
            Button(confirmation, "dialog-confirm")!.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(fixture.Backend.Token.IsCancellationRequested);
            Assert.True(window.IsVisible);
            fixture.Backend.Terminal.SetException(new LauncherUiCancelledException(fixture.Record(true)));
            await operation.WaitAsync(TimeSpan.FromSeconds(5));
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.IsVisible);
        }
        finally
        {
            fixture.Backend.Terminal.TrySetResult(fixture.Result());
            await operation;
            foreach (var dialog in Dialogs(window).ToArray()) dialog.Close();
            await window.ExitFromTrayAsync();
        }
    }

    private static List<Window> Dialogs(MainWindow window) =>
        (List<Window>)typeof(MainWindow).GetField("_openDialogs", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
    private static Window FindDialog(MainWindow window, string title) => Assert.Single(Dialogs(window), dialog => dialog.Title == title);

    [AvaloniaTheory][InlineData(false)][InlineData(true)]
    public async Task ForegroundLaunchDoesNotWaitForTheRestOfATrayScan(bool managed)
    {
        using var fixture = new Fixture(managed, false, tray: true);
        var window = fixture.Window;
        var readStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = new List<string>();
        fixture.Backend.Read = async (context, config, token) =>
        {
            reads.Add(context.ProjectId);
            readStarted.TrySetResult();
            await drain.Task.WaitAsync(token);
            context.Pin(config);
            config.SelectedRelease = context.Selection;
            return new(config, context.Selection, new(true, "1.0.0", "1.0.0", false, 0, 0, false), null);
        };
        fixture.TrayCatalog = new()
        {
            Projects = [new() { ProjectId = "demo", DisplayName = "demo" }, new() { ProjectId = "later", DisplayName = "later" }],
            Releases =
            [
                new() { ProjectId = "demo", Environment = "prod", Channel = "stable", Platform = fixture.Selection.Platform, Version = "1.0.0", IsLatest = true },
                new() { ProjectId = "later", Environment = "prod", Channel = "stable", Platform = fixture.Selection.Platform, Version = "1.0.0", IsLatest = true }
            ]
        };
        window.Show();
        Task scan = Task.CompletedTask;
        try
        {
            scan = managed ? window.CheckTrayUpdatesAsync() : window.PollStatusAsync();
            await readStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(fixture.Model.Running);
            Assert.True(Button(window, "primary-action")!.IsEnabled);

            var foreground = Invoke(window, "RunAsync", false, true, null);
            if (managed)
            {
                Assert.False(fixture.Backend.Started.Task.IsCompleted);
                drain.SetResult();
            }
            await fixture.Backend.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(fixture.Backend.Launch);
            Assert.Equal(["demo"], reads);
            await scan.WaitAsync(TimeSpan.FromSeconds(5));
            fixture.Backend.Terminal.TrySetResult(fixture.Result());
            await foreground.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            drain.TrySetResult();
            fixture.Backend.Terminal.TrySetResult(fixture.Result());
            await window.ExitFromTrayAsync();
            await scan.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [AvaloniaTheory][InlineData(false)][InlineData(true)]
    public async Task NormalRunningBlocksMutationWithoutCreatingAnError(bool managed)
    {
        using var fixture=new Fixture(managed,false);fixture.Window.Show();
        var operation=Invoke(fixture.Window,"RunAsync",false,false,null);await fixture.Backend.Started.Task;
        fixture.Backend.Terminal.SetResult(fixture.Result() with{Runtime=new(RuntimeState.Running,"tracked","실행 중")});await operation;
        Assert.Equal(GeneralLauncherState.RuntimeBlocked,fixture.Model.GeneralState);
        Assert.False(Button(fixture.Window,"primary-action")!.IsEnabled);
        Assert.Null(Presentation(fixture.Window).ErrorCode);Assert.Null(Presentation(fixture.Window).SupportId);
        Assert.Null(Button(fixture.Window,"cancel-operation"));fixture.Window.Close();
    }

    [AvaloniaTheory][InlineData(false,"cancel")][InlineData(false,"escape")][InlineData(false,"close")]
    [InlineData(true,"cancel")][InlineData(true,"escape")][InlineData(true,"close")]
    public async Task DeveloperConfirmationDismissalNeverStartsBackend(bool managed,string dismissal)
    {
        using var fixture=new Fixture(managed,true);fixture.Window.Show();
        var original=Presentation(fixture.Window).Title;var state=fixture.Model.GeneralState;
        var task=Invoke(fixture.Window,"RunAsync",false,true,null);
        Dispatcher.UIThread.RunJobs();
        var dialogs=Dialogs(fixture.Window);
        var dialog=Assert.Single(dialogs);
        Assert.Null(Button(fixture.Window,"cancel-operation"));
        if(dismissal=="cancel")dialog.GetVisualDescendants().OfType<Button>().Single(b=>AutomationProperties.GetAutomationId(b)=="dialog-cancel").RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        else if(dismissal=="escape")dialog.KeyPressQwerty(Avalonia.Input.PhysicalKey.Escape,Avalonia.Input.RawInputModifiers.None);
        else dialog.Close();
        await task;Dispatcher.UIThread.RunJobs();
        Assert.False(fixture.Backend.Started.Task.IsCompleted);Assert.False(fixture.Model.Running);
        Assert.Equal(state,fixture.Model.GeneralState);Assert.Equal(original,Presentation(fixture.Window).Title);
        Assert.Null(Button(fixture.Window,"cancel-operation"));
    }

    private static Button? Button(Window window,string id)=>window.GetVisualDescendants().OfType<Button>().SingleOrDefault(b=>AutomationProperties.GetAutomationId(b)==id);
    private static LauncherOperationPresentation Presentation(MainWindow w)=>(LauncherOperationPresentation)typeof(MainWindow).GetField("_presentation",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(w)!;
    private static Task Invoke(MainWindow w,string name,params object?[] args)=>(Task)typeof(MainWindow).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(w,args)!;
    private sealed class Backend:ILauncherUiBackend
    {
        public TaskCompletionSource Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<LauncherUiOperationResult> Terminal=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Action<LauncherProgress>? Progress;public CancellationToken Token;public bool Launch;
        public Func<LauncherUiOperationContext, LauncherConfig, CancellationToken, Task<LauncherUiOperationResult>>? Read;
        public Task<LauncherUiOperationResult> ExecuteAsync(LauncherUiOperationContext context,LauncherConfig config,bool repair,bool launch,Action<LauncherProgress> progress,FileLogger? logger,CancellationToken token=default)
        {Progress=progress;Token=token;Launch=launch;Started.TrySetResult();return Terminal.Task;}
        public Task<LauncherUiOperationResult> CheckAsync(LauncherUiOperationContext context,LauncherConfig config,Action<LauncherProgress> progress,CancellationToken token=default)=>
            (Read ?? throw new InvalidOperationException("Unexpected query"))(context, config, token);
    }
    private sealed class Fixture:IDisposable
    {
        public string Root=Path.Combine(Path.GetTempPath(),"uedt-controls-"+Guid.NewGuid().ToString("N"));
        public ReleaseSelection Selection=new("demo","prod","stable",OperatingSystem.IsWindows()?"windows-x64":"linux-x64","1.0.0");
        public LauncherConfig Config;public LauncherDashboardViewModel Model;public Backend Backend=new();public MainWindow Window;
        public CatalogSnapshot? TrayCatalog;
        public Fixture(bool managed,bool developer,bool tray=false,bool keepInTray=true,bool useInMemoryRuntimeConfig=false)
        {
            Directory.CreateDirectory(Root);
            Config=new(){DeploymentMode=managed?"managed-agent":"portable",ProjectId="demo",DistributionServerUrl="https://fixture.invalid",Environment="prod",Channel="stable",TargetPlatform=Selection.Platform,VersionPolicy="exact",RequestedVersion="1.0.0",InstallDir=Path.Combine(Root,"apps"),StateRootDir=Path.Combine(Root,"state"),LogDir=Path.Combine(Root,"logs"),Projects=[new(){ProjectId="demo",DisplayName="synthetic"}]};
            var path=Path.Combine(Root,"config.json");
            var configJson = JsonSerializer.Serialize(Config, JsonFiles.Options);
            File.WriteAllText(path, configJson);
            Model=new(developer?LauncherEdition.Developer:LauncherEdition.General){Config=Config,GeneralState=GeneralLauncherState.Ready,Catalog=new(){Projects=[new(){ProjectId="demo",DisplayName="synthetic"}],Releases=[new(){ProjectId="demo",Environment="prod",Channel="stable",Platform=Selection.Platform,Version="1.0.0",IsLatest=true}]}};
            // Tray presentation can start from the fixture config without waiting for an unrelated disk read.
            Window=new(new(path,LauncherConfigSource.Explicit,false),Model,new(){HasSeenTrayNotice=tray,KeepInTray=keepInTray},false,Backend,
                runtimeConfigLoader: configPath => useInMemoryRuntimeConfig
                    ? Task.FromResult(JsonSerializer.Deserialize<LauncherConfig>(configJson, JsonFiles.Options)!)
                    : LauncherPaths.LoadResolvedAsync(configPath));
            if(tray)Window.EnableTray((_,_,_)=>Task.FromResult(TrayCatalog ?? throw new InvalidOperationException("Unexpected tray check")));
        }
        public OperationStatus Record(bool digest)=>new(1,Guid.NewGuid().ToString("N"),"owner","session",Selection,"Cancelled",true,DateTimeOffset.UtcNow.ToString("O"),digest?new string('a',64):null);
        public LauncherUiOperationResult Result(LauncherUiCompletion completion=LauncherUiCompletion.Completed)
        {
            var config=JsonSerializer.Deserialize<LauncherConfig>(JsonSerializer.Serialize(Config,JsonFiles.Options),JsonFiles.Options)!;
            LauncherPaths.ResolveInPlace(config,Path.Combine(Root,"config.json"));
            config.SelectedRelease=Selection;VersionedReleasePaths.Bind(config,Selection);
            return new(config,Selection,new(true,"1.0.0","1.0.0",false,0,0,true),new(RuntimeState.Quiescent,"stopped",""),completion);
        }
        public void Dispose(){Window.Close();Directory.Delete(Root,true);}
    }
}
