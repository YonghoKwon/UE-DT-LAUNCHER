using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class Prod08CUserExperienceTests
{
    [AvaloniaFact]
    public async Task FirstLaunchShowsThreeStepsAndSavesPreferences()
    {
        using var fixture = new Fixture();
        await new LauncherUiPreferences(1.25, true).SaveAsync(fixture.PreferencesPath);
        await fixture.WriteConfigAsync();
        var window = fixture.Start();
        try
        {
            await window.StartupCompletion;
            var guide = Assert.Single(window.OwnedWindows);
            Assert.Contains("DT Launcher", guide.Title);
            foreach (var text in new[] { "설치", "업데이트", "지원 정보 복사", "설치 위치" })
                Assert.Contains(text, Text(guide));
            Activate(guide, "guide-start");
            Assert.False(guide.IsVisible);
            var preferences = LauncherUiPreferences.Load(fixture.PreferencesPath);
            Assert.True(preferences.HasSeenFirstRunGuide);
            Assert.Equal(1.25, preferences.TextScale);
            Assert.True(preferences.HighContrast);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task SecondLaunchSuppressesGuide()
    {
        using var fixture = new Fixture();
        await new LauncherUiPreferences { HasSeenFirstRunGuide = true }.SaveAsync(fixture.PreferencesPath);
        await fixture.WriteConfigAsync();
        var window = fixture.Start();
        try { await window.StartupCompletion; Assert.Empty(window.OwnedWindows); }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DamagedPreferencesShowGuideOnceAgain()
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.PreferencesPath, "{ broken");
        var window = fixture.Start();
        try
        {
            await window.StartupCompletion;
            var guide = Assert.Single(window.OwnedWindows);
            Assert.DoesNotContain("설치 위치", Text(guide));
            guide.Close();
            Assert.True(LauncherUiPreferences.Load(fixture.PreferencesPath).HasSeenFirstRunGuide);
        }
        finally { window.Close(); }
        var second = fixture.Start();
        try { await second.StartupCompletion; Assert.Empty(second.OwnedWindows); }
        finally { second.Close(); }
    }

    [AvaloniaFact]
    public async Task ReplayOpensFromDisplayTabWithoutChangingTheSeenRecord()
    {
        using var fixture = new Fixture();
        await new LauncherUiPreferences { HasSeenFirstRunGuide = true }.SaveAsync(fixture.PreferencesPath);
        var before = await File.ReadAllTextAsync(fixture.PreferencesPath);
        var window = fixture.Show(LauncherUiPreferences.Load(fixture.PreferencesPath));
        Activate(window, "settings");
        var dialog = Assert.Single(window.OwnedWindows);
        try
        {
            FocusWithTab(dialog, "settings-tab-general");
            Press(dialog, PhysicalKey.ArrowRight);
            FocusWithTab(dialog, "settings-tab-info");
            Press(dialog, PhysicalKey.ArrowRight);
            Activate(dialog, "settings-first-run-guide");
            var guide = Assert.Single(dialog.OwnedWindows);
            Assert.True(guide.IsVisible);
            Activate(guide, "guide-start");
            Assert.Equal(before, await File.ReadAllTextAsync(fixture.PreferencesPath));
            Assert.True(dialog.IsVisible);
        }
        finally { dialog.Close(); window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void SettingsTabsExposeExistingFunctionsAndHideUnavailableData(bool managed)
    {
        using var fixture = new Fixture();
        var window = fixture.Show(new(), managed);
        var presentation = window.GetType().GetField("_presentation", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(window);
        Assert.IsType<LauncherOperationPresentation>(presentation).SupportId = "DT-FIXTURE";
        var dialog = window.ShowEnterpriseSettings(false);
        try
        {
            var tabs = Find<TabControl>(dialog, "settings-tabs");
            Assert.Equal(new[] { "일반", "정보", "화면", "문제 해결" }, tabs.Items.Cast<TabItem>().Select(t => t.Header));
            var allText = new List<string> { Text(window) };
            Assert.Equal(0, tabs.SelectedIndex);
            foreach (var tab in new[] { 0, 1, 2, 1, 0, 1, 2, 3 })
            {
                if (tabs.SelectedIndex != tab)
                {
                    FocusWithTab(dialog, "settings-tab-" + new[] { "general", "info", "display", "troubleshooting" }[tabs.SelectedIndex]);
                    Press(dialog, tab < tabs.SelectedIndex ? PhysicalKey.ArrowLeft : PhysicalKey.ArrowRight);
                }
                Assert.Equal(tab, tabs.SelectedIndex);
                allText.Add(Text(dialog));
                if (tab == 1)
                {
                    AssertName<Button>(dialog, "settings-copy-support-info", "지원 정보 복사");
                    AssertName<Button>(dialog, "copy-support-id", "지원 ID 복사");
                }
                if (tab == 2)
                {
                    AssertName<ComboBox>(dialog, "text-scale", "글자 크기");
                    AssertName<CheckBox>(dialog, "high-contrast", "앱 고대비 사용");
                    AssertName<Button>(dialog, "settings-first-run-guide", "처음 안내 다시 보기");
                }
                if (tab == 3)
                {
                    AssertName<Button>(dialog, "settings-readiness", "연결·준비 상태 점검");
                    AssertName<Button>(dialog, "settings-reload", "설정 다시 읽기");
                    AssertName<Button>(dialog, "settings-log-folder", "로그 폴더 열기");
                    AssertName<Button>(dialog, "cache-clear", "임시 파일 정리");
                    AssertName<Button>(dialog, "backup-cleanup", "백업 정리");
                    Assert.Equal(!managed, Find<Button>(dialog, "cache-clear").IsEnabled);
                }
            }
            AssertName<Button>(dialog, "settings-export", "지원 로그 ZIP 저장");
            var tree = string.Join("\n", allText);
            foreach (var unavailable in new[] { "공개일", "패키지 크기", "업데이트 크기", "미승격", "회수 원인", "설치 목록", "사용량", "서비스 버전", "fixture-secret", "managed.example" })
                Assert.DoesNotContain(unavailable, tree);
            Assert.DoesNotContain("서버 주소", tree);
            Assert.DoesNotContain("portable.example", tree);
        }
        finally { dialog.Close(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task ConcurrentStartupsGrantOnlyOneGuide()
    {
        using var fixture = new Fixture();
        await fixture.WriteConfigAsync();
        var first = fixture.CreateStartupWindow();
        var second = fixture.CreateStartupWindow();
        first.Show();
        second.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            await Task.WhenAll(first.StartupCompletion, second.StartupCompletion);
            Assert.Single(first.OwnedWindows.Concat(second.OwnedWindows));
            Assert.True(LauncherUiPreferences.Load(fixture.PreferencesPath).HasSeenFirstRunGuide);
        }
        finally { first.Close(); second.Close(); }
    }

    [AvaloniaFact]
    public async Task StaleSettingsDialogsMergeOnlyFieldsTheUserChanged()
    {
        using var fixture = new Fixture();
        var first = fixture.Show(new());
        var second = fixture.Show(new());
        try
        {
            var scaleDialog = first.ShowEnterpriseSettings(false);
            var contrastDialog = second.ShowEnterpriseSettings(false);
            var (_, claimed) = await LauncherUiPreferences.UpdateAsync(fixture.PreferencesPath,
                latest => latest with { HasSeenFirstRunGuide = true });
            Assert.True(claimed);
            Find<ComboBox>(scaleDialog, "text-scale").SelectedIndex = 2;
            Click(Find<Button>(scaleDialog, "dialog-confirm"));
            await WaitFor(() => !scaleDialog.IsVisible);
            Find<CheckBox>(contrastDialog, "high-contrast").IsChecked = true;
            Click(Find<Button>(contrastDialog, "dialog-confirm"));
            await WaitFor(() => !contrastDialog.IsVisible);
            Assert.Equal(new LauncherUiPreferences(1.5, true) { HasSeenFirstRunGuide = true },
                LauncherUiPreferences.Load(fixture.PreferencesPath));
        }
        finally { first.Close(); second.Close(); }
    }

    [AvaloniaFact]
    public async Task ReloadChangesTheLiveLoggerToTheNewPortableLogDirectory()
    {
        using var fixture = new Fixture();
        await new LauncherUiPreferences { HasSeenFirstRunGuide = true }.SaveAsync(fixture.PreferencesPath);
        await fixture.WriteConfigAsync();
        var window = fixture.Start();
        try
        {
            await window.StartupCompletion;
            var oldLog = Assert.Single(Directory.GetFiles(fixture.LogPath, "*.log"));
            var oldContent = await File.ReadAllTextAsync(oldLog);
            var newDirectory = Path.Combine(fixture.Root, "new-logs");
            await fixture.WriteConfigAsync(newDirectory);
            var dialog = window.ShowEnterpriseSettings(false);
            FocusWithTab(dialog, "settings-tab-general");
            Press(dialog, PhysicalKey.ArrowRight);
            FocusWithTab(dialog, "settings-tab-info");
            Press(dialog, PhysicalKey.ArrowRight);
            FocusWithTab(dialog, "settings-tab-display");
            Press(dialog, PhysicalKey.ArrowRight);
            Activate(dialog, "settings-reload");
            await WaitFor(() => fixture.CheckCount == 2);
            Assert.Contains("[UiDisplay]", await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(newDirectory, "*.log"))));
            Assert.Equal(oldContent, await File.ReadAllTextAsync(oldLog));
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GeneralSettingsSavePersistsAcrossRestartAndEscapeDiscardsChanges(bool managed)
    {
        using var fixture = new Fixture();
        var window = fixture.Show(new(), managed);
        try
        {
            var dialog = window.ShowEnterpriseSettings(false);
            var tabs = Find<TabControl>(dialog, "settings-tabs");
            Assert.Equal(0, tabs.SelectedIndex);
            var save = Find<Button>(dialog, "dialog-confirm");
            Assert.False(save.IsVisible);
            Find<ComboBox>(dialog, "tray-check-interval").SelectedIndex = 2;
            Find<CheckBox>(dialog, "keep-in-tray").IsChecked = false;
            Assert.True(save.IsVisible);
            if (!managed) tabs.SelectedIndex = 2;
            Assert.True(save.IsVisible);
            AssertName<Button>(dialog, "dialog-confirm", "변경사항 저장");
            Activate(dialog, "dialog-confirm");
            await WaitFor(() => !dialog.IsVisible);
        }
        finally { window.Close(); }

        var saved = LauncherUiPreferences.Load(fixture.PreferencesPath);
        Assert.Equal(60, saved.TrayCheckMinutes);
        Assert.False(saved.KeepInTray);
        var restarted = fixture.Show(saved, managed);
        var reopened = restarted.ShowEnterpriseSettings(false);
        try
        {
            var interval = Find<ComboBox>(reopened, "tray-check-interval");
            Assert.Equal(2, interval.SelectedIndex);
            var save = Find<Button>(reopened, "dialog-confirm");
            Assert.False(save.IsVisible);
            interval.SelectedIndex = 0;
            Assert.True(save.IsVisible);
            interval.SelectedIndex = 2;
            Assert.False(save.IsVisible);
            interval.SelectedIndex = 1;
            Press(reopened, PhysicalKey.Escape);
            Assert.False(reopened.IsVisible);
            Assert.Equal(saved, LauncherUiPreferences.Load(fixture.PreferencesPath));
        }
        finally { reopened.Close(); restarted.Close(); }
    }

    [AvaloniaFact]
    public async Task OpeningMissingPortableLogFolderDoesNotCreateIt()
    {
        using var fixture = new Fixture();
        var window = fixture.Show(new());
        var dialog = window.ShowEnterpriseSettings(false);
        try
        {
            Find<TabControl>(dialog, "settings-tabs").SelectedIndex = 3;
            Click(Find<Button>(dialog, "settings-log-folder"));
            var feedback = Find<TextBlock>(dialog, "settings-feedback");
            await WaitFor(() => !string.IsNullOrEmpty(feedback.Text));
            Assert.Equal("아직 저장된 로그 폴더가 없습니다.", feedback.Text);
            Assert.False(Directory.Exists(fixture.LogPath));
        }
        finally { dialog.Close(); window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("install")]
    [InlineData("log")]
    [InlineData("empty")]
    public async Task WindowsSettingsAndTrayShareLogPreviewAndConfirmation(string change)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var logDirectory = ManagedClientContext.UserLogRoot(fixture.ConfigPath);
        var diskConfig = new LauncherConfig { DeploymentMode = "managed-agent", InstallDir = Path.Combine(fixture.Root, "app") };
        await JsonFiles.WriteAsync(fixture.ConfigPath, diskConfig);
        WindowsPortableStorage.EnsurePrivateDirectory(logDirectory);
        var current = Path.Combine(logDirectory, $"launcher-{DateTime.Now:yyyyMMdd}.log");
        var oldest = Path.Combine(logDirectory, "launcher-20000101.log");
        var window = fixture.Show(new(), managed: true);
        var settings = window.ShowEnterpriseSettings(false);
        try
        {
            WriteFixtureLog(current, "current");
            for (var index = 1; index <= 21; index++)
            {
                var path = Path.Combine(logDirectory, $"launcher-200001{index:00}.log");
                WriteFixtureLog(path, "fixture");
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(index - 30));
            }

            Find<TabControl>(settings, "settings-tabs").SelectedIndex = 3;
            Click(Find<Button>(settings, "settings-log-cleanup"));
            await WaitFor(() => settings.OwnedWindows.Any(dialog => dialog.Title == "로그 파일 정리"));
            var fromSettings = Assert.Single(settings.OwnedWindows, dialog => dialog.Title == "로그 파일 정리");
            Assert.True(Find<Button>(fromSettings, "log-cleanup-confirm").IsEnabled,
                string.Join(" | ", fromSettings.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text)));
            Assert.True(File.Exists(oldest));
            Click(Find<Button>(fromSettings, "log-cleanup-close"));
            Assert.True(File.Exists(oldest));
            await WaitFor(() => window.LogCleanupAvailable);
            Click(Find<Button>(settings, "settings-log-cleanup"));
            await WaitFor(() => settings.OwnedWindows.Any(dialog => dialog.Title == "로그 파일 정리"));
            var stale = Assert.Single(settings.OwnedWindows, dialog => dialog.Title == "로그 파일 정리");
            Assert.True(Find<Button>(stale, "log-cleanup-confirm").IsEnabled);
            if (change == "install") diskConfig.InstallDir = logDirectory;
            else diskConfig.LogDir = change == "empty" ? "" : "other-logs";
            await JsonFiles.WriteAsync(fixture.ConfigPath, diskConfig);
            Click(Find<Button>(stale, "log-cleanup-confirm"));
            var staleResult = Find<TextBlock>(stale, "log-cleanup-result");
            await WaitFor(() => !string.IsNullOrEmpty(staleResult.Text));
            Assert.Contains("다시 미리 보세요", staleResult.Text);
            Assert.True(File.Exists(oldest));
            diskConfig.InstallDir = Path.Combine(fixture.Root, "app");
            diskConfig.LogDir = "logs";
            await JsonFiles.WriteAsync(fixture.ConfigPath, diskConfig);
            Click(Find<Button>(stale, "log-cleanup-close"));
            settings.Close();
            await WaitFor(() => window.LogCleanupAvailable);

            using var icon = new TrayIcon();
            using var tray = new LauncherTray(Avalonia.Application.Current!, window, icon);
            Assert.Single(icon.Menu!.Items.OfType<NativeMenuItem>(), item => item.Header == "로그 파일 정리");
            var cleanup = window.CleanLogsFromTrayAsync();
            await WaitFor(() => window.OwnedWindows.Any(dialog => dialog.Title == "로그 파일 정리"));
            var fromTray = Assert.Single(window.OwnedWindows, dialog => dialog.Title == "로그 파일 정리");
            Click(Find<Button>(fromTray, "log-cleanup-confirm"));
            var result = Find<TextBlock>(fromTray, "log-cleanup-result");
            await WaitFor(() => !string.IsNullOrEmpty(result.Text));
            Assert.StartsWith("OK removed=2 freed=14 kept=20 skipped=0", result.Text);
            Assert.False(File.Exists(oldest));
            Assert.True(File.Exists(current));
            Click(Find<Button>(fromTray, "log-cleanup-close"));
            await cleanup.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            settings.Close();
            await window.ExitFromTrayAsync();
            Directory.Delete(logDirectory, recursive: true);
        }

        static void WriteFixtureLog(string path, string text)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            using var file = WindowsPortableStorage.CreatePrivateLog(path);
            file.Write(System.Text.Encoding.UTF8.GetBytes(text));
        }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SupportCopyContainsOnlyTheFourFields(bool managed)
    {
        using var fixture = new Fixture();
        var window = fixture.Show(new(), managed: managed);
        var dialog = window.ShowEnterpriseSettings(false);
        try
        {
            Find<TabControl>(dialog, "settings-tabs").SelectedIndex = 1;
            Click(Find<Button>(dialog, "settings-copy-support-info"));
            await WaitFor(() => Find<TextBlock>(dialog, "settings-feedback").Text == "지원 정보를 복사했습니다.");
            var clipboard = Assert.IsAssignableFrom<IClipboard>(dialog.Clipboard);
            var copied = Assert.IsType<string>(await clipboard.TryGetTextAsync());
            Assert.Equal(4, copied.Split('\n').Length);
            foreach (var label in new[] { "런처 버전", "PC 이름", "지원 ID", "시각" })
                Assert.Contains(label + ":", copied);
            Assert.Contains(Environment.MachineName, copied);
            var malicious = MainWindow.SupportInfo(fixture.Root + "\nAuthorization: Bearer fixture-secret", DateTimeOffset.Now);
            foreach (var blocked in new[] { fixture.Root, "fixture-secret", "Authorization", "managed.example", "portable.example" })
            {
                Assert.DoesNotContain(blocked, copied);
                Assert.DoesNotContain(blocked, malicious);
            }
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home)) Assert.DoesNotContain(home, copied, StringComparison.OrdinalIgnoreCase);
        }
        finally { dialog.Close(); window.Close(); }
    }

    [Fact]
    public void HeadingsListsAndLineBreaksAreFormatted()
    {
        Assert.Equal(new[]
        {
            new LauncherReleaseNotes.Section("제목\n", true),
            new LauncherReleaseNotes.Section("• 첫째\n• 둘째\n\n본문", false)
        }, LauncherReleaseNotes.Format("## 제목\r\n- 첫째\r* 둘째\n\n본문"));
    }

    [Fact]
    public void ScriptLinksAndImagesRemainInertText()
    {
        const string value = "<script>alert(1)</script>\n[링크](https://example.test)\n![이미지](https://example.test/photo.png)";
        Assert.Equal(new(value, false), Assert.Single(LauncherReleaseNotes.Format(value)));
    }

    [Fact]
    public void LongNoteKeepsItsEntireContent()
    {
        var value = new string('a', 64 * 1024 - 4) + "\n끝";
        Assert.Equal(64 * 1024, System.Text.Encoding.UTF8.GetByteCount(value));
        Assert.Equal(value, Assert.Single(LauncherReleaseNotes.Format(value)).Text);
    }

    [Fact]
    public void BlankNoteShowsTheEmptyMessage() =>
        Assert.Equal("변경 내역이 등록되지 않았습니다", Assert.Single(LauncherReleaseNotes.Format(" \r\n")).Text);

    [Fact]
    public void MalformedMarkersRemainLiteral()
    {
        const string value = "##누락\n*\n####### 긴 표시\n-   ";
        Assert.Equal(new(value, false), Assert.Single(LauncherReleaseNotes.Format(value)));
    }

    [Fact]
    public void BidiControlsAreRemovedWithoutJoiningLines()
    {
        const string value = "# \u202E한글\u202C\r\n- \u061Cمرحبا\u2067\u2069\r\u200F다음\u200E\u206F";
        Assert.Equal("한글\n• مرحبا\n다음", string.Concat(LauncherReleaseNotes.Format(value).Select(s => s.Text)));
    }

    [Fact]
    public void Utf8BudgetPreservesAWholeUnicodeScalarAndBoundsBulletExpansion()
    {
        const string scalar = "😀";
        var prefix = "- " + new string('x', LauncherReleaseNotes.MaxNoteBytes - 7);
        var result = Assert.Single(LauncherReleaseNotes.Format(prefix + scalar + scalar + "end"));
        Assert.Equal(prefix + scalar, result.Text);
        Assert.Equal(LauncherReleaseNotes.MaxNoteBytes - 1, System.Text.Encoding.UTF8.GetByteCount(result.Text));
    }

    [Fact]
    public void FormattingBudgetBoundsRunCountAndLeavesRemainingMarkersLiteral()
    {
        const string input = "# Heading\nbody\n";
        var limit = LauncherReleaseNotes.MaxFormattedLines;
        var result = LauncherReleaseNotes.Format(string.Concat(Enumerable.Repeat(input, limit + 2))).ToArray();
        Assert.Equal(limit, result.Count(section => section.IsHeading));
        Assert.True(result.Length <= 2 * limit + 1);
        Assert.EndsWith(input + input, result[^1].Text);
    }

    [AvaloniaFact]
    public void OlderReleaseNotesCanExpandAndStayOnTheAuthorizedTrack()
    {
        using var fixture = new Fixture();
        var window = fixture.Show(new(), catalog: true);
        try
        {
            Find<Expander>(window, "release-help").IsExpanded = true;
            var current = Find<ScrollViewer>(window, "current-release-note");
            Assert.Equal("지금\n• 변경", Notes(current));
            Assert.True(current.Focusable);
            Assert.NotEqual(double.PositiveInfinity, current.MaxHeight);
            Find<Expander>(window, "previous-release-notes").IsExpanded = true;
            var older = Find<Expander>(window, "previous-release-1.0.0");
            Assert.Null(older.Content);
            older.IsExpanded = true;
            Assert.Equal("이전 버전\n[링크](https://example.test)", Notes(Find<ScrollViewer>(window, "previous-release-note-1.0.0")));
            foreach (var excluded in new[] { "0.8.0", "0.9.0", "0.7.0", "3.0.0" })
                Assert.DoesNotContain(window.GetLogicalDescendants().OfType<Expander>(),
                    expander => Id(expander) == "previous-release-" + excluded);
        }
        finally { window.Close(); }
    }

    private static string Notes(ScrollViewer notes) =>
        string.Concat(Assert.IsType<TextBlock>(notes.Content).Inlines!.OfType<Run>().Select(run => run.Text));

    private static string Text(Control control) =>
        string.Join("\n", control.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text));

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, PhysicalKey key)
    {
        window.KeyPressQwerty(key, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
    }

    private static void FocusWithTab(Window window, string id)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            if (window.FocusManager?.GetFocusedElement() is Control control && Id(control) == id) return;
            Press(window, PhysicalKey.Tab);
        }
        Assert.Fail($"Tab could not reach {id}.");
    }

    private static void Activate(Window window, string id)
    {
        FocusWithTab(window, id);
        Press(window, PhysicalKey.Enter);
    }

    private static async Task WaitFor(Func<bool> completed)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!completed()) await Task.Delay(10, timeout.Token);
    }

    private static void AssertName<T>(Control root, string id, string name) where T : Control =>
        Assert.Equal(name, AutomationProperties.GetName(Find<T>(root, id)));

    private static string? Id(Control control) => AutomationProperties.GetAutomationId(control);
    private static T Find<T>(Control root, string id) where T : Control =>
        root.GetLogicalDescendants().OfType<T>().Distinct().Single(c => Id(c) == id);

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "uedt-prod08c-ui-" + Guid.NewGuid().ToString("N"));
        public string PreferencesPath => Path.Combine(Root, "ui-preferences.json");
        public string LogPath => Path.Combine(Root, "logs");
        public string ConfigPath => Path.Combine(Root, "launcher.json");
        public int CheckCount { get; private set; }

        public Fixture() => Directory.CreateDirectory(Root);

        public Task WriteConfigAsync(string? logPath = null) => JsonFiles.WriteAsync(ConfigPath, new LauncherConfig
        {
            ProjectId = "demo",
            InstallDir = Path.Combine(Root, "app"),
            LogDir = logPath ?? LogPath,
            Projects = [new() { ProjectId = "demo", DisplayName = "제철소 DT" }]
        });

        public MainWindow Start()
        {
            var window = CreateStartupWindow();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            return window;
        }

        public MainWindow CreateStartupWindow() =>
            new(new(ConfigPath, LauncherConfigSource.Explicit, false), null, null, true,
                backend: new CheckBackend(this), catalogLoader: (_, _, _) => Task.FromResult(new CatalogSnapshot()),
                runtimeConfigLoader: path => JsonFiles.ReadAsync<LauncherConfig>(path), preferencesPath: PreferencesPath);

        public MainWindow Show(LauncherUiPreferences preferences, bool managed = false, bool catalog = false)
        {
            var model = new LauncherDashboardViewModel(LauncherEdition.General)
            {
                Config = new LauncherConfig
                {
                    DeploymentMode = managed ? "managed-agent" : "portable",
                    ProjectId = "demo",
                    DistributionServerUrl = managed ? "https://managed.example/" :
                        catalog ? "https://portable.example/" : null,
                    ManifestUrl = "https://user:fixture-secret@portable.example:8443/manifest?token=fixture-secret",
                    InstallDir = Path.Combine(Root, "app"),
                    LogDir = LogPath,
                    Projects = [new() { ProjectId = "demo", DisplayName = "제철소 DT" }]
                }
            };
            if (catalog)
                model.Catalog = new CatalogSnapshot
                {
                    Projects = [new() { ProjectId = "demo", DisplayName = "제철소 DT" }],
                    Releases =
                    [
                        Release("2.0.0", "# 지금\n- 변경", latest: true),
                        Release("1.0.0", "# 이전 버전\n[링크](https://example.test)"),
                        Release("3.0.0", "미추천 새 버전"),
                        Release("0.9.0", "다른 프로젝트", project: "other"),
                        Release("0.8.0", "다른 트랙", channel: "beta"),
                        Release("0.7.0", "다른 플랫폼", platform: OperatingSystem.IsWindows() ? "linux-x64" : "windows-x64")
                    ]
                };
            var window = new MainWindow(new(ConfigPath, LauncherConfigSource.Explicit, false), model, preferences, false,
                preferencesPath: PreferencesPath);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            return window;
        }

        private static CatalogReleaseOption Release(string version, string notes, bool latest = false, string project = "demo", string channel = "stable", string? platform = null) =>
            new()
            {
                ProjectId = project, Version = version, Notes = notes, IsLatest = latest, Environment = "prod",
                Channel = channel, Platform = platform ?? (OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64")
            };

        public void Dispose() => Directory.Delete(Root, recursive: true);

        private sealed class CheckBackend(Fixture fixture) : ILauncherUiBackend
        {
            public Task<LauncherUiOperationResult> CheckAsync(LauncherUiOperationContext context, LauncherConfig config,
                Action<LauncherProgress> progress, CancellationToken token = default)
            {
                fixture.CheckCount++;
                return Task.FromResult(new LauncherUiOperationResult(config, null,
                    new(false, null, "1.0.0", true, 0, 0, false), new(RuntimeState.Quiescent, "stopped", "stopped")));
            }

            public Task<LauncherUiOperationResult> ExecuteAsync(LauncherUiOperationContext context, LauncherConfig config,
                bool repair, bool launch, Action<LauncherProgress> progress, FileLogger? logger, CancellationToken token = default) =>
                throw new InvalidOperationException("Settings reload must only check.");
        }
    }
}
