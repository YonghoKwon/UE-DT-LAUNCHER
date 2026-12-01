using System.Reflection;
using System.Text;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public class DeveloperDashboardTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void AuthorizedTrackIsTheOnlyVersionListAndBadgesUseIsLatest(bool exactGrant)
    {
        using var fixture = new Fixture(exactGrant
            ? [Release("2.0.0", false, "이 버전의 첫 줄\r\n두 번째 줄"), Release("1.0.0", true)]
            : [Release("1.0.0", true)]);
        var window = fixture.Window;
        var list = Find<ListBox>(window, "developer-version-list");
        var versions = list.Items.Cast<CatalogReleaseOption>().ToArray();
        Assert.Equal(exactGrant ? ["2.0.0", "1.0.0"] : new[] { "1.0.0" }, versions.Select(release => release.Version));
        list.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        var rows = versions.Select(item => Assert.IsType<ListBoxItem>(list.ContainerFromItem(item))).ToArray();
        Assert.Equal("developer-version-1.0.0", Id(rows[^1]));
        Assert.Contains("권장 버전", RowLabels(rows[^1]));
        Assert.Contains("권장 버전", Labels(Find<Border>(window, "release-info")));
        if (exactGrant)
        {
            Assert.DoesNotContain("권장 버전", RowLabels(rows[0]));
            Assert.Contains("이 버전의 첫 줄", RowLabels(rows[0]));
            Assert.DoesNotContain("두 번째 줄", RowLabels(rows[0]));
            Find<ListBox>(window, "developer-version-list").SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("exact", fixture.Model.Config.VersionPolicy);
            Assert.Equal("2.0.0", fixture.Model.Config.RequestedVersion);
            Assert.Null(fixture.Model.ProjectStatus);
            var panel = Labels(Find<Border>(window, "release-info"));
            Assert.Contains("2.0.0", panel);
            Assert.Contains("선택한 버전", panel);
            Assert.Contains("1.0.0", panel);
        }
        var labels = string.Join("\n", Labels(window));
        foreach (var hidden in new[] { "승인됨·미승격", "공개일", "패키지 크기", "업데이트 크기", "회수 원인",
                     "설치 목록", "저장소 사용량", "서버 주소", "서비스 버전", "버전 정리",
                     "6.6.6", "7.7.7", "8.8.8", "9.9.9" })
            Assert.DoesNotContain(hidden, labels, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task VersionBadgesNameSupportedBuildsAndTheActionUsesItsDisplayedChoice()
    {
        var backend = new Backend();
        using var fixture = new Fixture([
            Release("1.0.0", true, build: UnrealPackageBuild.Shipping),
            Release("2.0.0", false, build: UnrealPackageBuild.Development),
            Release("3.0.0", false)
        ], backend: backend);
        var window = fixture.Window;
        var list = Find<ListBox>(window, "developer-version-list");
        list.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        var shipping = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        var development = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1));
        var unspecified = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(2));
        Assert.Equal("1.0.0, 권장 버전, Shipping", AutomationProperties.GetName(shipping));
        Assert.Equal("2.0.0, Development", AutomationProperties.GetName(development));
        Assert.Equal("3.0.0", AutomationProperties.GetName(unspecified));
        Assert.Contains("Shipping", RowLabels(shipping));
        Assert.Contains("Development", RowLabels(development));
        Assert.DoesNotContain(RowLabels(unspecified), label => label is "권장 버전" or "Shipping" or "Development" or "추천 아님");
        var stale = Find<Button>(window, "update");
        Assert.Equal("1.0.0 업데이트", AutomationProperties.GetName(stale));

        list.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        var rows = Find<ListBox>(window, "developer-version-list");
        Assert.Equal("2.0.0, 선택한 버전, Development",
            AutomationProperties.GetName(Assert.IsType<ListBoxItem>(rows.ContainerFromIndex(1))));
        Assert.Contains("2.0.0 버전으로 고정됨", Labels(Find<Border>(window, "developer-release-filters")));
        Assert.Equal("2.0.0 실행", AutomationProperties.GetName(Find<Button>(window, "primary-action")));
        stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(0, backend.Executions);
        var exactUpdate = Find<Button>(window, "update");
        Assert.Equal("2.0.0 업데이트", AutomationProperties.GetName(exactUpdate));
        exactUpdate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (fixture.Model.Running) await Task.Delay(10, timeout.Token);
        Assert.Equal(1, backend.Executions);
        Assert.Equal("2.0.0", backend.ExecutedSelection?.Version);

        window.Activate();
        Dispatcher.UIThread.RunJobs();
        var recommended = Find<Button>(window, "developer-use-recommended");
        recommended.BringIntoView();
        window.UpdateLayout();
        Assert.True(recommended.IsEffectivelyEnabled);
        recommended.Focus(NavigationMethod.Tab);
        Assert.Same(recommended, window.FocusManager!.GetFocusedElement());
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("latest", fixture.Model.Config.VersionPolicy);
        Assert.Null(fixture.Model.Config.RequestedVersion);
        Assert.Equal("권장 버전", Find<ComboBox>(window, "filter-버전 정책").SelectedItem?.ToString());
        Assert.True(Find<ComboBox>(window, "filter-버전 정책").IsFocused);
        Assert.Equal("1.0.0 업데이트", AutomationProperties.GetName(Find<Button>(window, "update")));
        Assert.Equal(1, backend.Executions);
    }

    [AvaloniaFact]
    public void EmptyTrackShowsGuidanceAndCannotExecuteWithoutASelection()
    {
        var backend = new Backend();
        using var fixture = new Fixture([], backend: backend);
        var window = fixture.Window;
        Assert.Contains(Labels(window), label => label == "이 환경·채널에 허용된 버전이 없습니다. 환경·채널을 확인하세요.");
        foreach (var id in new[] { "primary-action", "update" })
        {
            var button = Find<Button>(window, id);
            Assert.False(button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Assert.Equal(0, backend.Executions);
    }

    [AvaloniaFact]
    public void LegacyCatalogFallbackCanBeSelectedWithoutARecommendationBadge()
    {
        using var fixture = new Fixture([Release("1.0.0", false)], selectionPolicy: null);
        var window = fixture.Window;
        var list = Find<ListBox>(window, "developer-version-list");
        list.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        Assert.Equal("1.0.0", AutomationProperties.GetName(row));
        Assert.DoesNotContain("권장 버전", RowLabels(row));
        Assert.Contains("최신 배포 버전", Labels(Find<Border>(window, "developer-release-filters")));
        Assert.Equal("1.0.0 업데이트", AutomationProperties.GetName(Find<Button>(window, "update")));
    }

    [AvaloniaFact]
    public void TrackSelectorsOnlyOfferChannelsFromTheAuthorizedEnvironmentAndPlatform()
    {
        using var fixture = new Fixture([Release("1.0.0", true)]);
        var window = fixture.Window;
        string?[] Choices(string id) => Find<ComboBox>(window, id).Items.Select(item => item?.ToString()).ToArray();
        Assert.Equal(new[] { "dev", "prod" }, Choices("filter-환경"));
        Assert.Equal(new[] { "beta", "stable" }, Choices("filter-채널"));

        SelectChoice(window, "filter-채널", "beta");
        SelectChoice(window, "filter-환경", "dev");

        Assert.Equal("dev", fixture.Model.Config.Environment);
        Assert.Equal("stable", fixture.Model.Config.Channel);
        Assert.Equal(new[] { "stable" }, Choices("filter-채널"));
        Assert.Equal("stable", Find<ComboBox>(window, "filter-채널").SelectedItem?.ToString());
        var release = Assert.Single(Find<ListBox>(window, "developer-version-list").Items.Cast<CatalogReleaseOption>());
        Assert.Equal(("dev", "stable", Platform, "8.8.8"), (release.Environment, release.Channel, release.Platform, release.Version));
    }

    [AvaloniaFact]
    public async Task ChoosingSpecificPolicyWaitsForAnAuthorizedVersionBeforeChecking()
    {
        var backend = new Backend();
        using var fixture = new Fixture([Release("1.0.0", true), Release("2.0.0", false)], backend: backend);
        var window = fixture.Window;
        SetField(window, "_allowAutomaticChecks", true);

        SelectChoice(window, "filter-버전 정책", "특정 버전");

        Assert.Equal("exact", fixture.Model.Config.VersionPolicy);
        Assert.Null(fixture.Model.Config.RequestedVersion);
        Assert.Equal(0, backend.Checks);
        Assert.Null(Presentation(window).ErrorCode);
        Assert.Contains("특정 버전을 선택한 뒤 설치 상태를 확인하세요.", Labels(Find<Border>(window, "developer-release-filters")));
        Assert.False(Find<Button>(window, "primary-action").IsEnabled);
        await (Task)Invoke(window, "RefreshInstallStatusAsync", true)!;
        Assert.Equal(0, backend.Checks);
        Assert.Null(Presentation(window).ErrorCode);

        SelectChoice(window, "filter-요청 버전", "2.0.0");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (backend.Checks == 0 || fixture.Model.Running) await Task.Delay(10, deadline.Token);
        Assert.Equal(1, backend.Checks);
        Assert.Equal("2.0.0", backend.CheckedSelection?.Version);
        Assert.Equal(0, backend.Executions);
    }

    [AvaloniaFact]
    public async Task AcceptingTheDeveloperLaunchConfirmationUsesTheDisplayedExactSelection()
    {
        var backend = new Backend();
        using var fixture = new Fixture([Release("1.0.0", true), Release("2.0.0", false)], backend: backend);
        var window = fixture.Window;
        Find<ListBox>(window, "developer-version-list").SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        var launch = Find<Button>(window, "primary-action");
        Assert.Equal("2.0.0 실행", AutomationProperties.GetName(launch));
        launch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        var confirmation = Assert.Single(window.OwnedWindows);
        Assert.Equal("개발자 배포 실행 확인", confirmation.Title);
        Assert.Contains("2.0.0", Labels(confirmation));
        Assert.DoesNotContain("1.0.0", Labels(confirmation));
        Assert.Equal(0, backend.Executions);
        Find<Button>(confirmation, "dialog-confirm").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (fixture.Model.Running) await Task.Delay(10, deadline.Token);
        Assert.Equal(1, backend.Executions);
        Assert.True(backend.ExecutedLaunch);
        Assert.Equal(new ReleaseSelection("demo", "prod", "stable", Platform, "2.0.0"), backend.ExecutedSelection);
    }

    private static void SelectChoice(Window window, string id, string label)
    {
        var combo = Find<ComboBox>(window, id);
        combo.SelectedItem = combo.Items.Single(item => item?.ToString() == label);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task InstallPanelShowsOnlySelectedStatusAndFolderOpenDoesNotCreatePath(bool installed, bool hasBackup)
    {
        using var fixture = new Fixture([Release("1.0.0", true)], managed: false);
        var selection = new ReleaseSelection("demo", "prod", "stable", Platform, "1.0.0");
        var runtime = fixture.Model.Config;
        LauncherPaths.ResolveInPlace(runtime, Path.Combine(runtime.StateRootDir, "display.json"));
        VersionedReleasePaths.Bind(runtime, selection);
        SetField(fixture.Window, "_selectedRuntimeConfig", runtime);
        fixture.Model.ProjectStatus = new(installed, installed ? "1.0.0" : null, "1.0.0", false, 0, 0, hasBackup,
            new(new("demo", "prod", "stable", Platform, "0.9.0"), "2026-11-26T00:00:00Z"));
        Invoke(fixture.Window, "BuildEnterprise");
        Dispatcher.UIThread.RunJobs();
        var panel = Find<Border>(fixture.Window, "developer-installation");
        var labels = Labels(panel);
        Assert.Contains(installed ? "설치됨" : "미설치", labels);
        Assert.Equal(installed, labels.Contains("1.0.0"));
        Assert.Contains(hasBackup ? "있음" : "없음", labels);
        Assert.Contains("0.9.0 (기록)", labels);

        var open = Find<Button>(panel, "open-folder");
        Assert.Equal(runtime.InstallDir, Invoke(fixture.Window, "SelectedInstallDirectory"));
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Presentation(fixture.Window).Title != "설치 폴더를 확인할 수 없습니다. 상태를 먼저 확인해 주세요." && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.Equal("설치 폴더를 확인할 수 없습니다. 상태를 먼저 확인해 주세요.", Presentation(fixture.Window).Title);
        Assert.False(Directory.Exists(runtime.InstallDir));
    }

    [AvaloniaFact]
    public async Task HistoryCopiesFilteredKoreanSummaryAndKeepsOriginalBytes()
    {
        var raw = "파일 C:\\fixture\\build\\game.exe\nAuthorization: Bearer fixture-secret";
        var backend = new Backend { DownloadMessage = raw, CheckError = new IOException("fixture-secret /var/private/path") };
        using var fixture = new Fixture([Release("1.0.0", true)], backend: backend);
        var window = fixture.Window;
        await (Task)Invoke(window, "RunAsync", false, false, null)!;
        await (Task)Invoke(window, "RefreshInstallStatusAsync", true)!;
        var log = Presentation(window);
        var bytes = Encoding.UTF8.GetBytes(log.LogText);
        var summary = Find<TextBox>(window, "developer-history-summary");
        Assert.Matches(@"\d{2}:\d{2}:\d{2}  ·  업데이트 / 파일 준비  ·  진행 중", summary.Text!);
        Assert.Contains("완료", summary.Text);
        Assert.Contains("오류", summary.Text);

        var original = Find<Expander>(window, "developer-history-original");
        Assert.False(original.IsExpanded);
        original.IsExpanded = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(bytes, Encoding.UTF8.GetBytes(Find<TextBox>(window, "operation-log").Text!));
        Find<CheckBox>(window, "developer-history-errors-only").IsChecked = true;
        Assert.Matches(@"^\d{2}:\d{2}:\d{2}  ·  상태 확인 / 확인  ·  오류$", summary.Text!);
        Find<Button>(window, "developer-history-copy").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var copied = await window.Clipboard!.TryGetTextAsync();
        Assert.Equal(summary.Text, copied);
        foreach (var hidden in new[] { "fixture-secret", "Authorization", "C:\\fixture", "/var/private" })
            Assert.DoesNotContain(hidden, copied!);
        Assert.Equal(bytes, Encoding.UTF8.GetBytes(log.LogText));
    }

    [AvaloniaFact]
    public async Task TroubleshootEntryRecordsOneStartAndOutcome()
    {
        var backend = new Backend();
        using var fixture = new Fixture([Release("1.0.0", true)], backend: backend);
        await (Task)Invoke(fixture.Window, "TroubleshootAsync")!;

        Assert.Equal(1, backend.Checks);
        Assert.Equal(0, backend.Executions);
        Assert.Equal([LauncherHistoryResult.Started, LauncherHistoryResult.Completed],
            History(fixture.Window).Where(entry => entry.Operation == "문제 해결").Select(entry => entry.Result));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaunchEntryRecordsOneTerminalOutcomeAndNamesSkippedLaunch(bool skipped)
    {
        var backend = new Backend
        {
            Runtime = skipped ? RuntimeState.Quiescent : RuntimeState.Running,
            Completion = skipped ? LauncherUiCompletion.CommittedLaunchSkipped : LauncherUiCompletion.Completed
        };
        using var fixture = new Fixture([Release("1.0.0", true)], backend: backend);
        var window = fixture.Window;
        var action = (Task)Invoke(window, "RunAsync", false, true, null)!;
        Dispatcher.UIThread.RunJobs();
        var dialogs = (List<Window>)Field(window, "_openDialogs");
        var confirm = Assert.Single(dialogs).GetVisualDescendants().OfType<Button>().Single(button => Id(button) == "dialog-confirm");
        confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await action;
        Assert.Equal(1, backend.Executions);
        Assert.Equal([LauncherHistoryResult.Started, skipped ? LauncherHistoryResult.Skipped : LauncherHistoryResult.Completed],
            History(window).Where(entry => entry.Operation == "실행").Select(entry => entry.Result));
        Assert.Equal(skipped, History(window).Any(entry => entry.Operation == "설치" && entry.Result == LauncherHistoryResult.Completed));
    }

    [AvaloniaFact]
    public async Task RestoreEntryKeepsAppliedResultWhenItsFollowUpFails()
    {
        var backend = new Backend { CheckError = new IOException("Read after restore failed.") };
        using var fixture = new Fixture([Release("1.0.0", true)], backend: backend,
            restore: (_, _) => Task.FromResult(new LauncherRestoreResult(LauncherRestoreDisposition.Applied)));
        var window = fixture.Window;
        var context = (LauncherUiOperationContext)Invoke(window, "CaptureUiOperation", (object?)null)!;
        var config = ManagedClientContext.Create(fixture.Model.Config);
        context.Pin(config);
        ManagedClientContext.Bind(config, context.Selection!);
        var preview = new RollbackPreview("backup", new string('0', 64), "2026-11-26", "1.0.0", "0.9.0", false, true);
        await (Task)Invoke(window, "RestoreUiPreviewAsync", context, config, preview)!;

        Assert.Equal(1, backend.Checks);
        Assert.Collection(History(window),
            row => Assert.Equal(("백업 복원", LauncherHistoryResult.Started), (row.Operation, row.Result)),
            row => Assert.Equal(("백업 복원", LauncherHistoryResult.Completed), (row.Operation, row.Result)),
            row => Assert.Equal(("상태 확인", LauncherHistoryResult.Started), (row.Operation, row.Result)),
            row => Assert.Equal(("상태 확인", LauncherHistoryResult.Failed), (row.Operation, row.Result)));
    }

    [AvaloniaFact]
    public async Task ZipFailureBelongsToExportAndDoesNotRelabelEarlierWork()
    {
        using var fixture = new Fixture([Release("1.0.0", true)], backend: new Backend());
        var window = fixture.Window;
        await (Task)Invoke(window, "RunAsync", false, false, null)!;
        Directory.CreateDirectory(fixture.Root);
        File.WriteAllText(Path.Combine(fixture.Root, "support"), "occupied");
        Assert.False(await (Task<bool>)Invoke(window, "ExportLogsZipAsync")!);

        var error = Assert.Single(History(window), entry => entry.Result == LauncherHistoryResult.Failed);
        Assert.Equal(("로그 ZIP 저장", "저장"), (error.Operation, error.Stage));
        Assert.Single(History(window), entry => entry.Operation == "업데이트" && entry.Result == LauncherHistoryResult.Completed);
    }

    [AvaloniaFact]
    public void At1366x768KeyboardScrollsTwentyVersionsAndBottomPanelsAreReachable()
    {
        using var fixture = new Fixture(Enumerable.Range(1, 20).Select(version =>
            Release($"1.0.{version}", version == 1)).ToArray(), width: 1366, height: 768);
        var window = fixture.Window;
        Assert.Equal(1366, window.ClientSize.Width);
        Assert.Equal(768, window.ClientSize.Height);
        var initialWorkspace = Find<ScrollViewer>(window, "workspace-scroll");
        Assert.Equal(0, initialWorkspace.Offset.Y);
        foreach (var panelId in new[] { "developer-release-filters", "release-info", "developer-installation" })
        {
            var panel = Find<Border>(window, panelId);
            var origin = panel.TranslatePoint(new Point(0, 0), initialWorkspace)!.Value;
            Assert.InRange(origin.Y, 0, initialWorkspace.Viewport.Height);
            Assert.InRange(origin.Y + panel.Bounds.Height, 0, initialWorkspace.Viewport.Height + 1);
        }
        var list = Find<ListBox>(window, "developer-version-list");
        Assert.Equal(20, list.Items.Count);
        list.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 19);
        var first = Assert.IsType<ListBoxItem>(list.ContainerFromItem(list.SelectedItem!));
        Assert.True(first.Focus(NavigationMethod.Tab));
        window.KeyPressQwerty(PhysicalKey.ArrowDown, Avalonia.Input.RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1.0.2", fixture.Model.Config.RequestedVersion);
        for (var index = 2; index < 20; index++)
        {
            window.KeyPressQwerty(PhysicalKey.ArrowDown, Avalonia.Input.RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.Equal("1.0.20", fixture.Model.Config.RequestedVersion);
        list = Find<ListBox>(window, "developer-version-list");
        Assert.InRange(list.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 19);
        var listScroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(listScroll.Offset.Y > 0);

        var workspace = Find<ScrollViewer>(window, "workspace-scroll");
        Assert.True(workspace.Extent.Height > workspace.Viewport.Height);
        workspace.ScrollToEnd();
        Dispatcher.UIThread.RunJobs();
        foreach (var panelId in new[] { "developer-history", "developer-build-info" })
        {
            var panel = Find<Border>(window, panelId);
            var origin = panel.TranslatePoint(new Point(0, 0), workspace)!.Value;
            Assert.InRange(origin.Y, -1, workspace.Viewport.Height);
            Assert.InRange(origin.Y + panel.Bounds.Height, 0, workspace.Viewport.Height + 1);
        }
    }

    private static string Platform => OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";

    [AvaloniaFact]
    public async Task TwentyVersionKeyboardChecksLeaveOneVisibleContainerForTheFocusedRow()
    {
        var order = new[] { 1 }.Concat(Enumerable.Range(2, 19).Reverse()).ToArray();
        var releases = order.Select(number => Release($"1.0.{number}", number == 1, $"버전 목록 시험 {number}\n두 번째 줄",
            build: (number % 3) switch { 1 => UnrealPackageBuild.Shipping, 2 => UnrealPackageBuild.Development, _ => null })).ToArray();
        var backend = new Backend();
        using var fixture = new Fixture(releases, backend: backend, width: 1280, height: 740);
        var window = fixture.Window;
        SetField(window, "_allowAutomaticChecks", true);
        var list = Find<ListBox>(window, "developer-version-list");
        list.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        var first = Assert.IsType<ListBoxItem>(list.ContainerFromItem(releases[0]));
        Assert.True(first.Focus(NavigationMethod.Tab));

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        foreach (var release in releases.Skip(1))
        {
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            while (fixture.Model.Running) await Task.Delay(10, deadline.Token);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(release.Version, backend.CheckedSelection?.Version);
            list = Find<ListBox>(window, "developer-version-list");
            var focusedRows = list.GetVisualDescendants().OfType<ListBoxItem>()
                .Where(row => row.IsEffectivelyVisible && Id(row) == "developer-version-" + release.Version);
            var selectedRow = Assert.Single(focusedRows);
            Assert.Same(selectedRow, window.FocusManager!.GetFocusedElement());
            Assert.Same(selectedRow, list.ContainerFromItem(release));
        }
        Assert.Equal(19, backend.Checks);
        Assert.Equal(0, backend.Executions);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AutomaticVersionCheckRestoresFocusUnlessTheUserMovesIt(bool moveFocusDuringCheck)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var backend = new Backend { WaitForCheck = pending.Task };
        using var fixture = new Fixture([Release("1.0.0", true), Release("2.0.0", false)], backend: backend);
        var window = fixture.Window;
        SetField(window, "_allowAutomaticChecks", true);
        var list = Find<ListBox>(window, "developer-version-list");
        list.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        var first = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(0));
        Assert.True(first.Focus(NavigationMethod.Tab));
        try
        {
            window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, backend.Checks);
            Assert.Equal("2.0.0", fixture.Model.Config.RequestedVersion);
            Assert.Equal("2.0.0", backend.CheckedSelection?.Version);
            Assert.False(Find<ListBox>(window, "developer-version-list").IsEnabled);
            if (moveFocusDuringCheck)
                Assert.True(Find<Button>(window, "settings").Focus(NavigationMethod.Tab));
        }
        finally { pending.TrySetResult(); }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (fixture.Model.Running) await Task.Delay(10, deadline.Token);
        Dispatcher.UIThread.RunJobs();
        var finalList = Find<ListBox>(window, "developer-version-list");
        var expected = moveFocusDuringCheck ? (Control)Find<Button>(window, "settings")
            : Assert.IsType<ListBoxItem>(finalList.ContainerFromItem(finalList.SelectedItem!));
        Assert.Same(expected, window.FocusManager!.GetFocusedElement());
    }

    private static CatalogReleaseOption Release(string version, bool latest, string? notes = null,
        string project = "demo", string channel = "stable", string environment = "prod", string? platform = null, string? build = null) =>
        new() { ProjectId = project, Environment = environment, Channel = channel, Platform = platform ?? Platform,
            Version = version, IsLatest = latest, Notes = notes, Build = build };

    private static IEnumerable<string?> Labels(Control root) => root.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text);
    private static IEnumerable<string?> RowLabels(ListBoxItem row) => row.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text);

    private static string? Id(Control control) => AutomationProperties.GetAutomationId(control);

    private static T Find<T>(Control root, string id) where T : Control =>
        root.GetLogicalDescendants().OfType<T>().Single(control => Id(control) == id);

    private static LauncherOperationPresentation Presentation(MainWindow window) =>
        (LauncherOperationPresentation)typeof(MainWindow).GetField("_presentation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static void SetField(MainWindow window, string name, object value) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(window, value);

    private static object Field(MainWindow window, string name) =>
        typeof(MainWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    private static IEnumerable<LauncherHistoryEntry> History(MainWindow window) =>
        (IEnumerable<LauncherHistoryEntry>)Field(window, "_developerHistory");

    private static object? Invoke(MainWindow window, string name, params object?[] args) =>
        typeof(MainWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);

    private sealed class Backend : ILauncherUiBackend
    {
        public string? DownloadMessage { get; init; }
        public Task? WaitForCheck { get; init; }
        public Exception? CheckError { get; init; }
        public RuntimeState Runtime { get; init; } = RuntimeState.Quiescent;
        public LauncherUiCompletion Completion { get; init; } = LauncherUiCompletion.Completed;
        public int Checks { get; private set; }
        public int Executions { get; private set; }
        public ReleaseSelection? CheckedSelection { get; private set; }
        public ReleaseSelection? ExecutedSelection { get; private set; }
        public bool ExecutedLaunch { get; private set; }

        public async Task<LauncherUiOperationResult> CheckAsync(LauncherUiOperationContext context, LauncherConfig config,
            Action<LauncherProgress> progress, CancellationToken token = default)
        {
            Checks++;
            CheckedSelection = context.Selection;
            if (WaitForCheck is { } wait) await wait.WaitAsync(token);
            if (CheckError is { } error) throw error;
            return Result(context, config, LauncherUiCompletion.Checked);
        }

        public Task<LauncherUiOperationResult> ExecuteAsync(LauncherUiOperationContext context, LauncherConfig config,
            bool repair, bool launch, Action<LauncherProgress> progress, FileLogger? logger, CancellationToken token = default)
        {
            Executions++;
            ExecutedSelection = context.Selection;
            ExecutedLaunch = launch;
            if (DownloadMessage is { } message) progress(new("Download", message, 10));
            return Task.FromResult(Result(context, config, Completion));
        }

        private LauncherUiOperationResult Result(LauncherUiOperationContext context, LauncherConfig config, LauncherUiCompletion completion)
        {
            context.Pin(config);
            ManagedClientContext.Bind(config, context.Selection!);
            var version = context.Selection!.Version;
            return new(config, context.Selection, new(true, version, version, false, 0, 0, false),
                new(Runtime, "fixture", "fixture"), completion);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "uedt-developer-dashboard-" + Guid.NewGuid().ToString("N"));
        public string Root => _root;
        public MainWindow Window { get; }
        public LauncherDashboardViewModel Model { get; }

        public Fixture(CatalogReleaseOption[] allowed, bool managed = true, double width = 1280, double height = 720,
            ILauncherUiBackend? backend = null, Func<LauncherConfig, RollbackPreview, Task<LauncherRestoreResult>>? restore = null,
            string? selectionPolicy = CatalogRecommendation.ExplicitPolicy)
        {
            var config = new LauncherConfig
            {
                ProjectId = "demo",
                DeploymentMode = managed ? "managed-agent" : "portable",
                DistributionServerUrl = managed ? null : "https://fixture.invalid",
                InstallDir = Path.Combine(_root, "apps"),
                StateRootDir = Path.Combine(_root, "state"),
                Projects = [new() { ProjectId = "demo", DisplayName = "시험 DT" }]
            };
            Model = new(LauncherEdition.Developer)
            {
                Config = config,
                Catalog = new()
                {
                    SelectionPolicy = selectionPolicy,
                    Releases = [.. allowed,
                        Release("6.6.6", false, project: "another"), Release("7.7.7", false, channel: "beta"),
                        Release("8.8.8", false, environment: "dev"), Release("9.9.9", false, platform: "other-platform")]
                }
            };
            Window = new(new(Path.Combine(_root, "display.json"), LauncherConfigSource.Explicit, false), Model, new(), false,
                backend, restorePreview: restore, preferencesPath: Path.Combine(_root, "ui-preferences.json"));
            Window.Width = width;
            Window.Height = height;
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public void Dispose()
        {
            Window.Close();
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
    }
}
