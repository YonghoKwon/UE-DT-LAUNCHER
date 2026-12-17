using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class PortableAppRemovalUiTests
{
    [AvaloniaTheory]
    [InlineData(96)]
    [InlineData(144)]
    public async Task DetailAndDialogsFitPhysical800By600(int dpi)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture("developer", "-" + new string('r', 36));
        await fixture.Register();
        var payload = await fixture.AddApp();
        var location = Path.GetDirectoryName(payload)!;
        var user = Path.Combine(location, "custom.ini");
        await File.WriteAllTextAsync(user, new string('d', 4096));
        var changed = Path.Combine(location, "modified.ini");
        await File.WriteAllTextAsync(changed, "before");
        await fixture.AddManagedPaths(location, changed);
        await File.WriteAllTextAsync(changed, "after");
        var reader = new PortableUninstall(fixture.Configuration, fixture.Executable, new(true, false), fixture.Account);
        var plan = reader.ReadAppRemoval("fixture", location, default);
        var target = Assert.Single(plan.Targets);
        Assert.Null(target.Block);
        // The optional files are small enough to leave the rounded MiB display unchanged.
        target = target with { Items = target.Items.Select(item => item.Path == payload
            ? item with { Bytes = 64 * 1024 * 1024 } : item).ToArray() };
        plan = plan with { Targets = [target] };
        var config = fixture.Settings();
        config.Projects = [new() { ProjectId = "fixture", DisplayName = "디지털 트윈 시험 프로젝트" }];
        var model = new LauncherDashboardViewModel(LauncherEdition.Developer)
        { Config = config, GeneralState = GeneralLauncherState.Ready };
        var owner = new MainWindow(new(fixture.Configuration, LauncherConfigSource.Explicit, false), model, new(), false,
            preferencesPath: Path.Combine(fixture.Path, "ui.json"));
        owner.Show();
        try
        {
            Resize(owner, dpi, 800 * 96d / dpi, 600 * 96d / dpi);
            var detail = await WaitForButtonAsync(owner, "project-storage-delete-0");
            Assert.IsAssignableFrom<Control>(detail.Parent).BringIntoView();
            Dispatcher.UIThread.RunJobs();
            Find<Button>(owner, "project-storage-delete-all").BringIntoView();
            Dispatcher.UIThread.RunJobs();
            owner.UpdateLayout();
            var viewport = Find<ScrollViewer>(owner, "workspace-scroll");
            foreach (var id in new[] { "project-storage-delete-all", "project-storage-open-0", "project-storage-copy-0", "project-storage-delete-0" })
            {
                var button = Find<Button>(owner, id);
                AssertWidth(owner, button);
                var point = button.TranslatePoint(default, viewport)!.Value;
                Assert.True(point.Y >= -1 && point.Y + button.Bounds.Height <= viewport.Bounds.Height + 1, id);
            }
            Capture(owner, "detail", dpi);

            var (confirmation, choice) = owner.CreateAppRemovalConfirmation(owner, "디지털 트윈 시험 프로젝트", plan);
            confirmation.Show(owner);
            Resize(confirmation, dpi, 800 * 96d / dpi, 600 * 96d / dpi);
            var cancel = Find<Button>(confirmation, "app-removal-cancel");
            var confirm = Find<Button>(confirmation, "app-removal-confirm");
            var data = Find<CheckBox>(confirmation, "app-removal-data");
            var size = Find<TextBlock>(confirmation, "app-removal-size");
            Assert.True(cancel.IsFocused);
            Assert.False(confirm.IsDefault);
            Assert.False(data.IsChecked);
            Assert.Contains("내용이 바뀐 설치 파일 1개", size.Text);
            var defaultSize = size.Text!.Split(" · 남는 항목")[0];
            AssertWidth(confirmation, cancel);
            AssertWidth(confirmation, confirm);
            AssertTextFits(confirmation);
            Capture(confirmation, "confirm-default", dpi);
            data.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            confirmation.UpdateLayout();
            Assert.Contains("삭제 · 앱이 만들었거나 직접 넣은 파일 1개 · 내용이 바뀐 설치 파일 1개", size.Text);
            Assert.NotEqual(defaultSize, size.Text!.Split(" · 남는 항목")[0]);
            Capture(confirmation, "confirm-with-data", dpi);
            confirmation.Close();
            Assert.Null(choice());
            Assert.True(File.Exists(payload));

            var backup = target with { App = target.App with { Path = location + ".previous", Previous = true, Version = "0.9.0" } };
            var (all, _) = owner.CreateAppRemovalConfirmation(owner, "디지털 트윈 시험 프로젝트", plan with
            { SelectedPath = null, Targets = [target, backup] });
            all.Show(owner);
            Resize(all, dpi, 800 * 96d / dpi, 600 * 96d / dpi);
            var approveAll = Find<Button>(all, "app-removal-confirm");
            Assert.Equal("모두 삭제", Assert.IsType<TextBlock>(approveAll.Content).Text);
            Assert.Contains(all.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == "이전 버전 보관 포함 · 삭제하면 바로 되돌릴 수 없습니다.");
            Capture(all, "confirm-all", dpi);
            Find<Expander>(all, "app-removal-details").IsExpanded = true;
            all.UpdateLayout();
            Assert.Contains(all.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == backup.App.Path);
            Assert.Contains(all.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("바로 되돌릴 수 없습니다") == true);
            AssertTextFits(all);
            all.Close();

            var retained = target.Items.Single(item => item.Path == changed);
            var result = owner.CreateAppRemovalResult(owner, new(1024, [retained], [location], Incomplete: true));
            result.Show(owner);
            Resize(result, dpi, 800 * 96d / dpi, 600 * 96d / dpi);
            Assert.Contains("일부 남음", result.Title);
            Assert.Contains(result.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("내용이 바뀐 설치 파일 1개") == true);
            AssertTextFits(result);
            Capture(result, "result-partial", dpi);
            result.Close();
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(96, 640, 540)]
    [InlineData(144, 640, 396)]
    public Task RemovalSummariesStayVisibleWithBlockedVersionsAndLongPaths(int dpi, int width, int height) =>
        VerifyRemovalDialogs(dpi, width, height, checkPlacement: false);

    [AvaloniaTheory]
    [InlineData(96, 640, 540)]
    [InlineData(96, 800, 600)]
    [InlineData(144, 640, 540)]
    [InlineData(144, 800, 600)]
    public Task RemovalDetailsFollowSummaryAndFillAvailableSpace(int dpi, int width, int height) =>
        VerifyRemovalDialogs(dpi, width, height, checkPlacement: true);

    [AvaloniaTheory]
    [InlineData(96, 1366, 768)]
    [InlineData(120, 1366, 768)]
    [InlineData(144, 1366, 768)]
    public Task RemovalWindowsFitClosedDetailsAndRespectUserResize(int dpi, int width, int height) =>
        VerifyRemovalDialogs(dpi, width, height, checkPlacement: false, checkAutoFit: true);

    [AvaloniaTheory]
    [InlineData(150)]
    [InlineData(400)]
    public async Task UninstallKeepsExpandedHeightUntilRecalculationCompletes(int delay)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var gates = new[] { new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var entries = Enumerable.Range(1, 15)
            .Select(i => new UninstallEntry(Path.Combine(fixture.Path, $"file-{i}"), "fixture", 1024, true))
            .ToArray();
        var reads = 0;
        var window = PortableUninstallUi.CreateConfirmationWindow(fixture.Configuration, fixture.Executable, null,
            new(), null, null, () => { }, _ => { }, readerOverride: (options, token) =>
            {
                var read = Interlocked.Increment(ref reads);
                if (read > 1) gates[read - 2].Task.WaitAsync(token).GetAwaiter().GetResult();
                if (read == 3) throw new IOException("delayed reader error");
                return new(new(fixture.Configuration, fixture.Executable, "fixture", options, entries, [], "fixture"),
                    new([], [], true), null);
            }, executorOverride: (_, _) => throw new InvalidOperationException("Preview only"));
        window.MaxHeight = 464;
        window.Show();
        try
        {
            var confirm = Find<Button>(window, "uninstall-confirm");
            var recheck = Find<Button>(window, "uninstall-recheck");
            var close = Find<Button>(window, "uninstall-cancel");
            var details = Find<Expander>(window, "uninstall-details-expander");
            await WaitUntil(() => confirm.IsEnabled);
            details.IsExpanded = true;
            SettleLayout(window);
            var baseline = (window.ClientSize.Height, FooterTop: confirm.TranslatePoint(default, window)!.Value.Y);
            var resized = new List<double>();
            window.Resized += (_, args) => resized.Add(args.ClientSize.Height);

            Find<CheckBox>(window, "uninstall-remove-support-logs").IsChecked = true;
            await CheckPending(2);
            await WaitUntil(() => confirm.IsEnabled);
            Assert.Equal(baseline, (window.ClientSize.Height, confirm.TranslatePoint(default, window)!.Value.Y));
            Assert.True(details.IsExpanded);
            Assert.Empty(resized);

            recheck.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await CheckPending(3);
            await WaitUntil(() => window.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.IsEffectivelyVisible && text.Text == "delayed reader error"));
            Assert.False(confirm.IsEnabled);
            Assert.Single(resized.Distinct());
            Assert.True(window.ClientSize.Height < baseline.Height);
            CheckVisibility(window, "uninstall-cancel", "uninstall-recheck", "uninstall-confirm");
            var error = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
                text => text.Text == "delayed reader error");
            Assert.True(error.TranslatePoint(new Point(0, error.Bounds.Height), window)!.Value.Y <=
                close.TranslatePoint(default, window)!.Value.Y);

            async Task CheckPending(int count)
            {
                await WaitUntil(() => Volatile.Read(ref reads) == count);
                await Task.Delay(delay);
                SettleLayout(window);
                Assert.False(confirm.IsEnabled);
                Assert.Equal(baseline, (window.ClientSize.Height, confirm.TranslatePoint(default, window)!.Value.Y));
                CheckVisibility(window, "uninstall-cancel", "uninstall-recheck", "uninstall-confirm");
                gates[count - 2].SetResult();
            }
        }
        finally { window.Close(); }

        async Task WaitUntil(Func<bool> predicate)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            do
            {
                SettleLayout(window);
                if (predicate()) return;
                await Task.Delay(20);
            } while (DateTime.UtcNow < deadline);
            Assert.True(predicate());
        }
    }

    private static void SettleLayout(Window window)
    {
        for (var pass = 0; pass < 4; pass++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static async Task VerifyRemovalDialogs(int dpi, int width, int height, bool checkPlacement, bool checkAutoFit = false)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var payload = await fixture.AddApp();
        var app = Path.GetDirectoryName(payload)!;
        await File.WriteAllTextAsync(Path.Combine(app, "user-settings.ini"), "fixture");
        var reader = new PortableUninstall(fixture.Configuration, fixture.Executable, new(true, false), fixture.Account);
        var plan = reader.ReadAppRemoval("fixture", app, default);
        var target = Assert.Single(plan.Targets);
        target = target with
        {
            Items = target.Items.Select(item => item.Selected(false)
                ? item with { Bytes = item.Path == payload ? 764 : 0 } : item).ToArray()
        };
        var blockedPath = Path.Combine(app, "폴더 · 보관", new string('x', 75), new string('y', 75), new string('z', 45));
        var blocked = target with
        {
            App = target.App with { Path = blockedPath, Version = "0.8.0" },
            Items = [],
            Block = $"설치 폴더를 사용하는 작업이 진행 중입니다. 작업이 끝난 뒤 다시 시도하세요.\n{blockedPath}\n마지막 단계 확인 필요"
        };
        var targets = new[] { target, blocked }.Concat(Enumerable.Range(1, 5).Select(index => blocked with
        {
            App = blocked.App with { Path = blockedPath + index, Version = $"0.7.{index}", Previous = true }
        })).ToArray();
        var owner = new MainWindow(new(fixture.Configuration, LauncherConfigSource.Explicit, false),
            new LauncherDashboardViewModel(checkPlacement ? LauncherBuildInfo.Edition : LauncherEdition.General)
            { Config = fixture.Settings() }, new(), false);
        var placementFailures = new List<string>();
        owner.Show();
        try
        {
            var (dialog, choice) = owner.CreateAppRemovalConfirmation(owner, "디지털 트윈 시험 프로젝트",
                plan with { SelectedPath = null, Targets = targets });
            dialog.Show(owner);
            try
            {
                if (checkAutoFit)
                    CheckAutomaticHeight(dialog, "app-removal-details", "app-removal-confirm", dpi, width, height, placementFailures);
                else Resize(dialog, dpi, width, height);
                Assert.False(Find<CheckBox>(dialog, "app-removal-data").IsChecked);
                var summary = Find<TextBlock>(dialog, "app-removal-size").Text;
                Assert.StartsWith("비워질 용량 764 B · ", summary);
                Assert.Contains("남김 · 앱이 만들었거나 직접 넣은 파일 1개", summary);
                Assert.DoesNotContain(blockedPath, Find<TextBlock>(dialog, "app-removal-blocks").Text);
                var approve = Find<Button>(dialog, "app-removal-confirm");
                Assert.Equal("1개 버전 삭제", Assert.IsType<TextBlock>(approve.Content).Text);
                Assert.Equal("1개 버전 삭제", AutomationProperties.GetName(approve));
                AssertKeyNavigation(dialog, "app-removal-cancel", "app-removal-confirm");
                CheckSummary(dialog, "app-removal-details", "app-removal-size", "app-removal-blocks", "app-removal-data",
                    "app-removal-cancel", "app-removal-confirm");
                Capture(dialog, "delete-all-blocked", dpi, width, height);
                Find<Expander>(dialog, "app-removal-details").IsExpanded = true;
                dialog.UpdateLayout();
                AssertScrollableDetails(dialog, "app-removal-details", blockedPath);
                CheckVisibility(dialog, "app-removal-size", "app-removal-blocks", "app-removal-confirm");
                Capture(dialog, "delete-all-expanded", dpi, width, height);
                if (checkPlacement)
                    await CheckDetailsPlacementAsync(dialog, "app-removal-details", "layout-delete-all",
                        dpi, width, height, placementFailures);
            }
            finally { dialog.Close(); }
            Assert.Null(choice());

            var inventory = InstalledAppInventory.Read(fixture.Configuration, default);
            var appVersions = targets.Select(item => item.App).ToArray();
            var removal = fixture.Plan() with
            {
                Entries = [new(fixture.Executable, "런처", 1024 * 1024, true), new(blockedPath, "사용자 파일", 2048, false)],
                Blocks = [$"설치·업데이트 또는 등록 작업이 진행 중입니다. 작업이 끝난 뒤 다시 확인하세요. {blockedPath}",
                    $"{blockedPath} · 설치·업데이트 또는 등록 작업이 진행 중입니다. 작업이 끝난 뒤 다시 확인하세요."]
            };
            var uninstall = PortableUninstallUi.CreateConfirmationWindow(fixture.Configuration, fixture.Executable, null,
                new(), null, null, () => { }, _ => { },
                readerOverride: (_, _) => new(removal, inventory with { Folders = appVersions }, null),
                executorOverride: (_, _) => throw new InvalidOperationException("Blocked fixture must never execute"));
            uninstall.Show(owner);
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!uninstall.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                    AutomationProperties.GetAutomationId(text) == "uninstall-remove-summary") && DateTime.UtcNow < deadline)
                    await Task.Delay(20);
                if (checkAutoFit)
                    CheckAutomaticHeight(uninstall, "uninstall-details-expander", "uninstall-confirm", dpi, width, height, placementFailures);
                else Resize(uninstall, dpi, width, height);
                Assert.False(Find<Button>(uninstall, "uninstall-confirm").IsEnabled);
                Assert.Equal("설치·업데이트 또는 등록 작업이 진행 중입니다. 작업이 끝난 뒤 다시 확인하세요.",
                    Find<TextBox>(uninstall, "uninstall-blocks").Text);
                Assert.False(Find<CheckBox>(uninstall, "uninstall-remove-apps").IsChecked);
                Assert.False(Find<CheckBox>(uninstall, "uninstall-remove-support-logs").IsChecked);
                AssertKeyNavigation(uninstall, "uninstall-cancel", "uninstall-recheck");
                CheckSummary(uninstall, "uninstall-details-expander", "uninstall-remove-summary", "uninstall-keep-summary",
                    "uninstall-blocks", "uninstall-remove-apps", "uninstall-remove-support-logs",
                    "uninstall-cancel", "uninstall-recheck", "uninstall-confirm");
                Capture(uninstall, "launcher-uninstall-blocked", dpi, width, height);
                Find<Expander>(uninstall, "uninstall-details-expander").IsExpanded = true;
                uninstall.UpdateLayout();
                AssertScrollableDetails(uninstall, "uninstall-details-expander", blockedPath);
                CheckVisibility(uninstall, "uninstall-remove-summary", "uninstall-keep-summary", "uninstall-confirm");
                Capture(uninstall, "launcher-uninstall-expanded", dpi, width, height);
                if (checkPlacement)
                    await CheckDetailsPlacementAsync(uninstall, "uninstall-details-expander", "layout-launcher-uninstall",
                        dpi, width, height, placementFailures);
            }
            finally { uninstall.Close(); }
            Assert.True(File.Exists(payload));
            Assert.True(placementFailures.Count == 0, string.Join(Environment.NewLine, placementFailures));
        }
        finally { owner.Close(); }
    }

    private static void CheckAutomaticHeight(Window window, string expanderId, string buttonId,
        int dpi, int pixelWidth, int pixelHeight, List<string> failures)
    {
        var scale = dpi / 96d;
        typeof(TopLevel).GetMethod("HandleScalingChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [scale]);
        var limit = Math.Floor(pixelHeight / scale) - 48;
        window.MaxHeight = limit;
        Settle();
        var details = Find<Expander>(window, expanderId);
        var collapsed = window.ClientSize.Height;
        var detailsBottom = details.TranslatePoint(new Point(0, details.Bounds.Height), window)!.Value.Y;
        var footer = ((Grid)window.Content!).Children.MaxBy(Grid.GetRow)!;
        var gap = footer.TranslatePoint(default, window)!.Value.Y - detailsBottom;
        if (gap is < 0 or > 24) failures.Add($"{expanderId}: {gap:0.0} DIP between closed details and footer at {dpi} DPI.");
        Capture(window, expanderId + "-auto-collapsed", dpi, (int)window.ClientSize.Width, (int)Math.Ceiling(collapsed));
        details.IsExpanded = true;
        Settle();
        var expanded = window.ClientSize.Height;
        if (expanded <= collapsed || expanded > limit + 1)
            failures.Add($"{expanderId}: collapsed={collapsed:0.0}, expanded={expanded:0.0}, limit={limit:0.0} DIP at {dpi} DPI.");
        Assert.True(window.ClientSize.Width * scale <= pixelWidth);
        CheckVisibility(window, buttonId);
        Capture(window, expanderId + "-auto-expanded", dpi, (int)window.ClientSize.Width, (int)Math.Ceiling(expanded));
        if (buttonId == "app-removal-confirm")
        {
            var option = Find<CheckBox>(window, "app-removal-data");
            var summary = Find<TextBlock>(window, "app-removal-size");
            var previous = summary.Text;
            var transitions = new List<double>();
            EventHandler<WindowResizedEventArgs> resizedHandler = (_, args) => transitions.Add(args.ClientSize.Height);
            window.Resized += resizedHandler;
            option.IsChecked = true;
            Settle();
            Assert.NotEqual(previous, summary.Text);
            Assert.True(transitions.Distinct().Count() <= 1);
            CheckVisibility(window, "app-removal-cancel", buttonId);
            window.Resized -= resizedHandler;
            option.IsChecked = false;
            Settle();
            Assert.Equal(previous, summary.Text);
        }
        details.IsExpanded = false;
        Settle();
        Assert.Equal(collapsed, window.ClientSize.Height, 1);

        foreach (var state in new[] { WindowState.Maximized, WindowState.Minimized })
        {
            window.WindowState = state;
            Settle();
            var requestedHeight = window.Height;
            var position = window.Position;
            details.IsExpanded = true;
            Settle();
            Assert.Equal(requestedHeight, window.Height, 1);
            Assert.Equal(position, window.Position);
            window.WindowState = WindowState.Normal;
            Settle();
            Assert.Equal(expanded, window.ClientSize.Height, 1);
            CheckVisibility(window, buttonId);
            details.IsExpanded = false;
            Settle();
            Assert.Equal(collapsed, window.ClientSize.Height, 1);
        }

        var resized = Math.Min(collapsed + 36, limit);
        Resize(window, dpi, window.ClientSize.Width, resized);
        details.IsExpanded = true;
        Settle();
        Assert.Equal(resized, window.ClientSize.Height, 1);
        CheckVisibility(window, buttonId);
        details.IsExpanded = false;
        Settle();

        void Settle() => SettleLayout(window);
    }

    private static async Task CheckDetailsPlacementAsync(Window dialog, string id, string fileName,
        int dpi, int width, int height, List<string> failures)
    {
        var details = Find<Expander>(dialog, id);
        var lane = Assert.IsType<Grid>(details.Parent);
        var summary = Assert.Single(lane.Children.OfType<ScrollViewer>());

        foreach (var expanded in new[] { false, true, false })
        {
            details.IsExpanded = expanded;
            dialog.UpdateLayout();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            await Task.Delay(200);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            var header = Assert.Single(details.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>(),
                candidate => candidate.Name == "ExpanderHeader");
            var arrow = Assert.Single(header.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>(),
                candidate => candidate.Name == "ExpandCollapseChevron");
            Assert.Equal(ExpandDirection.Down, details.ExpandDirection);
            var angle = Assert.IsType<Avalonia.Media.RotateTransform>(arrow.RenderTransform).Angle;
            Assert.InRange(angle, expanded ? 179.9 : -0.1, expanded ? 180.1 : 0.1);
            var summaryBottom = summary.TranslatePoint(new Point(0, summary.Bounds.Height), lane)!.Value.Y;
            var headerTop = header.TranslatePoint(default, lane)!.Value.Y;
            var gap = headerTop - summaryBottom;
            if (gap < 0 || gap > lane.RowSpacing + 1)
                failures.Add($"{id} (expanded={expanded}): the header starts {gap:0.0} DIP below the summary.");
            if (expanded)
            {
                var list = Assert.IsType<ScrollViewer>(details.Content);
                var laneBottom = lane.Bounds.Height;
                var bottomGap = 3d;
                if (lane.RowDefinitions.Count == 3)
                {
                    var footer = Assert.Single(lane.Children, child => Grid.GetRow(child) == 2);
                    laneBottom = footer.TranslatePoint(default, lane)!.Value.Y;
                    bottomGap += lane.RowSpacing;
                }
                CheckListHeight("long list");
                var content = list.Content;
                try
                {
                    list.Content = new TextBlock { Text = @"C:demo-cityapp" };
                    dialog.UpdateLayout();
                    CheckListHeight("one-row list");
                }
                finally
                {
                    list.Content = content;
                    dialog.UpdateLayout();
                }

                void CheckListHeight(string scenario)
                {
                    var listBottom = list.TranslatePoint(new Point(0, list.Viewport.Height), lane)!.Value.Y;
                    var unused = laneBottom - listBottom;
                    if (unused < -1 || unused > bottomGap)
                        failures.Add($"{id} ({scenario}): {unused:0.0} DIP below the expanded list viewport.");
                }
            }
            Capture(dialog, $"{fileName}-{(expanded ? "expanded" : "collapsed")}", dpi, width, height);
        }
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task MinimumRemovalWindowKeepsFooterAndScrollsOversizedSummary(bool uninstall, bool lockedManaged)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var payload = await fixture.AddApp();
        var path = Path.GetDirectoryName(payload)!;
        await File.WriteAllTextAsync(Path.Combine(path, "user-settings.ini"), "fixture");
        var preferences = new LauncherUiPreferences { TextScale = 2 };
        var owner = new MainWindow(new(fixture.Configuration, LauncherConfigSource.Explicit, false),
            new LauncherDashboardViewModel(LauncherEdition.General) { Config = fixture.Settings() }, preferences, false);
        owner.Show();
        try
        {
            Window dialog;
            if (uninstall)
            {
                var inventory = InstalledAppInventory.Read(fixture.Configuration, default);
                dialog = PortableUninstallUi.CreateConfirmationWindow(fixture.Configuration, fixture.Executable, null,
                    preferences, null, null, () => { }, _ => { }, readerOverride: (options, _) => new(
                        new UninstallPlan(fixture.Configuration, fixture.Executable, "fixture", options,
                            [new(fixture.Executable, "런처", 1024 * 1024, true), new(payload, "사용자 파일", 2048, false)],
                            [$"{path} · 설치 작업이 진행 중입니다. 작업이 끝난 뒤 다시 확인하세요."], "fixture"),
                        inventory, null));
            }
            else
            {
                var reader = new PortableUninstall(fixture.Configuration, fixture.Executable, new(true, false), fixture.Account);
                var plan = reader.ReadAppRemoval("fixture", path, default);
                var active = Assert.Single(plan.Targets);
                var locked = new PortableUninstall.AppRemovalItem(Path.Combine(path, "locked.bin"), null,
                    "사용 중", null, Optional: !lockedManaged, Unavailable: true);
                var blocked = active with
                {
                    Block = "설치 폴더를 사용하는 작업이 진행 중입니다. 작업이 끝난 뒤 다시 시도하세요.",
                    Items = []
                };
                dialog = owner.CreateAppRemovalConfirmation(owner, "디지털 트윈 시험 프로젝트",
                    plan with { SelectedPath = null, Targets = [active with { Items = [.. active.Items, locked] }, blocked] }).Dialog;
            }
            dialog.Show(owner);
            try
            {
                if (uninstall)
                {
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!dialog.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        AutomationProperties.GetAutomationId(text) == "uninstall-remove-summary") && DateTime.UtcNow < deadline)
                        await Task.Delay(20);
                }
                var prefix = uninstall ? "launcher-uninstall" : "delete-all";
                var width = uninstall ? 420 : 360;
                var height = uninstall ? 300 : 240;
                Resize(dialog, 96, width, height);
                var toggle = Find<CheckBox>(dialog, uninstall ? "uninstall-remove-apps" : "app-removal-data");
                var placement = Find<Expander>(dialog, uninstall ? "uninstall-details-expander" : "app-removal-details");
                async Task VerifyReadable(bool selected)
                {
                    toggle.IsChecked = selected;
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (uninstall && DateTime.UtcNow < deadline &&
                           (!toggle.IsEffectivelyVisible || toggle.IsChecked != selected ||
                            !dialog.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                                AutomationProperties.GetAutomationId(text) == "uninstall-remove-summary") ||
                            dialog.GetVisualDescendants().OfType<TextBlock>().Any(text => text.IsEffectivelyVisible &&
                                AutomationProperties.GetAutomationId(text) == "uninstall-app-notice") != selected))
                        await Task.Delay(20);
                    foreach (var id in uninstall
                                 ? new[] { "uninstall-remove-summary", "uninstall-blocks", "uninstall-remove-apps" }
                                 : ["app-removal-size", "app-removal-blocks", "app-removal-data"])
                    {
                        Dispatcher.UIThread.RunJobs();
                        dialog.UpdateLayout();
                        var control = Find<Control>(dialog, id);
                        control.BringIntoView(new Rect(0, 0, 12, Math.Min(16, control.Bounds.Height)));
                        dialog.UpdateLayout();
                        var viewport = control.GetVisualAncestors().OfType<ScrollViewer>().First();
                        var y = control.TranslatePoint(default, viewport)!.Value.Y;
                        Assert.True(viewport.Viewport.Height >= 16 && y < viewport.Viewport.Height &&
                            y + control.Bounds.Height > 0,
                            $"{id}: selected={selected}, expanded={placement.IsExpanded}, viewport={viewport.Viewport}, y={y}, bounds={control.Bounds}");
                    }
                    Assert.Equal(selected, toggle.IsChecked == true);
                }
                foreach (var expanded in new[] { false, true, false })
                {
                    placement.IsExpanded = expanded;
                    await VerifyReadable(false);
                    await VerifyReadable(true);
                    await VerifyReadable(false);
                }
                if (uninstall)
                {
                    var removeApps = Find<CheckBox>(dialog, "uninstall-remove-apps");
                    Assert.False(removeApps.IsChecked);
                    removeApps.IsChecked = true;
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!dialog.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                        AutomationProperties.GetAutomationId(text) == "uninstall-app-notice" && text.IsEffectivelyVisible) &&
                        DateTime.UtcNow < deadline)
                        await Task.Delay(20);
                    Assert.True(Find<TextBlock>(dialog, "uninstall-app-notice").IsEffectivelyVisible);
                    dialog.UpdateLayout();
                }
                var confirmId = uninstall ? "uninstall-confirm" : "app-removal-confirm";
                var cancelId = uninstall ? "uninstall-cancel" : "app-removal-cancel";
                Capture(dialog, prefix + "-200pct-minimum-top", 96, width, height);
                CheckVisibility(dialog, cancelId, confirmId);
                var last = Find<Control>(dialog, uninstall ? "uninstall-app-notice" : "app-removal-blocks");
                var scroll = Assert.Single(last.GetVisualAncestors().OfType<ScrollViewer>());
                Assert.True(scroll.Viewport.Height > 0 && scroll.Extent.Height > scroll.Viewport.Height);
                last.BringIntoView(new Rect(0, Math.Max(0, last.Bounds.Height - 16), 12, Math.Min(16, last.Bounds.Height)));
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                var position = last.TranslatePoint(default, scroll)!.Value;
                Assert.InRange(position.Y + last.Bounds.Height, 1, scroll.Viewport.Height + 1);
                CheckVisibility(dialog, cancelId, confirmId);
                Capture(dialog, prefix + "-200pct-minimum-scrolled", 96, width, height);
                var expander = Find<Expander>(dialog, uninstall ? "uninstall-details-expander" : "app-removal-details");
                expander.IsExpanded = true;
                dialog.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                Control lastDetail = uninstall ? Find<Button>(dialog, "uninstall-copy-details") :
                    expander.GetVisualDescendants().OfType<TextBlock>().Last(text => text.Text?.Contains("진행 중입니다") == true);
                Assert.Contains(scroll, lastDetail.GetVisualAncestors());
                Assert.True(Find<Button>(dialog, cancelId).Focus());
                for (var tab = 0; tab < 32 && !scroll.IsFocused; tab++)
                {
                    dialog.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.True(scroll.IsFocused);
                scroll.Offset = default;
                dialog.KeyPressQwerty(PhysicalKey.End, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                Assert.True(scroll.Offset.Y > 0);
                var bottom = lastDetail.TranslatePoint(new Point(0, lastDetail.Bounds.Height), dialog)!.Value.Y;
                foreach (var clip in lastDetail.GetVisualAncestors().OfType<Control>()
                    .Where(control => control.ClipToBounds || control is Expander or ScrollViewer))
                {
                    var origin = clip.TranslatePoint(default, dialog)!.Value.Y;
                    Assert.InRange(bottom, origin + 1, origin + clip.Bounds.Height + 1);
                }
                CheckVisibility(dialog, cancelId, confirmId);
                Capture(dialog, prefix + "-200pct-minimum-expanded-end", 96, width, height);
            }
            finally { dialog.Close(); }
        }
        finally { owner.Close(); }
    }

    [AvaloniaFact]
    public async Task AppRemovalPreviewKeepsUnavailableFilesAndTheirInstallRecords()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var payload = await fixture.AddApp();
        var folder = Path.GetDirectoryName(payload)!;
        var reader = new PortableUninstall(fixture.Configuration, fixture.Executable, new(true, false), fixture.Account);
        var plan = reader.ReadAppRemoval("fixture", folder, default);
        var target = Assert.Single(plan.Targets);
        var record = Assert.Single(target.Items.Where(item => item.Record).Take(1)) with { Bytes = 200 };
        var locked = new PortableUninstall.AppRemovalItem(Path.Combine(folder, "locked.ini"), null,
            "사용 중", null, Optional: true, Unavailable: true);
        var owner = new MainWindow(new(fixture.Configuration, LauncherConfigSource.Explicit, false),
            new LauncherDashboardViewModel(LauncherEdition.General) { Config = fixture.Settings() }, new(), false);
        owner.Show();
        try
        {
            var (dialog, _) = owner.CreateAppRemovalConfirmation(owner, "디지털 트윈 시험 프로젝트",
                plan with { SelectedPath = null, Targets = [target with { Items = [record, locked] }] });
            dialog.Show(owner);
            try
            {
                var size = Find<TextBlock>(dialog, "app-removal-size");
                Assert.StartsWith("비워질 용량 200 B · 남는 항목 1개", size.Text);
                Find<CheckBox>(dialog, "app-removal-data").IsChecked = true;
                Assert.StartsWith("비워질 용량 0 B · 남는 항목 2개", size.Text);
                Assert.Equal("1개 버전 부분 정리", AutomationProperties.GetName(Find<Button>(dialog, "app-removal-confirm")));
            }
            finally { dialog.Close(); }
        }
        finally { owner.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviousRemovalReportsWhereFilesActuallyRemain(bool lockedManaged)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc", "dev");
        var payloadName = await Task.Run(() =>
        {
            var previous = fixture.InstallSimpleApp(layout, "1.0.0", "dev");
            fixture.InstallSimpleApp(layout, "1.1.0", "dev");
            return Path.GetFileName(previous);
        });
        var userFile = Path.Combine(layout.Previous, "user-settings.ini");
        File.WriteAllText(userFile, "fixture");
        using var held = lockedManaged ? File.Open(Path.Combine(layout.Previous, payloadName), FileMode.Open,
            FileAccess.Read, FileShare.None) : null;
        var reader = new PortableUninstall(fixture.Configuration, fixture.Executable, new(true, false), fixture.Account);
        var plan = await Task.Run(() => reader.ReadAppRemoval("fixture", layout.Previous, default));
        var target = Assert.Single(plan.Targets);
        Assert.Null(target.Block);
        Assert.NotNull(target.PreservedPath);
        if (lockedManaged) Assert.Contains(target.Items, item => item.Unavailable && !item.Optional);
        var owner = new MainWindow(new(fixture.Configuration, LauncherConfigSource.Explicit, false),
            new LauncherDashboardViewModel(LauncherEdition.General) { Config = fixture.Settings() }, new(), false);
        owner.Show();
        try
        {
            var dialog = owner.CreateAppRemovalConfirmation(owner, "디지털 트윈 시험 프로젝트", plan).Dialog;
            dialog.Show(owner);
            try
            {
                Find<Expander>(dialog, "app-removal-details").IsExpanded = true;
                dialog.UpdateLayout();
                var texts = dialog.GetVisualDescendants().OfType<TextBlock>().Where(text => text.IsEffectivelyVisible).ToArray();
                Assert.Equal(!lockedManaged, texts.Any(text => text.Text?.Contains(target.PreservedPath!) == true));
                if (lockedManaged) Assert.Contains(texts, text => text.Text?.Contains("원래 위치에 남습니다") == true);
                var preview = Find<TextBlock>(dialog, "app-removal-size").Text!;
                var result = await Task.Run(() => reader.ApplyAppRemoval(plan, includeData: false));
                Assert.Equal(lockedManaged, result.Incomplete);
                var destination = lockedManaged ? layout.Previous : target.PreservedPath!;
                Assert.Contains(result.Remaining, item => item.Path == Path.Combine(destination, Path.GetFileName(userFile)));
                Assert.True(File.Exists(Path.Combine(destination, Path.GetFileName(userFile))));
                Assert.Contains($"남는 항목 {result.Remaining.Length}개", preview);
                var outcome = owner.CreateAppRemovalResult(owner, result);
                outcome.Show(owner);
                try
                {
                    Assert.Contains(outcome.GetVisualDescendants().OfType<TextBlock>(), text =>
                        text.Text?.StartsWith($"남은 항목 {result.Remaining.Length}개", StringComparison.Ordinal) == true);
                }
                finally { outcome.Close(); }
            }
            finally { dialog.Close(); }
        }
        finally { owner.Close(); }
    }

    private static void AssertKeyNavigation(Window dialog, string cancelId, string nextId)
    {
        Assert.True(Find<Button>(dialog, cancelId).IsFocused);
        dialog.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.True(Find<Button>(dialog, nextId).IsFocused);
    }

    private static void CheckSummary(Window dialog, string expanderId, params string[] essentials)
    {
        var expander = Find<Expander>(dialog, expanderId);
        Assert.False(expander.IsExpanded);
        CheckVisibility(dialog, [.. essentials, expanderId]);
        AssertTextFits(dialog);
    }

    private static void AssertScrollableDetails(Window dialog, string expanderId, string path)
    {
        var list = Find<Expander>(dialog, expanderId).GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(list.Viewport.Height >= 40, $"Path list viewport: {list.Viewport.Height} DIP");
        Assert.True(list.Extent.Height > list.Viewport.Height);
        Assert.Contains(list.GetVisualDescendants(), control => control switch
        {
            TextBox box => box.Text?.Contains(path, StringComparison.Ordinal) == true,
            TextBlock text => text.Text == path,
            _ => false
        });
    }

    private static void CheckVisibility(Window dialog, params string[] ids)
    {
        foreach (var id in ids)
        {
            var control = Find<Control>(dialog, id);
            Assert.True(control.IsEffectivelyVisible, id);
            Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(control)), id);
            AssertWidth(dialog, control);
            var point = control.TranslatePoint(default, dialog)!.Value;
            Assert.True(point.Y >= 0 && control.Bounds.Height > 0 &&
                point.Y + control.Bounds.Height <= dialog.ClientSize.Height + 1, id);
            foreach (var scroll in control.GetVisualAncestors().OfType<ScrollViewer>())
                Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 1, id);
        }
    }

    private static void Resize(Window window, int dpi, double width, double height)
    {
        var scale = dpi / 96d;
        typeof(TopLevel).GetMethod("HandleScalingChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [scale]);
        window.SizeToContent = SizeToContent.Manual;
        window.MinWidth = Math.Min(window.MinWidth, width);
        window.MinHeight = Math.Min(window.MinHeight, height);
        window.Width = width;
        window.Height = height;
        typeof(Window).GetMethod("HandleResized", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [new Size(width, height), WindowResizeReason.User]);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Equal(width, window.ClientSize.Width, 1);
        Assert.Equal(height, window.ClientSize.Height, 1);
    }

    private static T Find<T>(Window window, string id) where T : Control => window.GetVisualDescendants().OfType<T>()
        .Single(control => AutomationProperties.GetAutomationId(control) == id);

    private static async Task<Button> WaitForButtonAsync(Window window, string id)
    {
        for (var attempt = 0; attempt < 80; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            var found = window.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(control => AutomationProperties.GetAutomationId(control) == id);
            if (found is not null) return found;
            await Task.Delay(25);
        }
        throw new InvalidOperationException($"Button not shown: {id}");
    }

    private static void AssertWidth(Window window, Control control)
    {
        var position = control.TranslatePoint(default, window)!.Value;
        Assert.True(position.X >= 0 && position.X + control.Bounds.Width <= window.ClientSize.Width + 1);
    }

    private static void AssertTextFits(Window window)
    {
        foreach (var text in window.GetVisualDescendants().OfType<TextBlock>()
            .Where(text => text.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(text.Text)))
            Assert.True(text.TextLayout.Width <= text.Bounds.Width + 1 && text.TextLayout.Height <= text.Bounds.Height + 1,
                $"Text does not fit: {text.Text}");
    }

    private static void Capture(Window window, string name, int dpi, int? width = null, int? height = null)
    {
        if (Environment.GetEnvironmentVariable("UE_DT_APP_REMOVAL_EVIDENCE_DIR") is not { } directory) return;
        var pixelWidth = width is { } w ? w * dpi / 96 : 800;
        var pixelHeight = height is { } h ? h * dpi / 96 : 600;
        using var bitmap = new RenderTargetBitmap(new PixelSize(pixelWidth, pixelHeight), new Vector(dpi, dpi));
        var adorners = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.AdornerLayer>()
            .Where(layer => layer.IsVisible).ToArray();
        foreach (var layer in adorners) layer.IsVisible = false;
        try { bitmap.Render(window); }
        finally { foreach (var layer in adorners) layer.IsVisible = true; }
        bitmap.Save(Path.Combine(directory, $"{name}-{pixelWidth}x{pixelHeight}-{dpi}dpi.png"));
    }
}
