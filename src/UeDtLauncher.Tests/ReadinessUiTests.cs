using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class ReadinessUiTests
{
    [AvaloniaFact]
    public async Task InvalidStartupOffersAnExplicitDiagnosisWithoutRunningItAutomatically()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = Directory.CreateTempSubdirectory("uedt-startup-");
        var config = Path.Combine(folder.FullName, "invalid.json");
        await File.WriteAllTextAsync(config, "{invalid");
        var calls = 0;
        var window = new MainWindow(new(config, LauncherConfigSource.Explicit, true), null, new(), true,
            preferencesPath: Path.Combine(folder.FullName, "ui.json"), doctor: (path, online, target, _) =>
            {
                Assert.Equal(config, path);
                Assert.False(online);
                Assert.Null(target);
                calls++;
                return Task.FromResult((DoctorPresentation.Complete(new("now", false, "1", "test", [])), (string?)null));
            });
        try
        {
            window.Show();
            await window.StartupCompletion;
            Assert.Equal(0, calls);
            var id = Assert.Single(window.GetLogicalDescendants().OfType<TextBox>(),
                box => AutomationProperties.GetAutomationId(box) == "startup-support-id");
            Assert.True(id.IsReadOnly);
            Assert.True(LauncherUiError.IsSupportTag(id.Text));
            var diagnosis = Assert.Single(window.GetLogicalDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "startup-diagnostics");
            diagnosis.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, calls);
            var dialog = Assert.Single(window.OwnedWindows, owned => Find<TextBlock>(owned, "readiness-summary") is not null);
            Assert.Null(Find<Expander>(dialog, "readiness-connection-details"));
        }
        finally
        {
            window.Close();
            folder.Delete(recursive: true);
        }
    }

    [AvaloniaTheory]
    [InlineData(LauncherEdition.General, "portable", "https://user:fixture-secret@example.test:8443/path?token=fixture-secret#fragment", "https://example.test:8443")]
    [InlineData(LauncherEdition.Developer, "portable", "http://[::1]/catalog", "http://[::1]:80")]
    [InlineData(LauncherEdition.General, "portable", "https://example.test/catalog", "https://example.test:443")]
    [InlineData(LauncherEdition.General, "portable", "https://", null)]
    [InlineData(LauncherEdition.General, "portable", "ftp://example.test/catalog", null)]
    [InlineData(LauncherEdition.General, "portable", null, null)]
    [InlineData(LauncherEdition.Developer, "managed-agent", "https://example.test:8443/path", null)]
    public async Task ConnectionDetailsOnlyShowAndCopyPortableOriginWhenExpanded(LauncherEdition edition, string mode,
        string? url, string? expected)
    {
        using var folder = new TestDirectory();
        var configPath = Path.Combine(folder.Path, "launcher.json");
        var model = new LauncherDashboardViewModel(edition)
        {
            Config = new()
            {
                ProjectId = "demo", DeploymentMode = mode, ManifestUrl = url ?? "",
                Projects = [new() { ProjectId = "demo", DisplayName = "demo" }]
            }
        };
        await JsonFiles.WriteAsync(configPath, model.Config);
        var window = new MainWindow(new(configPath, LauncherConfigSource.Explicit, false), model, new(), false,
            doctor: mode == "managed-agent" ? (_, _, target, _) => Task.FromResult((
                DoctorPresentation.Complete(new("now", true, "1", "test", []) { Target = target }), (string?)null)) : null);
        window.Show();
        var settings = window.ShowEnterpriseSettings(edition == LauncherEdition.Developer);
        if (edition == LauncherEdition.General)
            Find<TabControl>(settings, "settings-tabs")!.SelectedIndex = 3;
        Find<Button>(settings, "settings-readiness")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var dialog = Assert.Single(window.OwnedWindows, owned => Find<TextBlock>(owned, "readiness-summary") is not null);
        try
        {
            await WaitForDiagnosisAsync(dialog);
            var details = Find<Expander>(dialog, "readiness-connection-details");
            Assert.Null(Find<Button>(dialog, "readiness-copy-server-address"));
            Assert.DoesNotContain("example.test", DialogText(dialog));
            if (expected is null)
            {
                Assert.Null(details);
                return;
            }

            Assert.NotNull(details);
            Assert.False(details.IsExpanded);
            details.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains(expected, DialogText(dialog));
            Assert.DoesNotContain("fixture-secret", DialogText(dialog));
            Assert.DoesNotContain("/catalog", DialogText(dialog));
            var copy = Find<Button>(dialog, "readiness-copy-server-address");
            Assert.NotNull(copy);
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(expected, await dialog.Clipboard!.TryGetTextAsync());
            Assert.Equal("서버 주소를 복사했습니다.", Find<TextBlock>(dialog, "readiness-copy-feedback")!.Text);
            details.IsExpanded = false;
            Assert.Null(Find<Button>(dialog, "readiness-copy-server-address"));
            Assert.DoesNotContain(expected, DialogText(dialog));
        }
        finally { dialog.Close(); settings.Close(); window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData("invalid support id")]
    [InlineData("DT-FIXTURE")]
    public async Task SupportIdCopyRequiresAValidIdAndReportsSuccess(string? id)
    {
        var model = new LauncherDashboardViewModel { Config = new() { ProjectId = "demo" } };
        var window = new MainWindow(new("missing.json", LauncherConfigSource.Explicit, false), model, new(), false,
            doctor: (_, _, _, _) => Task.FromResult((new DoctorReport("now", true, "1", "test", []) { SupportId = id }, (string?)null)));
        window.Show();
        var dialog = window.ShowReadinessDialog();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var copy = Find<Button>(dialog, "readiness-copy")!;
            var support = Find<TextBox>(dialog, "readiness-support")!;
            var valid = id == "DT-FIXTURE";
            Assert.Equal(valid, copy.IsVisible);
            Assert.Equal(valid, support.IsVisible);
            await dialog.Clipboard!.SetTextAsync("previous");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(valid ? id : "previous", await dialog.Clipboard.TryGetTextAsync());
            Assert.Equal(valid ? "지원 ID를 복사했습니다." : "", Find<TextBlock>(dialog, "readiness-copy-feedback")!.Text);
        }
        finally { dialog.Close(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task UnavailableClipboardShowsTheSharedFailureGuidance()
    {
        var feedback = new TextBlock();
        await MainWindow.CopySupportTextAsync(null, feedback, "DT-FIXTURE", "지원 ID를");
        Assert.Equal("지원 ID를 복사할 수 없습니다. 다시 시도해 주세요.", feedback.Text);
    }

    [AvaloniaFact]
    public async Task ReplacedConfigAtSamePathUsesTheOriginFromTheDiagnosticSnapshot()
    {
        using var folder = new TestDirectory();
        var path = Path.Combine(folder.Path, "launcher.json");
        var config = new LauncherConfig
        {
            ProjectId = "demo",
            CatalogUrl = "https://original.example.test:8443/catalog",
            Projects = [new() { ProjectId = "demo", DisplayName = "demo" }]
        };
        await JsonFiles.WriteAsync(path, config);
        var window = new MainWindow(new(path, LauncherConfigSource.Explicit, false), null, new(), false);
        window.Show();
        try
        {
            config.CatalogUrl = "https://replacement.example.test:9443/catalog?fixture=secret";
            await JsonFiles.WriteAsync(path, config);
            var dialog = window.ShowReadinessDialog();
            try
            {
                await WaitForDiagnosisAsync(dialog);
                var details = Find<Expander>(dialog, "readiness-connection-details");
                Assert.NotNull(details);
                details.IsExpanded = true;
                var copy = Find<Button>(dialog, "readiness-copy-server-address");
                Assert.NotNull(copy);
                copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                const string expected = "https://replacement.example.test:9443";
                Assert.Equal(expected, await dialog.Clipboard!.TryGetTextAsync());
                Assert.Contains(expected, DialogText(dialog));
                Assert.DoesNotContain("original.example.test", DialogText(dialog));
                Assert.DoesNotContain("secret", DialogText(dialog));
            }
            finally { dialog.Close(); }
        }
        finally { window.Close(); }
    }

    private static async Task WaitForDiagnosisAsync(Window dialog)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (string.IsNullOrEmpty(Find<TextBox>(dialog, "readiness-support")?.Text))
            await Task.Delay(10, timeout.Token);
    }

    private sealed class TestDirectory : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("uedt-readiness-ui-");
        public string Path => _directory.FullName;
        public void Dispose() => _directory.Delete(recursive: true);
    }

    private static T? Find<T>(Window dialog, string id) where T : Control =>
        dialog.GetLogicalDescendants().OfType<T>().Distinct().SingleOrDefault(x => AutomationProperties.GetAutomationId(x) == id);

    private static string DialogText(Window dialog) =>
        string.Join('\n', dialog.GetLogicalDescendants().OfType<TextBlock>().Select(x => x.Text));

    [Theory]
    [InlineData(System.Net.HttpStatusCode.Unauthorized)]
    [InlineData(System.Net.HttpStatusCode.Forbidden)]
    public void MainUserErrorIncludesBothCauseAndAdministratorAction(System.Net.HttpStatusCode status)
    {
        var error = LauncherUiError.From(new HttpRequestException("Bearer sentinel", null, status));
        Assert.Contains("관리자", error.Message);
        Assert.DoesNotContain("sentinel", error.Message);
        Assert.NotNull(error.SupportId);
    }
    [AvaloniaTheory]
    [InlineData("portable")]
    [InlineData("managed-agent")]
    public void DiagnosticDialogDoesNotChangeMainInstallationOrRuntimeState(string mode)
    {
        var model = new LauncherDashboardViewModel { Config = new() { ProjectId = "demo", DeploymentMode = mode }, GeneralState = GeneralLauncherState.RuntimeBlocked };
        var report = DoctorPresentation.Complete(new("now", false, "1", "test", [DoctorPresentation.Failure("catalog", new HttpRequestException("sentinel-secret", null, System.Net.HttpStatusCode.Unauthorized), "agent")]) { SupportId = "support-proof" });
        var calls = 0;
        var window = new MainWindow(new("missing.json", LauncherConfigSource.Explicit, false), model, new(), false,
            doctor: (_, online, _, _) => { Assert.False(online); calls++; return Task.FromResult((report, (string?)null)); });
        window.Show(); var dialog = window.ShowReadinessDialog();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, calls); Assert.Equal(GeneralLauncherState.RuntimeBlocked, model.GeneralState);
            var text = string.Join('\n', dialog.GetLogicalDescendants().OfType<TextBlock>().Select(x => x.Text));
            Assert.Contains("PC 인증", text); Assert.DoesNotContain("sentinel-secret", text);
            Assert.Equal("support-proof", dialog.GetLogicalDescendants().OfType<TextBox>().Single().Text);
        }
        finally { dialog.Close(); window.Close(); }
    }

    [AvaloniaFact]
    public void DiagnosticExceptionShowsActionOnceWithoutSecret()
    {
        var model = new LauncherDashboardViewModel { Config = new() { ProjectId = "demo" } };
        var window = new MainWindow(new("missing.json", LauncherConfigSource.Explicit, false), model, new(), false,
            doctor: (_, _, _, _) => Task.FromException<(DoctorReport, string?)>(new HttpRequestException("Bearer sentinel", null, System.Net.HttpStatusCode.Forbidden)));
        window.Show(); var dialog = window.ShowReadinessDialog();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var text = string.Join('\n', dialog.GetLogicalDescendants().OfType<TextBlock>().Select(x => x.Text));
            var action = LauncherGuidance.For("access-denied").NextAction;
            Assert.Equal(1, text.Split(action, StringSplitOptions.None).Length - 1);
            Assert.DoesNotContain("sentinel", text);
        }
        finally { dialog.Close(); window.Close(); }
    }

    [AvaloniaFact]
    public async Task LateDiagnosticResultIsDiscardedAfterSelectionChange()
    {
        var pending = new TaskCompletionSource<(DoctorReport, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var model = new LauncherDashboardViewModel { Config = new() { ProjectId = "demo", ManifestUrl = "https://example.test" } };
        var window = new MainWindow(new("missing.json", LauncherConfigSource.Explicit, false), model, new(), false,
            doctor: (_, _, _, _) => pending.Task);
        window.Show(); var dialog = window.ShowReadinessDialog();
        try
        {
            model.Config.Channel = "beta";
            pending.SetResult((DoctorPresentation.Complete(new("now", true, "1", "test", []) { SupportId = "old-selection" }), "https://example.test:443"));
            await pending.Task; await Task.Yield(); Dispatcher.UIThread.RunJobs();
            var summary = dialog.GetLogicalDescendants().OfType<TextBlock>().Single(x => AutomationProperties.GetAutomationId(x) == "readiness-summary");
            Assert.Contains("선택", summary.Text);
            Assert.DoesNotContain(dialog.GetLogicalDescendants().OfType<TextBox>(), x => x.Text == "old-selection");
            Assert.Null(Find<Expander>(dialog, "readiness-connection-details"));
            Assert.DoesNotContain("example.test", DialogText(dialog));
        }
        finally { dialog.Close(); window.Close(); }
    }

    [AvaloniaFact]
    public void ClosingDiagnosticDialogCancelsOnlyItsRequest()
    {
        CancellationToken captured = default;
        var model = new LauncherDashboardViewModel { Config = new() { ProjectId = "demo" } };
        var window = new MainWindow(new("missing.json", LauncherConfigSource.Explicit, false), model, new(), false,
            doctor: (_, _, _, token) => { captured = token; return Task.Delay(Timeout.Infinite, token).ContinueWith<(DoctorReport, string?)>(_ => throw new OperationCanceledException(token), token); });
        window.Show(); var dialog = window.ShowReadinessDialog();
        dialog.Close(); Dispatcher.UIThread.RunJobs();
        Assert.True(captured.IsCancellationRequested); Assert.False(model.Running);
        window.Close();
    }
}
