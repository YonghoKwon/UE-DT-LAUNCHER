using System.ComponentModel;
using System.Net;
using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class ProjectCardsTests
{
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SimpleLocationShowsBackupRestoreOnlyWithACurrentInstallation(bool installed)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture { Allowed = ["a"] };
        var config = fixture.Model.Config;
        var simplePath = Path.Combine(Path.GetDirectoryName(config.InstallDir)!, "simple");
        config.PortableInstallLocations = new()
        {
            [PortableInstallLocations.TrackSimpleKey("a", "prod", "stable", "windows-x64")] =
                new(simplePath, Guid.NewGuid().ToString("N"))
        };
        await JsonFiles.WriteAsync(fixture.ConfigPath, config);
        fixture.Backend.RecommendationInstalled = installed;
        fixture.Backend.HasBackup = true;
        await fixture.Refresh();
        var opened = fixture.Window.ShowInstallLocationAsync(fixture.Window);
        await WaitFor(() => fixture.Window.OwnedWindows.Any());
        var dialog = Assert.Single(fixture.Window.OwnedWindows);
        Assert.Equal(installed, dialog.GetLogicalDescendants().OfType<Button>().Any(button => Id(button) == "install-location-rollback"));
        dialog.Close();
        await opened;
    }

    [AvaloniaFact]
    public async Task RetainedAppFileConflictLeavesTheSameInstallActionAvailable()
    {
        using var fixture = new Fixture { Allowed = ["a"] };
        await fixture.Refresh();
        var install = fixture.Find<Button>("primary-action");
        Assert.Equal("설치", AutomationProperties.GetName(install));
        var path = Path.Combine(fixture.Model.Config.InstallDir, "version.txt");
        fixture.Backend.NextInstallationError = new RetainedAppFilesConflict(Path.GetDirectoryName(path)!, [path], 1);
        Click(install);
        await WaitFor(() => fixture.Window.OwnedWindows.Any());
        var conflict = Assert.Single(fixture.Window.OwnedWindows);
        Assert.Contains(conflict.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == path);
        Assert.Contains(conflict.GetLogicalDescendants().OfType<Button>(), button => (button.Content as TextBlock)?.Text == "폴더 열기");
        conflict.Close();
        await WaitFor(() => !fixture.Model.Running);
        install = fixture.Find<Button>("primary-action");
        Assert.True(install.IsEnabled);
        Assert.Equal("설치", AutomationProperties.GetName(install));
        Click(install);
        await WaitFor(() => fixture.Backend.Executions == 2 && !fixture.Model.Running);
        Assert.Equal("실행", AutomationProperties.GetName(fixture.Find<Button>("primary-action")));
    }

    [AvaloniaTheory]
    [InlineData(1120, 740, 1.0)]
    [InlineData(1120, 740, 1.25)]
    [InlineData(1120, 740, 1.5)]
    [InlineData(800, 490, 1.0)]
    [InlineData(800, 490, 1.25)]
    [InlineData(800, 490, 1.5)]
    public async Task CardBottomPaddingAndButtonsFitWithLongNamesAndWrappedStatus(int width, int height, double scaling)
    {
        if (!OperatingSystem.IsWindows()) return;
        const string longName = "디지털 트윈 통합 운영 시험 · 설비 상태와 원격 협업을 확인하는 긴 프로젝트 이름";
        using var fixture = new Fixture { ProjectDisplayName = id => id == "a" ? longName : "프로그램 " + id.ToUpperInvariant() };
        await JsonFiles.WriteAsync(fixture.ConfigPath, fixture.Model.Config);
        typeof(TopLevel).GetMethod("HandleScalingChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(fixture.Window, [scaling]);
        fixture.Window.Width = width;
        fixture.Window.Height = height;
        await fixture.Refresh();
        await WaitFor(() => fixture.Find<TextBlock>("card-storage-a").Text == "설치 안 됨");
        var open = fixture.Find<Button>("card-open-a");
        var face = Assert.IsType<StackPanel>(open.Content);
        var title = face.Children.OfType<TextBlock>().Single(text => text.Text == longName);
        var status = face.Children.OfType<TextBlock>().Single(text => text.Text == "설치 필요");
        status.Text = "설치 필요\n연결을 확인해 주세요.";
        var storage = fixture.Find<TextBlock>("card-storage-a");
        storage.Text = @"12.3 GB · D:\DemoApps\DigitalTwin\Windows\prod\stable\1.0.0\windows-x64";
        fixture.Window.UpdateLayout();
        Assert.Equal(2, status.TextLayout.TextLines.Count);
        Assert.True(title.TextLayout.Height <= title.Bounds.Height + 1);
        Assert.True(storage.TextLayout.Height <= storage.Bounds.Height + 1);
        var gap = open.Bounds.Height - storage.TranslatePoint(default, open)!.Value.Y - storage.Bounds.Height - open.BorderThickness.Bottom;
        Assert.InRange(gap, 7, 10);
        foreach (var id in new[] { "a", "b", "c" })
        {
            var card = fixture.Find<Border>("program-card-" + id);
            var detail = fixture.Find<Button>("card-open-" + id);
            var action = fixture.Find<Button>("card-action-" + id);
            var detailOrigin = detail.TranslatePoint(default, card)!.Value;
            var actionOrigin = action.TranslatePoint(default, card)!.Value;
            Assert.True(detailOrigin.Y + detail.Bounds.Height <= actionOrigin.Y);
            Assert.True(actionOrigin.Y + action.Bounds.Height <= card.Bounds.Height);
            Assert.True(actionOrigin.X >= 0 && actionOrigin.X + action.Bounds.Width <= card.Bounds.Width + 1);
        }
        if (Environment.GetEnvironmentVariable("UE_DT_APP_REMOVAL_CARD_EVIDENCE_DIR") is { } directory)
        {
            var dpi = 96 * scaling;
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Round(width * scaling), (int)Math.Round(height * scaling)),
                new Vector(dpi, dpi));
            bitmap.Render(fixture.Window);
            bitmap.Save(Path.Combine(directory, $"card-{width}x{height}-{dpi:0}dpi.png"));
            File.WriteAllText(Path.Combine(directory, $"card-{width}x{height}-{dpi:0}dpi.txt"), FormattableString.Invariant(
                $"Effective bottom padding: {gap:F2} DIP\nStatus lines: {status.TextLayout.TextLines.Count}\n"));
        }
    }

    [AvaloniaFact]
    public async Task ADelayedProjectCheckCanOpenOnlyOneLocationDialog()
    {
        using var fixture = new Fixture();
        await fixture.Refresh();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Backend.CheckBarriers.Add(4, release);
        var first = fixture.Window.ShowInstallLocationAsync(fixture.Window);
        try
        {
            await WaitFor(() => fixture.Backend.Checks.Count == 4);
            var duplicate = fixture.Window.ShowInstallLocationAsync(fixture.Window);
            await duplicate.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Empty(fixture.Window.OwnedWindows);
            release.TrySetResult();
            await WaitFor(() => fixture.Window.OwnedWindows.Any());
            Assert.Equal("설치 위치", Assert.Single(fixture.Window.OwnedWindows).Title);
        }
        finally
        {
            release.TrySetResult();
            foreach (var dialog in fixture.Window.OwnedWindows.ToArray()) dialog.Close();
            await first.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [AvaloniaFact]
    public async Task LocationReadbackUsesTheCommittedCardsOwnVerifiedStatus()
    {
        using var fixture = new Fixture();
        fixture.Backend.RecommendationInstalled = true;
        await fixture.Refresh();
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        LauncherUiOperationContext Context(string project) => new(false, project, "prod", "stable", platform, "latest", null,
            new(project, "prod", "stable", platform, "1.0.0"));
        Assert.False(await fixture.Window.ConfirmInstallLocationReadbackAsync(Context("c"), installed: true));
        Assert.True(await fixture.Window.ConfirmInstallLocationReadbackAsync(Context("a"), installed: true));
    }

    [AvaloniaFact]
    public async Task StatusCheckRetriesTheMovedOlderReleaseUntilItsReadbackSucceeds()
    {
        using var fixture = new Fixture { RecommendedVersion = "2.0.0" };
        fixture.Backend.RecommendationInstalled = true;
        await JsonFiles.WriteAsync(fixture.ConfigPath, fixture.Model.Config);
        await fixture.Refresh();
        var platform = OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        var moved = new ReleaseSelection("a", "prod", "stable", platform, "1.0.0");
        var context = new LauncherUiOperationContext(false, "a", "prod", "stable", platform, "exact", moved.Version, moved);
        fixture.Backend.DeniedReadback = moved;
        fixture.Window.RecordCommittedInstallLocation(fixture.ConfigPath, context, installed: true, "설치 위치를 저장했습니다.");

        await fixture.Refresh();
        Assert.Contains(fixture.Texts(), text => text.Contains("상태 확인을 눌러 다시 확인", StringComparison.Ordinal));
        Assert.Equal(1, fixture.Backend.CheckedSelections.Count(selection => selection == moved));

        fixture.Backend.DeniedReadback = null;
        await fixture.Refresh();
        Assert.DoesNotContain(fixture.Texts(), text => text.Contains("상태 확인을 눌러 다시 확인", StringComparison.Ordinal));
        Assert.Equal(2, fixture.Backend.CheckedSelections.Count(selection => selection == moved));
        var followUp = typeof(MainWindow).GetField("_readOnlyRecoveryFollowUp",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(fixture.Window);
        Assert.Equal(false, followUp);
    }

    [AvaloniaFact]
    public async Task RelocationResumeFollowUpWaitsForTheResumedReleaseInsteadOfTheRecommendation()
    {
        using var fixture = new Fixture { Allowed = ["a"], RecommendedVersion = "1.1.0" };
        fixture.Backend.RecommendationInstalled = true;
        await fixture.Refresh();
        var recommended = Assert.IsType<ReleaseSelection>(Assert.Single(fixture.Backend.CheckedSelections));
        var resumed = recommended with { Version = "1.0.0" };
        var error = new AgentOperationException("file-access-denied", "resume-support-fixture", "Synthetic follow-up failure");
        var notice = fixture.Window.RecordRelocationResumeFollowUp(resumed, new("Inspection", error));
        Assert.Contains("1.0.0", notice);
        Assert.Contains("지원 ID: resume-support-fixture", notice);
        var followUp = typeof(MainWindow).GetField("_readOnlyRecoveryFollowUp",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        fixture.Backend.CheckedSelections.Clear();
        fixture.Backend.ReturnedReadback = recommended;
        await fixture.Refresh();
        Assert.Equal(resumed, Assert.Single(fixture.Backend.CheckedSelections));
        Assert.Equal(true, followUp.GetValue(fixture.Window));
        Assert.Contains(fixture.Texts(), text => text.Contains("지원 ID: resume-support-fixture", StringComparison.Ordinal));

        fixture.Backend.ReturnedReadback = null;
        fixture.Backend.DeniedReadback = resumed;
        await fixture.Refresh();
        Assert.Equal(true, followUp.GetValue(fixture.Window));
        Assert.Equal(new[] { resumed, resumed }, fixture.Backend.CheckedSelections);

        fixture.Backend.DeniedReadback = null;
        await fixture.Refresh();
        Assert.Equal(new[] { resumed, resumed, resumed }, fixture.Backend.CheckedSelections);
        Assert.Equal(false, followUp.GetValue(fixture.Window));
        Assert.DoesNotContain(fixture.Texts(), text => text.Contains("지원 ID: resume-support-fixture", StringComparison.Ordinal));
        Assert.Equal(0, fixture.Backend.Executions);
    }

    [AvaloniaFact]
    public async Task DamagedRelocationResumeOffersExplicitRepairForTheResumedRelease()
    {
        using var fixture = new Fixture { Allowed = ["a"], RecommendedVersion = "1.1.0" };
        fixture.Backend.RecommendationInstalled = true;
        await fixture.Refresh();
        var recommended = Assert.IsType<ReleaseSelection>(Assert.Single(fixture.Backend.CheckedSelections));
        var resumed = recommended with { Version = "1.0.0" };
        fixture.Backend.CheckedSelections.Clear();
        fixture.Backend.DamagedReadback = resumed;
        fixture.Window.RecordRelocationResumeFollowUp(resumed, null);
        await fixture.Refresh();

        Assert.Contains(fixture.Texts(), text => text.Contains("1.0.0 복구 필요", StringComparison.Ordinal));
        Assert.Equal("1.0.0 파일 복구", AutomationProperties.GetName(fixture.Find<Button>("relocation-resume-repair")));
        Assert.Equal(0, fixture.Backend.Executions);

        fixture.Backend.DeniedReadback = resumed;
        var checks = fixture.Backend.Checks.Count;
        Click(fixture.Find<Button>("relocation-resume-repair"));
        await WaitFor(() => fixture.Backend.Checks.Count > checks && !fixture.Model.Running);
        Assert.Empty(fixture.Window.OwnedWindows);
        Assert.Equal(0, fixture.Backend.Executions);

        fixture.Backend.DeniedReadback = null;
        Click(fixture.Find<Button>("relocation-resume-repair"));
        await WaitFor(() => fixture.Window.OwnedWindows.Any());
        var cancel = Assert.Single(fixture.Window.OwnedWindows);
        Assert.Contains(cancel.GetLogicalDescendants().OfType<TextBlock>(), text => text.Text == "1.0.0");
        Click(cancel.GetLogicalDescendants().OfType<Button>().Single(button => Id(button) == "dialog-cancel"));
        await WaitFor(() => !fixture.Model.Running);
        Assert.Equal(0, fixture.Backend.Executions);

        Click(fixture.Find<Button>("relocation-resume-repair"));
        await WaitFor(() => fixture.Window.OwnedWindows.Any());
        var confirm = Assert.Single(fixture.Window.OwnedWindows);
        Click(confirm.GetLogicalDescendants().OfType<Button>().Single(button => Id(button) == "dialog-confirm"));
        await WaitFor(() => fixture.Backend.Executions == 1 && !fixture.Model.Running);
        Assert.Equal(resumed, fixture.Backend.ExecutedSelection);
        Assert.True(fixture.Backend.ExecutedRepair);
        Assert.All(fixture.Backend.CheckedSelections, selection => Assert.Equal(resumed, selection));
        Assert.DoesNotContain(fixture.Controls(), control => Id(control) == "relocation-resume-repair");
    }

    [AvaloniaFact]
    public async Task TrayRestoresCardImagesWithoutRecheckingProjectStatus()
    {
        using var fixture = new Fixture();
        fixture.AddThumbnail();
        var session = fixture.Window;
        Window? presentation = session;
        session.EnableTray((_, _, _) => Task.FromResult(fixture.Model.Catalog));
        session.EnablePresentationRelease(window => presentation = window, () => { });
        try
        {
            await fixture.Refresh();
            await WaitFor(() => CardImages(session).Length == 1);
            var before = CardImages(session).Single();
            var checks = fixture.Backend.Checks.ToArray();
            session.Close();
            Assert.Empty(CardImages(session));
            Assert.True(session.OpenFromTray());
            Assert.NotNull(presentation);
            await WaitFor(() => CardImages(presentation).Length == 1);
            Assert.NotSame(before, CardImages(presentation).Single());
            Assert.Equal(checks, fixture.Backend.Checks);
        }
        finally { await session.ExitFromTrayAsync(); }
    }

    private static Avalonia.Media.IImage?[] CardImages(Window window) =>
        window.GetLogicalDescendants().OfType<Image>().Where(image => image.GetLogicalAncestors().OfType<Border>()
            .Any(card => Id(card)?.StartsWith("program-card-", StringComparison.Ordinal) == true))
            .Select(image => image.Source).ToArray();

    [AvaloniaFact]
    public async Task ExplicitCardRefreshRetriesAThumbnailThatWasMissing()
    {
        using var fixture = new Fixture();
        fixture.AddThumbnail(available: false);
        await fixture.Refresh();
        await WaitFor(() => CardImageCache(fixture.Window).ContainsKey("a"));
        Assert.Empty(CardImages(fixture.Window));

        fixture.WriteThumbnail();
        await fixture.Refresh();
        await WaitFor(() => CardImages(fixture.Window).Length == 1);
    }

    [AvaloniaFact]
    public async Task DuplicateProjectIdsLoadOnlyTheDisplayedRowsThumbnail()
    {
        using var fixture = new Fixture();
        fixture.AddThumbnail();
        await fixture.Refresh();
        await WaitFor(() => CardImageCache(fixture.Window).ContainsKey("a"));
        var path = CardImageCache(fixture.Window)["a"].Path;
        fixture.Model.Config.Projects.Add(new()
        {
            ProjectId = "a", DisplayName = "zz-duplicate", ThumbnailPath = path + ".png", SortOrder = int.MaxValue
        });
        var build = typeof(MainWindow).GetMethod("Build", BindingFlags.Instance | BindingFlags.NonPublic)!;
        CardImageCache(fixture.Window).Clear();
        build.Invoke(fixture.Window, null);
        var loading = typeof(MainWindow).GetField("_loadingProjectCardImages", BindingFlags.Instance | BindingFlags.NonPublic)!;
        await WaitFor(() => Equals(loading.GetValue(fixture.Window), false));
        Assert.Equal(path, CardImageCache(fixture.Window)["a"].Path);
    }

    private static Dictionary<string, (string? Path, Avalonia.Media.Imaging.Bitmap? Bitmap)> CardImageCache(MainWindow window) =>
        (Dictionary<string, (string?, Avalonia.Media.Imaging.Bitmap?)>)typeof(MainWindow)
            .GetField("_projectCardImages", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task StartupUsesAuthorizedProjectCount(int count)
    {
        using var fixture = new Fixture();
        fixture.Allowed = new[] { "a", "b", "c" }.Take(count).ToArray();
        await fixture.Refresh();

        Assert.Equal(count < 2 ? 0 : count, fixture.Cards().Length);
        Assert.Equal(count == 0, fixture.Texts().Contains("이 PC에서 받을 수 있는 프로그램이 없습니다"));
        Assert.Equal(count == 1, fixture.Controls().Any(control => Id(control) == "project-install-status"));
        Assert.Equal(fixture.Allowed, fixture.Backend.Checks);
        Assert.Equal(0, fixture.Backend.Executions);
    }

    [AvaloniaFact]
    public async Task EachCardChecksIndependentlyAndOnlyShowsAvailableData()
    {
        using var fixture = new Fixture();
        fixture.Backend.FirstCheck = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = fixture.Refresh();
        await WaitFor(() => fixture.Backend.Checks.Count == 1);
        Assert.Equal(new[] { "a" }, fixture.Backend.Checks);
        Assert.All(fixture.Cards(), card => Assert.EndsWith(" — 상태 확인 중", AutomationProperties.GetName(card)));
        fixture.Backend.FirstCheck.SetResult();
        await refresh;

        Assert.Equal(new[] { "프로그램 A — 설치 필요", "프로그램 B — 최신 상태", "프로그램 C — 오류" },
            fixture.Cards().Select(AutomationProperties.GetName));
        Assert.Equal(1, fixture.Backend.PeakChecks);
        Assert.Equal(new[] { "설치", "실행", "설치 상태 다시 확인" },
            new[] { "a", "b", "c" }.Select(id => AutomationProperties.GetName(fixture.Find<Button>("card-action-" + id))));
        Assert.Contains(fixture.Texts(), value => value.Contains("권한"));
        Assert.DoesNotContain(fixture.Texts(), value => new[] { "공개일", "패키지 크기", "업데이트 크기", "미승격",
            "회수 원인", "설치 목록", "사용량", "서버 주소", "서비스 버전", "secret-marker" }.Any(value.Contains));
        Click(fixture.Find<Button>("card-action-c"));
        await WaitFor(() => fixture.Backend.Checks.Count == 6 && !fixture.Model.Running);
        Assert.Equal(0, fixture.Backend.Executions);
    }

    [AvaloniaTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CatalogRefreshCanBeCancelledOrClosedWhileItWaits(bool cached, bool close)
    {
        using var fixture = new Fixture();
        if (cached) await fixture.Refresh();
        var loading = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.BeforeCatalogLoad = token =>
        {
            loading.SetResult(token);
            return Task.Delay(Timeout.Infinite, token);
        };
        var refresh = fixture.Refresh();
        var catalogToken = await loading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        const string retryMessage = "서버가 잠시 바쁩니다. 약 2초 뒤 목록을 다시 확인합니다.";
        typeof(MainWindow).GetMethod("EngineProgress", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(fixture.Window, [new LauncherProgress(CatalogResolver.BusyWaitStage, retryMessage)]);
        Assert.Equal(retryMessage, fixture.Find<TextBlock>("operation-status").Text);
        if (close) fixture.Window.Close();
        else
        {
            var cancel = fixture.Find<Button>("cancel-operation");
            Assert.True(cancel.IsEffectivelyVisible && cancel.IsEnabled);
            Click(cancel);
        }
        await refresh.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(catalogToken.IsCancellationRequested);
        if (!close)
        {
            Assert.Equal(cached ? 3 : 0, fixture.Cards().Length);
            Assert.DoesNotContain(fixture.Controls(), control => Id(control) == "cancel-operation" && control.IsEffectivelyVisible);
        }
        Assert.Equal(0, fixture.Backend.Executions);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CatalogFailureOffersReadOnlyRecoveryAndOnlyRetainsPreviouslyAuthorizedResults(bool cached)
    {
        using var fixture = new Fixture();
        if (cached) await fixture.Refresh();
        fixture.BeforeCatalogLoad = _ => throw new HttpRequestException("offline");
        await fixture.Refresh();
        var errorId = cached ? "card-catalog-error" : "deployment-catalog-error";
        Assert.True(fixture.Find<Border>(errorId).IsVisible);
        Assert.Equal(cached ? 3 : 0, fixture.Cards().Length);
        Assert.Equal(cached, fixture.Texts().Any(text => text.StartsWith("이전 확인 결과", StringComparison.Ordinal)));
        Assert.DoesNotContain(fixture.Controls(), control => Id(control) == "deployment-empty" && control.IsEffectivelyVisible);
        if (cached)
        {
            var search = fixture.Find<TextBox>("card-search");
            search.Text = "검색 불일치";
            Dispatcher.UIThread.RunJobs();
            Assert.False(fixture.Find<Border>("card-search-empty").IsVisible);
            Assert.Empty(fixture.Cards());
            search.Text = "";
            Dispatcher.UIThread.RunJobs();
            Assert.False(fixture.Find<Button>("card-action-a").IsEnabled);
            Click(fixture.Find<Button>("card-action-a"));
        }
        Assert.Equal(0, fixture.Backend.Executions);
        Assert.Equal(0, fixture.Backend.Launches);
        Assert.True(fixture.Find<Button>("catalog-diagnosis").IsEnabled);
        fixture.BeforeCatalogLoad = null;
        Click(fixture.Find<Button>("catalog-retry"));
        await WaitFor(() => fixture.Backend.Checks.Count == (cached ? 6 : 3) && !fixture.Model.Running);
        Assert.Equal(3, fixture.Cards().Length);
        Assert.False(fixture.Find<Border>("card-catalog-error").IsVisible);
        Assert.True(fixture.Find<Button>("card-action-a").IsEnabled);
        Assert.Equal(0, fixture.Backend.Executions);
        Assert.Equal(0, fixture.Backend.Launches);
    }

    [AvaloniaFact]
    public async Task InstallClickAfterInstallationAppearsReturnsFocusWithoutExecuting()
    {
        using var fixture = new Fixture();
        await fixture.Refresh();
        Assert.Equal("설치", AutomationProperties.GetName(fixture.Find<Button>("card-action-a")));
        fixture.Backend.RecommendationInstalled = true;
        Click(fixture.Find<Button>("card-action-a"));
        await WaitFor(() => !fixture.Model.Running);
        Assert.Equal("실행", AutomationProperties.GetName(fixture.Find<Button>("card-action-a")));
        Assert.True(fixture.Find<TextBlock>("card-change-a").IsEffectivelyVisible);
        Assert.True(fixture.Find<Button>("card-open-a").IsFocused);
        Assert.Equal(0, fixture.Backend.Executions);
        Assert.Equal(0, fixture.Backend.Launches);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstallationBlocksOtherCardsAndStopsBeforeExplicitLaunch(bool managed)
    {
        using var fixture = new Fixture(managed);
        fixture.Backend.CompleteExecution = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await fixture.Refresh();
        Click(fixture.Find<Button>("card-action-a"));
        await WaitFor(() => fixture.Backend.Executions == 1);
        Assert.Equal("a", fixture.Backend.ExecutedProject);
        Assert.False(fixture.Find<Button>("card-action-b").IsEnabled);
        Assert.Contains("다른 프로그램", fixture.Find<TextBlock>("card-busy-guidance").Text);
        Click(fixture.Find<Button>("card-action-b"));
        Assert.Equal(1, fixture.Backend.Executions);
        fixture.Backend.CompleteExecution.SetResult();
        await WaitFor(() => !fixture.Model.Running);
        Assert.True(fixture.Find<Button>("card-action-b").IsEnabled);
        Assert.True(fixture.Find<Button>("card-action-a").IsEnabled);
        Assert.Equal("실행", AutomationProperties.GetName(fixture.Find<Button>("card-action-a")));
        Assert.Equal(0, fixture.Backend.Launches);
        Click(fixture.Find<Button>("card-action-a"));
        await WaitFor(() => fixture.Backend.Launches == 1 && !fixture.Model.Running);
        Assert.Equal(1, fixture.Backend.Executions);
        Assert.Equal(fixture.Backend.ExecutedSelection, fixture.Backend.LaunchedSelection);
        Assert.Equal("프로그램 A — 실행 중", AutomationProperties.GetName(fixture.Find<Border>("program-card-a")));
    }

    [AvaloniaFact]
    public async Task MissedLaunchObservationShowsAWarningOnTheProjectCards()
    {
        using var fixture = new Fixture();
        fixture.Backend.LaunchWarning = new RuntimeLaunchWarning(Guid.NewGuid().ToString("N"), null);
        await fixture.Refresh();
        Assert.Equal("실행", AutomationProperties.GetName(fixture.Find<Button>("card-action-b")));
        Click(fixture.Find<Button>("card-action-b"));
        await WaitFor(() => fixture.Backend.Launches == 1 && !fixture.Model.Running);
        var notice = fixture.Find<TextBlock>("card-permission-notice");
        Assert.True(notice.IsEffectivelyVisible);
        Assert.Contains("시작됨(확인 지연)", notice.Text);
        Assert.DoesNotContain(fixture.Texts(), line => line.Contains("실행 실패"));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaunchClickRechecksRecommendationBeforeStartingAnyProcess(bool managed)
    {
        using var fixture = new Fixture(managed);
        await fixture.Refresh();
        Assert.Equal("실행", AutomationProperties.GetName(fixture.Find<Button>("card-action-b")));
        fixture.RecommendedVersion = "2.0.0";
        Click(fixture.Find<Button>("card-action-b"));
        await WaitFor(() => !fixture.Model.Running);
        Assert.Equal(0, fixture.Backend.Executions);
        Assert.Equal(0, fixture.Backend.Launches);
        Assert.Contains(fixture.Model.Catalog.Releases, release => release.Version == "2.0.0");
        Assert.True(fixture.Find<TextBlock>("card-change-b").IsEffectivelyVisible);
        Assert.True(fixture.Find<Button>("card-open-b").IsFocused);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaunchClickStopsWhenTheSameSelectionNowNeedsARecommendationNotice(bool managed)
    {
        using var fixture = new Fixture(managed);
        await fixture.Refresh();
        Assert.Equal("실행", AutomationProperties.GetName(fixture.Find<Button>("card-action-b")));

        fixture.Backend.LastActiveVersion = "2.0.0";
        Click(fixture.Find<Button>("card-action-b"));
        await WaitFor(() => !fixture.Model.Running);

        Assert.Equal("1.0.0", fixture.Model.ProjectStatus?.InstalledVersion);
        Assert.Equal("2.0.0", Assert.Single(fixture.Backend.RuntimeReads).Version);
        Assert.Equal("권장 버전 변경 안내", AutomationProperties.GetName(fixture.Find<Button>("card-action-b")));
        Assert.True(fixture.Find<TextBlock>("card-change-b").IsEffectivelyVisible);
        Assert.True(fixture.Find<Button>("card-open-b").IsFocused);
        Assert.Equal(0, fixture.Backend.Executions);
        Assert.Equal(0, fixture.Backend.Launches);
    }

    [AvaloniaTheory]
    [InlineData(false, "최신 배포 버전", "권장 버전")]
    [InlineData(true, "권장 버전", "최신 배포 버전")]
    public async Task DetailOnlyLabelsMarkedVersionsAsRecommended(bool marked, string expected, string excluded)
    {
        using var fixture = new Fixture { Allowed = ["a"], MarksRecommendedVersion = marked };
        await fixture.Refresh();
        Assert.Contains(expected, fixture.Texts());
        Assert.DoesNotContain(excluded, fixture.Texts());
        Assert.Contains("1.0.0", fixture.Texts());
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DetailUpdateGivesTheUserASeparateLaunchButton(bool managed)
    {
        using var fixture = new Fixture(managed) { Allowed = ["a"] };
        fixture.Backend.PreviousVersion = "0.9.0";
        await fixture.Refresh();
        Assert.Equal("업데이트", AutomationProperties.GetName(fixture.Find<Button>("primary-action")));

        Click(fixture.Find<Button>("primary-action"));
        await WaitFor(() => fixture.Backend.Executions == 1 && !fixture.Model.Running);
        Assert.Equal("실행", AutomationProperties.GetName(fixture.Find<Button>("primary-action")));
        Assert.Equal(0, fixture.Backend.Launches);

        Click(fixture.Find<Button>("primary-action"));
        await WaitFor(() => fixture.Backend.Launches == 1 && !fixture.Model.Running);
        Assert.Equal(1, fixture.Backend.Executions);
        Assert.Equal(fixture.Backend.ExecutedSelection, fixture.Backend.LaunchedSelection);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaunchClickAfterLocalInstallationDisappearsOnlyRefreshesButtons(bool managed)
    {
        using var fixture = new Fixture(managed) { Allowed = ["a"] };
        fixture.Backend.RecommendationInstalled = true;
        await fixture.Refresh();
        Assert.Equal("실행", AutomationProperties.GetName(fixture.Find<Button>("primary-action")));
        fixture.Backend.RecommendationInstalled = false;

        Click(fixture.Find<Button>("primary-action"));
        await WaitFor(() => !fixture.Model.Running);
        Assert.Equal("설치", AutomationProperties.GetName(fixture.Find<Button>("primary-action")));
        Assert.Equal(0, fixture.Backend.Executions);
        Assert.Equal(0, fixture.Backend.Launches);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingExplicitLaunchCancelsTheCatalogReadWithoutAnyMutation(bool managed)
    {
        using var fixture = new Fixture(managed) { Allowed = ["a"] };
        fixture.Backend.RecommendationInstalled = true;
        await fixture.Refresh();
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken catalogToken = default;
        fixture.BeforeCatalogLoad = token =>
        {
            catalogToken = token;
            loading.TrySetResult();
            return Task.Delay(Timeout.Infinite, token);
        };

        Click(fixture.Find<Button>("primary-action"));
        await loading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Click(fixture.Find<Button>("cancel-operation"));
        await WaitFor(() => !fixture.Model.Running);
        Assert.True(catalogToken.IsCancellationRequested);
        Assert.Equal(0, fixture.Backend.Executions);
        Assert.Equal(0, fixture.Backend.Launches);
    }

    [AvaloniaTheory]
    [InlineData(RuntimeState.Running, "실행 중")]
    [InlineData(RuntimeState.LaunchPending, "실행 상태 확인 필요")]
    [InlineData(RuntimeState.Unknown, "실행 상태 확인 필요")]
    [InlineData(null, "실행 상태 확인 필요")]
    public async Task RuntimeUncertaintyDisablesOnlyItsCard(RuntimeState? state, string label)
    {
        using var fixture = new Fixture();
        fixture.Backend.Runtime = state is { } observed ? new(observed, "fixture", "fixture") : null;
        await fixture.Refresh();
        Assert.False(fixture.Find<Button>("card-action-a").IsEnabled);
        Assert.True(fixture.Find<Button>("card-action-b").IsEnabled);
        Assert.Equal("프로그램 A — " + label, AutomationProperties.GetName(fixture.Find<Border>("program-card-a")));
    }

    [AvaloniaFact]
    public async Task NavigationKeepsSelectionAndRefreshRemovesRevokedProject()
    {
        using var fixture = new Fixture();
        await fixture.Refresh();
        Click(fixture.Find<Button>("card-open-b"));
        await WaitFor(() => !fixture.Model.Running);
        Assert.Equal("b", fixture.Model.SelectedProject.ProjectId);
        Assert.Equal("최신 상태", fixture.Find<TextBlock>("project-install-status").Text);
        Assert.Empty(fixture.Cards());
        Click(fixture.Find<Button>("project-cards-back"));
        await fixture.Refresh();
        Assert.Equal("b", fixture.Model.SelectedProject.ProjectId);
        Assert.Equal(3, fixture.Cards().Length);

        var search = fixture.Find<TextBox>("card-search");
        search.Text = "프로그램 A";
        Dispatcher.UIThread.RunJobs();
        Assert.Single(fixture.Cards());
        Assert.Equal("b", fixture.Model.SelectedProject.ProjectId);
        search.Text = "없음";
        Dispatcher.UIThread.RunJobs();
        Assert.True(fixture.Find<Border>("card-search-empty").IsVisible);
        Assert.Empty(fixture.Cards());
        Click(fixture.Find<Button>("card-clear-search"));
        Assert.Equal("", search.Text);
        Dispatcher.UIThread.RunJobs();
        Click(fixture.Find<Button>("card-open-b"));
        await WaitFor(() => !fixture.Model.Running);
        fixture.Allowed = ["a", "c"];
        await fixture.Refresh();
        Assert.Equal(2, fixture.Cards().Length);
        Assert.Equal("a", fixture.Model.SelectedProject.ProjectId);
        Assert.Equal("받을 수 있는 프로그램 목록이 변경되었습니다.", fixture.Find<TextBlock>("card-permission-notice").Text);
        Assert.DoesNotContain(fixture.Controls(), control => Id(control) == "program-card-b");
        Assert.Equal(0, fixture.Backend.Executions);
    }

    [AvaloniaFact]
    public async Task ArrowsTabAndEnterReachCardsAndActions()
    {
        using var fixture = new Fixture();
        await fixture.Refresh();
        fixture.Window.Activate();
        Assert.True(fixture.Find<Button>("card-open-a").Focus());
        Press(fixture.Window, PhysicalKey.ArrowRight);
        Assert.True(fixture.Find<Button>("card-open-b").IsFocused);
        Assert.Equal("프로그램 B — 최신 상태 · 상세 보기", AutomationProperties.GetName(fixture.Find<Button>("card-open-b")));
        Press(fixture.Window, PhysicalKey.Tab);
        Assert.True(fixture.Find<Button>("card-action-b").IsFocused);
        Assert.True(fixture.Find<Button>("card-open-b").Focus());
        Press(fixture.Window, PhysicalKey.Enter);
        await WaitFor(() => !fixture.Model.Running);
        Assert.Equal("b", fixture.Model.SelectedProject.ProjectId);
        Assert.True(fixture.Find<Button>("project-cards-back").IsFocused);
        Assert.Equal(0, fixture.Backend.Executions);
    }

    [AvaloniaFact]
    public async Task DetailF6ChecksOnlyTheSelectedProject()
    {
        using var fixture = new Fixture();
        await fixture.Refresh();
        Click(fixture.Find<Button>("card-open-b"));
        await WaitFor(() => !fixture.Model.Running);
        fixture.Backend.Checks.Clear();
        fixture.Window.Activate();
        Assert.True(fixture.Find<Button>("status-check").Focus());
        Press(fixture.Window, PhysicalKey.F6);
        await WaitFor(() => fixture.Backend.Checks.Count > 0 && !fixture.Model.Running);
        Assert.Equal(new[] { "b" }, fixture.Backend.Checks);
        Assert.Empty(fixture.Cards());
    }

    [AvaloniaFact]
    public async Task SequentialResultsCreateOneCardPerProjectAndUpdateTheExistingCard()
    {
        using var fixture = new Fixture();
        for (var i = 1; i <= 3; i++)
            fixture.Backend.CheckBarriers[i] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var created = new HashSet<Border>(ReferenceEqualityComparer.Instance);
        var refresh = fixture.Initialize();
        await WaitFor(() => fixture.Backend.Checks.Count == 1);
        var layout = fixture.Window.Content;
        for (var i = 1; i <= 3; i++)
        {
            created.UnionWith(fixture.Cards());
            fixture.Backend.CheckBarriers[i].SetResult();
            var next = i + 1;
            if (i < 3) await WaitFor(() => fixture.Backend.Checks.Count == next);
            Assert.Same(layout, fixture.Window.Content);
        }
        await refresh;
        Assert.Same(layout, fixture.Window.Content);
        created.UnionWith(fixture.Cards());
        Assert.Equal(3, created.Count);
        var initialCards = fixture.Cards();

        fixture.Backend.Runtime = new(RuntimeState.Running, "fixture", "fixture");
        await fixture.Refresh();
        created.UnionWith(fixture.Cards());
        Assert.Equal(3, created.Count);
        Assert.Equal(initialCards, fixture.Cards());
        Assert.Equal("프로그램 A — 실행 중", AutomationProperties.GetName(initialCards[0]));
    }

    [AvaloniaFact]
    public async Task VerticalArrowsFollowWrappedRowsAfterSameBucketResize()
    {
        using var fixture = new Fixture();
        fixture.Window.Width = 1060;
        Dispatcher.UIThread.RunJobs();
        await fixture.Refresh();
        fixture.Window.Activate();
        var cards = fixture.Cards();
        Assert.Equal(cards[0].Bounds.Top, cards[2].Bounds.Top);

        fixture.Window.Width = 960;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(cards, fixture.Cards());
        Assert.Equal(cards[0].Bounds.Top, cards[1].Bounds.Top);
        Assert.True(cards[2].Bounds.Top > cards[0].Bounds.Top);
        Assert.True(fixture.Find<Button>("card-open-a").Focus());
        Press(fixture.Window, PhysicalKey.ArrowDown);
        Assert.True(fixture.Find<Button>("card-open-c").IsFocused);
        Press(fixture.Window, PhysicalKey.ArrowUp);
        Assert.True(fixture.Find<Button>("card-open-a").IsFocused);
    }

    [AvaloniaFact]
    public async Task NarrowIdleCardViewKeepsTheServiceStatusInTheHeader()
    {
        using var fixture = new Fixture();
        fixture.Window.Width = 750;
        Dispatcher.UIThread.RunJobs();
        await fixture.Refresh();
        var service = fixture.Find<TextBlock>("service-status");
        Assert.True(service.IsEffectivelyVisible);
        var header = fixture.Find<Image>("launcher-mark").GetLogicalAncestors().OfType<Grid>().First();
        Assert.Contains(header, service.GetLogicalAncestors());
    }

    [AvaloniaFact]
    public async Task NarrowCardsUseOneColumnAndSearchAndRefreshHaveKeyboardShortcuts()
    {
        using var fixture = new Fixture();
        fixture.Window.Width = 680;
        Dispatcher.UIThread.RunJobs();
        await fixture.Refresh();
        fixture.Window.Activate();
        var cards = fixture.Cards();
        Assert.Single(cards.Select(card => card.Bounds.X).Distinct());
        Assert.True(cards[0].Bounds.Top < cards[1].Bounds.Top);
        Assert.True(cards[1].Bounds.Top < cards[2].Bounds.Top);
        Assert.True(fixture.Find<Button>("card-open-a").Focus());
        Press(fixture.Window, PhysicalKey.ArrowDown);
        Assert.True(fixture.Find<Button>("card-open-b").IsFocused);
        fixture.Window.KeyPressQwerty(PhysicalKey.F, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();
        Assert.True(fixture.Find<TextBox>("card-search").IsFocused);
        Press(fixture.Window, PhysicalKey.F6);
        await WaitFor(() => fixture.Backend.Checks.Count == 6 && !fixture.Model.Running);
        Assert.Equal(0, fixture.Backend.Executions);
        Assert.Equal(0, fixture.Backend.Launches);
    }

    [AvaloniaFact]
    public async Task CancelledCardShowsTheOperationOutcomeAndOffersAReadOnlyCheck()
    {
        using var fixture = new Fixture();
        fixture.Backend.CompleteExecution = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await fixture.Refresh();
        Click(fixture.Find<Button>("card-action-a"));
        await WaitFor(() => fixture.Backend.Executions == 1);
        Click(fixture.Find<Button>("cancel-operation"));
        await WaitFor(() => !fixture.Model.Running);

        Assert.Equal("프로그램 A — 작업 중단 · 상세 보기", AutomationProperties.GetName(fixture.Find<Button>("card-open-a")));
        Assert.Contains("작업을 중단했습니다. 설치 상태를 다시 확인해 주세요.", fixture.Texts());
        Assert.Equal("설치 상태 다시 확인", AutomationProperties.GetName(fixture.Find<Button>("card-action-a")));

        var beforeRefresh = fixture.Backend.Checks.Count;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnRunningChanged(object? sender, PropertyChangedEventArgs args)
        {
            // Catalog refresh also becomes idle, before the card status checks start.
            if (args.PropertyName == nameof(LauncherDashboardViewModel.Running) && !fixture.Model.Running &&
                fixture.Backend.Checks.Count > beforeRefresh)
                completed.TrySetResult();
        }

        fixture.Model.PropertyChanged += OnRunningChanged;
        try
        {
            Click(fixture.Find<Button>("card-action-a"));
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { fixture.Model.PropertyChanged -= OnRunningChanged; }

        Assert.Equal(new[] { "a", "b", "c", "a", "a", "b", "c" }, fixture.Backend.Checks);
        Assert.False(fixture.Model.Running);
        Assert.Equal(1, fixture.Backend.Executions);
    }

    [AvaloniaTheory]
    [InlineData(false, RuntimeState.Quiescent, true, "다운로드와 설치")]
    [InlineData(true, RuntimeState.Quiescent, true, "실행 버튼")]
    [InlineData(false, RuntimeState.Running, false, "프로그램이 실행 중")]
    [InlineData(false, RuntimeState.LaunchPending, false, "실행 상태를 확인")]
    [InlineData(false, RuntimeState.Unknown, false, "실행 상태를 확인")]
    [InlineData(false, null, false, "실행 상태를 확인")]
    public async Task RecommendationDialogUsesTargetStatusAndChecksPreviousRuntime(
        bool installed, RuntimeState? runtime, bool enabled, string message)
    {
        using var fixture = new Fixture { Allowed = ["a"] };
        fixture.Backend.PreviousVersion = "2.0.0";
        fixture.Backend.RecommendationInstalled = installed;
        fixture.Backend.PreviousRuntime = runtime is { } state ? new(state, "fixture", "fixture") : null;
        await fixture.Refresh();

        var dialog = Assert.Single(fixture.Window.OwnedWindows);
        var accept = dialog.GetLogicalDescendants().OfType<Button>().Single(control => Id(control) == "recommendation-change");
        Assert.Equal(enabled, accept.IsEnabled);
        Assert.Equal("1.0.0로 변경", AutomationProperties.GetName(accept));
        var text = dialog.GetLogicalDescendants().OfType<TextBlock>().Select(block => block.Text ?? "").ToArray();
        Assert.Contains("프로그램 A의 권장 버전이 1.0.0으로 바뀌었습니다.", text);
        Assert.Contains("이 PC에 이전에 설치한 버전은 2.0.0입니다.", text);
        Assert.Contains(text, value => value.Contains(message));
        Assert.DoesNotContain(text.Concat(fixture.Texts()), value => new[] { "공개일", "패키지 크기", "업데이트 크기",
            "미승격", "회수 원인", "관리자가 되돌", "설치 목록", "사용량", "서버 주소", "서비스 버전", "마지막으로 쓴", "사용자 데이터" }.Any(value.Contains));
        Assert.True(fixture.Find<TextBlock>("recommendation-badge").IsVisible);
        Assert.Equal(0, fixture.Backend.Executions);
        Assert.Equal(new[] { "a" }, fixture.Backend.Checks);
        Assert.Equal("2.0.0", Assert.Single(fixture.Backend.RuntimeReads).Version);
        Click(accept);
        await WaitFor(() => !fixture.Model.Running);
        Assert.Equal(enabled && !installed ? 1 : 0, fixture.Backend.Executions);
        Assert.Equal(0, fixture.Backend.Launches);
        if (enabled && !installed)
        {
            Assert.Equal("1.0.0", fixture.Backend.ExecutedSelection?.Version);
            Assert.Equal("latest", fixture.Model.Config.VersionPolicy);
        }
    }

    [AvaloniaFact]
    public async Task LaterKeepsBothBadgesAndEachRecommendationOpensOnce()
    {
        using var fixture = new Fixture { Allowed = ["a", "b"] };
        fixture.Backend.PreviousVersion = "3.0.0";
        await fixture.Refresh();

        Assert.True(fixture.Find<TextBlock>("card-recommendation-a").IsEffectivelyVisible);
        Assert.Empty(fixture.Window.OwnedWindows);
        Click(fixture.Find<Button>("card-action-a"));
        await WaitFor(() => fixture.Window.OwnedWindows.Count > 0 && !fixture.Model.Running);
        Dismiss();
        Assert.True(fixture.Find<TextBlock>("recommendation-badge").IsVisible);
        await fixture.Refresh();
        Assert.Empty(fixture.Window.OwnedWindows);
        Click(fixture.Find<Button>("project-cards-back"));
        await WaitFor(() => !fixture.Model.Running);
        Assert.True(fixture.Find<TextBlock>("card-recommendation-a").IsEffectivelyVisible);
        Assert.EndsWith(" · 권장 버전 변경 · 상세 보기", AutomationProperties.GetName(fixture.Find<Button>("card-open-a")));
        Assert.EndsWith(" · 권장 버전 변경", AutomationProperties.GetName(fixture.Find<Border>("program-card-a")));
        Click(fixture.Find<Button>("card-open-a"));
        await WaitFor(() => !fixture.Model.Running);
        Assert.Empty(fixture.Window.OwnedWindows);

        fixture.RecommendedVersion = "2.0.0";
        await fixture.Refresh();
        Dismiss();
        fixture.RecommendedVersion = "1.0.0";
        await fixture.Refresh();
        Assert.Empty(fixture.Window.OwnedWindows);
        Assert.Equal(0, fixture.Backend.Executions);

        void Dismiss()
        {
            var dialog = Assert.Single(fixture.Window.OwnedWindows);
            Click(dialog.GetLogicalDescendants().OfType<Button>().Single(control => Id(control) == "recommendation-later"));
            Assert.Empty(fixture.Window.OwnedWindows);
        }
    }

    [AvaloniaFact]
    public async Task RetainedRecommendationShowsChangeAndBlocksWhilePreviousVersionRuns()
    {
        using var fixture = new Fixture { Allowed = ["a"] };
        fixture.Backend.RecommendationInstalled = true;
        fixture.Backend.LastActiveVersion = "2.0.0";
        fixture.Backend.PreviousRuntime = new(RuntimeState.Running, "fixture", "이전 설치 실행 중");
        await fixture.Refresh();

        var dialog = Assert.Single(fixture.Window.OwnedWindows);
        Assert.False(dialog.GetLogicalDescendants().OfType<Button>().Single(control => Id(control) == "recommendation-change").IsEnabled);
        Assert.False(fixture.Find<Button>("primary-action").IsEnabled);
        Assert.Null(fixture.Model.ProjectStatus?.PreviousInstallation);
        Assert.Equal("1.0.0", fixture.Model.ProjectStatus?.InstalledVersion);
        Assert.Equal("2.0.0", Assert.Single(fixture.Backend.RuntimeReads).Version);
        Click(dialog.GetLogicalDescendants().OfType<Button>().Single(control => Id(control) == "recommendation-later"));
        Assert.True(fixture.Find<TextBlock>("recommendation-badge").IsVisible);
        Assert.Equal(0, fixture.Backend.Executions);
    }

    [AvaloniaFact]
    public async Task PreviousRuntimeIsRecheckedBeforeAccepting()
    {
        using var fixture = new Fixture { Allowed = ["a"] };
        fixture.Backend.PreviousVersion = "2.0.0";
        await fixture.Refresh();
        var dialog = Assert.Single(fixture.Window.OwnedWindows);
        fixture.Backend.PreviousRuntime = new(RuntimeState.Running, "fixture", "fixture");
        Click(dialog.GetLogicalDescendants().OfType<Button>().Single(control => Id(control) == "recommendation-change"));
        await WaitFor(() => !fixture.Model.Running);
        Assert.Equal(0, fixture.Backend.Executions);
        Assert.False(fixture.Find<Button>("primary-action").IsEnabled);
        Assert.Equal(new[] { "2.0.0", "2.0.0" }, fixture.Backend.RuntimeReads.Select(read => read.Version));
        Assert.Equal("1.0.0", fixture.Model.ProjectStatus?.AvailableVersion);
        Assert.Contains("이전 설치 버전", fixture.Find<TextBlock>("project-state-guidance").Text);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecommendationWaitsForCatalogAndUsesTheSameInstallAction(bool cancelled)
    {
        using var fixture = new Fixture { Allowed = ["a"] };
        fixture.Backend.PreviousVersion = "2.0.0";
        await fixture.Refresh();
        fixture.Backend.PreviousCatalog = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var dialog = Assert.Single(fixture.Window.OwnedWindows);
        Click(dialog.GetLogicalDescendants().OfType<Button>().Single(control => Id(control) == "recommendation-change"));
        await WaitFor(() => fixture.Backend.RuntimeReads.Count == 2);
        Assert.Equal(0, fixture.Backend.Executions);
        Assert.Equal("서버 대기 (429) · 약 60초 뒤 다시 확인합니다.", fixture.Find<TextBlock>("operation-status").Text);
        Assert.False(fixture.Find<TextBlock>("download-details").IsVisible);
        Assert.True(fixture.Find<Button>("cancel-operation").IsEnabled);
        if (cancelled) Click(fixture.Find<Button>("cancel-operation"));
        else fixture.Backend.PreviousCatalog.SetResult();
        await WaitFor(() => !fixture.Model.Running);
        Assert.Equal(cancelled ? 0 : 1, fixture.Backend.Executions);
        Assert.Equal(cancelled ? null : "1.0.0", fixture.Backend.ExecutedSelection?.Version);
    }

    [AvaloniaFact]
    public async Task RunningRecommendationUsesItsOwnObservation()
    {
        using var fixture = new Fixture { Allowed = ["a"] };
        fixture.Backend.PreviousVersion = "2.0.0";
        fixture.Backend.Runtime = new(RuntimeState.Running, "fixture", "추천 버전 실행 중");
        await fixture.Refresh();
        Assert.Empty(fixture.Backend.RuntimeReads);
        Assert.Equal("프로그램이 종료되면 실행 버튼이 다시 표시됩니다", fixture.Find<TextBlock>("project-state-guidance").Text);
        Assert.DoesNotContain(fixture.Controls(), control => Id(control) == "error-details");
        var dialog = Assert.Single(fixture.Window.OwnedWindows);
        Assert.False(dialog.GetLogicalDescendants().OfType<Button>().Single(control => Id(control) == "recommendation-change").IsEnabled);
    }

    [AvaloniaFact]
    public async Task ContinuingCancelledRecommendationWaitsForPreviousVersionToStop()
    {
        using var fixture = new Fixture { Allowed = ["a"] };
        fixture.Backend.PreviousVersion = "2.0.0";
        fixture.Backend.CompleteExecution = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Backend.RetainCancelledDownload = true;
        await fixture.Refresh();
        var dialog = Assert.Single(fixture.Window.OwnedWindows);
        Click(dialog.GetLogicalDescendants().OfType<Button>().Single(control => Id(control) == "recommendation-change"));
        await WaitFor(() => fixture.Backend.Executions == 1);
        Click(fixture.Find<Button>("cancel-operation"));
        await WaitFor(() => !fixture.Model.Running);
        Assert.Equal("다운로드 이어받기", AutomationProperties.GetName(fixture.Find<Button>("resume-operation")));

        fixture.Backend.PreviousRuntime = new(RuntimeState.Running, "fixture", "이전 설치 실행 중");
        Click(fixture.Find<Button>("resume-operation"));
        await WaitFor(() => !fixture.Model.Running);
        Assert.Equal(1, fixture.Backend.Executions);
        Assert.Equal(3, fixture.Backend.RuntimeReads.Count);
        Assert.Equal(GeneralLauncherState.RuntimeBlocked, fixture.Model.GeneralState);
        Assert.Contains("이전 설치 버전이 실행 중", fixture.Find<TextBlock>("project-state-guidance").Text);
        Assert.DoesNotContain(fixture.Controls(), control => Id(control) == "resume-operation");

        fixture.Backend.PreviousRuntime = new(RuntimeState.Quiescent, "fixture", "이전 설치 종료");
        fixture.Backend.CompleteExecution = null;
        await fixture.Refresh();
        Click(fixture.Find<Button>("resume-operation"));
        await WaitFor(() => fixture.Backend.Executions == 2 && !fixture.Model.Running);
        Assert.Equal("1.0.0", fixture.Backend.ExecutedSelection?.Version);
        Assert.NotNull(fixture.Backend.ResumedOperation);
        Assert.Equal(5, fixture.Backend.RuntimeReads.Count);
        Assert.Equal(0, fixture.Backend.Launches);
        Assert.Equal("실행", AutomationProperties.GetName(fixture.Find<Button>("primary-action")));
    }

    private static string? Id(Control control) => AutomationProperties.GetAutomationId(control);
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(10, deadline.Token);
        Dispatcher.UIThread.RunJobs();
    }

    private sealed class Fixture : IDisposable
    {
        private static readonly MethodInfo RefreshMethod = typeof(MainWindow).GetMethod(
            "RefreshSelectionStatusAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        private readonly string _root = Path.Combine(Path.GetTempPath(), "uedt-project-cards-" + Guid.NewGuid().ToString("N"));
        public string[] Allowed { get; set; } = ["a", "b", "c"];
        public Func<string, string> ProjectDisplayName { get; set; } = id => "프로그램 " + id.ToUpperInvariant();
        public string RecommendedVersion { get; set; } = "1.0.0";
        public bool MarksRecommendedVersion { get; set; } = true;
        public Func<CancellationToken, Task>? BeforeCatalogLoad { get; set; }
        private string? _thumbnail;
        public LauncherDashboardViewModel Model { get; }
        public MainWindow Window { get; }
        public Backend Backend { get; } = new();
        public string ConfigPath => Path.Combine(_root, "general.json");

        public Fixture(bool managed = false)
        {
            var path = ConfigPath;
            Directory.CreateDirectory(_root);
            File.WriteAllText(path, "{}");
            LauncherConfig Config() => new()
            {
                DeploymentMode = managed ? "managed-agent" : "portable", DistributionServerUrl = "https://fixture.invalid", ProjectId = "a",
                InstallDir = Path.Combine(_root, "apps"), LogDir = Path.Combine(_root, "logs"),
                StateRootDir = Path.Combine(_root, "state"), Projects = [new() { ProjectId = "a", DisplayName = "프로그램 A" }]
            };
            Model = new(LauncherEdition.General) { Config = Config() };
            Window = new(new(path, LauncherConfigSource.Explicit, false), Model, new(), false, Backend,
                async (_, platform, token) =>
                {
                    if (BeforeCatalogLoad is { } before) await before(token);
                    return new CatalogSnapshot
                    {
                        Projects = Allowed.Select(id => new CatalogProjectOption { ProjectId = id,
                            DisplayName = ProjectDisplayName(id), ThumbnailPath = id == "a" ? _thumbnail : null }).ToList(),
                        Releases = Allowed.Select(id => new CatalogReleaseOption
                        {
                            ProjectId = id, Version = RecommendedVersion, Environment = "prod", Channel = "stable", Platform = platform,
                            IsLatest = MarksRecommendedVersion
                        }).ToList()
                    };
                }, runtimeConfigLoader: _ => Task.FromResult(Config()));
            Window.Show();
        }

        public void AddThumbnail(bool available = true)
        {
            _thumbnail = Path.Combine(_root, "thumbnail.png");
            if (available) WriteThumbnail();
        }

        public void WriteThumbnail()
        {
            using var image = new SkiaSharp.SKBitmap(4, 4);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(_thumbnail!, data.ToArray());
        }

        public async Task Refresh()
        {
            await (Task)RefreshMethod.Invoke(Window, [false])!;
            Dispatcher.UIThread.RunJobs();
        }

        public async Task Initialize()
        {
            var startup = typeof(MainWindow).GetMethod("InitializeStartupAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)startup.Invoke(Window, null)!;
            Dispatcher.UIThread.RunJobs();
        }

        public IEnumerable<Control> Controls() => Window.GetLogicalDescendants().OfType<Control>();
        public Border[] Cards() => Controls().OfType<Border>().Where(control => Id(control)?.StartsWith("program-card-", StringComparison.Ordinal) == true).ToArray();
        public T Find<T>(string id) where T : Control => Controls().OfType<T>().Single(control => Id(control) == id);
        public IEnumerable<string> Texts() => Controls().OfType<TextBlock>().Select(text => text.Text ?? "");

        public void Dispose()
        {
            foreach (var dialog in Window.OwnedWindows.ToArray()) dialog.Close();
            Window.Close();
            Directory.Delete(_root, recursive: true);
        }
    }

    private sealed class Backend : ILauncherUiBackend
    {
        public List<string> Checks { get; } = [];
        public List<ReleaseSelection?> CheckedSelections { get; } = [];
        public ReleaseSelection? DeniedReadback { get; set; }
        public ReleaseSelection? ReturnedReadback { get; set; }
        public ReleaseSelection? DamagedReadback { get; set; }
        public List<ReleaseSelection> RuntimeReads { get; } = [];
        public TaskCompletionSource? FirstCheck { get; set; }
        public Dictionary<int, TaskCompletionSource> CheckBarriers { get; } = new();
        public TaskCompletionSource? CompleteExecution { get; set; }
        public Exception? NextInstallationError { get; set; }
        public TaskCompletionSource? PreviousCatalog { get; set; }
        public RuntimeObservation? Runtime { get; set; } = new(RuntimeState.Quiescent, "fixture", "fixture");
        public RuntimeObservation? PreviousRuntime { get; set; } = new(RuntimeState.Quiescent, "fixture", "fixture");
        public string? PreviousVersion { get; set; }
        public string? LastActiveVersion { get; set; }
        public bool RecommendationInstalled { get; set; }
        public bool HasBackup { get; set; }
        public bool RetainCancelledDownload { get; set; }
        public OperationStatus? ResumedOperation { get; private set; }
        private int _concurrentChecks;
        public int PeakChecks { get; private set; }
        public int Executions { get; private set; }
        public int Launches { get; private set; }
        public string? ExecutedProject { get; private set; }
        public ReleaseSelection? ExecutedSelection { get; private set; }
        public bool ExecutedRepair { get; private set; }
        public ReleaseSelection? LaunchedSelection { get; private set; }
        public RuntimeLaunchWarning? LaunchWarning { get; set; }
        private readonly HashSet<ReleaseSelection> _installed = [];

        public async Task<LauncherUiOperationResult> CheckAsync(LauncherUiOperationContext context, LauncherConfig config,
            Action<LauncherProgress> progress, CancellationToken token = default)
        {
            Assert.Equal(context.ProjectId, config.ProjectId);
            Checks.Add(context.ProjectId);
            CheckedSelections.Add(context.Selection);
            PeakChecks = Math.Max(PeakChecks, ++_concurrentChecks);
            try
            {
                if (Checks.Count == 1 && FirstCheck is { } barrier) await barrier.Task.WaitAsync(token);
                if (CheckBarriers.TryGetValue(Checks.Count, out var checkpoint)) await checkpoint.Task.WaitAsync(token);
                if (context.ProjectId == "c" || DeniedReadback is not null && context.Selection == DeniedReadback)
                    throw new HttpRequestException("secret-marker", null, HttpStatusCode.Forbidden);
                var selected = ReturnedReadback ?? context.Selection!;
                Bind(config, selected);
                var hint = context.ProjectId == "a" && PreviousVersion is { } version
                    ? new PreviousInstallation(selected with { Version = version }, "2026-11-26T00:00:00Z")
                    : null;
                var installed = context.ProjectId == "b" || RecommendationInstalled || _installed.Contains(selected);
                var damaged = DamagedReadback == selected;
                var runtime = context.ProjectId == "b" ? new(RuntimeState.Quiescent, "fixture", "fixture") : Runtime;
                var status = new ManagedProjectStatus(installed, installed ? selected.Version : null, selected.Version,
                    !installed || damaged, 0, damaged ? 1 : 0, HasBackup, hint)
                {
                    RecommendationHistory = LastActiveVersion is { } active
                        ? new(selected with { Version = active })
                        : null
                };
                return new(config, selected, status, runtime);
            }
            finally { _concurrentChecks--; }
        }

        public async Task<RuntimeObservation?> ReadAuthorizedRuntimeAsync(LauncherUiOperationContext context, LauncherConfig config,
            CancellationToken token = default, Action<LauncherProgress>? progress = null)
        {
            Assert.Equal("exact", context.VersionPolicy);
            Assert.Equal(LastActiveVersion ?? PreviousVersion, context.RequestedVersion);
            Assert.Equal(LastActiveVersion ?? PreviousVersion, context.Selection?.Version);
            RuntimeReads.Add(context.Selection!);
            if (PreviousCatalog is { } wait)
            {
                progress?.Invoke(DistributionReadRetry.WaitProgress(60));
                await wait.Task.WaitAsync(token);
            }
            return PreviousRuntime;
        }

        public async Task<LauncherUiOperationResult> ExecuteAsync(LauncherUiOperationContext context, LauncherConfig config,
            bool repair, bool launch, Action<LauncherProgress> progress, FileLogger? logger, CancellationToken token = default)
        {
            Executions++;
            ExecutedProject = context.ProjectId;
            ExecutedSelection = context.Selection;
            ResumedOperation = config.UiResumeOperation;
            Assert.False(launch);
            Assert.Equal(DamagedReadback is not null && DamagedReadback == context.Selection, repair);
            ExecutedRepair = repair;
            if (NextInstallationError is { } error)
            {
                NextInstallationError = null;
                throw error;
            }
            try
            {
                if (CompleteExecution is { } barrier) await barrier.Task.WaitAsync(token);
            }
            catch (OperationCanceledException) when (RetainCancelledDownload)
            {
                throw new LauncherUiCancelledException(new(2, Guid.NewGuid().ToString("N"), "owner", "session",
                    context.Selection, "Cancelled", true, DateTimeOffset.UtcNow.ToString("O"), new string('a', 64)), true);
            }
            var selected = context.Selection!;
            if (repair) DamagedReadback = null;
            Bind(config, selected);
            _installed.Add(selected);
            return new(config, selected, new(true, selected.Version, selected.Version, false, 0, 0, false),
                new(RuntimeState.Quiescent, "fixture", "fixture"), LauncherUiCompletion.Completed);
        }

        public Task<LauncherUiOperationResult> LaunchInstalledAsync(LauncherUiOperationContext context,
            LauncherUiOperationResult installation, CancellationToken token = default)
        {
            context.Validate(installation);
            Assert.True(installation.Status.IsInstalled);
            Assert.False(installation.Status.UpdateRequired);
            Launches++;
            LaunchedSelection = context.Selection;
            return Task.FromResult(installation with
            {
                Runtime = new(LaunchWarning is null ? RuntimeState.Running : RuntimeState.Quiescent, "fixture", "fixture"),
                Completion = LauncherUiCompletion.Completed,
                LaunchWarning = LaunchWarning
            });
        }

        private static void Bind(LauncherConfig config, ReleaseSelection selection)
        {
            if (config.IsManagedDeployment) ManagedClientContext.Bind(config, selection);
            else VersionedReleasePaths.Bind(config, selection);
        }
    }
}
