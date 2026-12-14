using System.Net;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Microsoft.AspNetCore.Builder;
using UeDtLauncher.Distribution;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection("Device authentication settings")]
public sealed class EnrollmentWizardTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "uedt-wizard-" + Guid.NewGuid().ToString("N"));
    private readonly string? originalRoot = Environment.GetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT");

    public EnrollmentWizardTests() => Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", root);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CliWizardCreatesShortcutsAfterConfirmedRegistration(bool partialFailure)
    {
        if (!OperatingSystem.IsWindows()) return;
        var output = Path.Combine(root, "launcher.json");
        var (profile, session, application) = await StartAuthorizedEnrollmentAsync(root);
        await using var server = application;
        using var transcript = new StringWriter();
        var code = await Program.RunEnrollmentWizardAsync(
            ["finish", "--profile", profile, "--session", session, "--output", output],
            transcript, path => CompleteWithFixtureShortcuts(path, partialFailure));

        Assert.Equal(0, code);
        Assert.Contains("등록을 확인하고 런처 구성을 저장했습니다.", transcript.ToString());
        Assert.True(File.Exists(output));
        AssertShortcutResult(transcript.ToString(), partialFailure);
    }

    [Theory]
    [InlineData("{\"clientProfile\":\"general\"}", true)]
    [InlineData("{broken", false)]
    [InlineData("{\"clientProfile\":\"developer\"}", false)]
    public async Task ConfirmedRegistrationDisambiguatesOnlyWithVerifiedPreviousConfiguration(string previousConfiguration,
        bool verified)
    {
        if (!OperatingSystem.IsWindows()) return;
        var fixture = Path.Combine(root, "shortcut-fixture");
        WindowsPortableStorage.EnsurePrivateDirectory(fixture);
        var desktop = Directory.CreateDirectory(Path.Combine(fixture, "desktop")).FullName;
        var programs = Directory.CreateDirectory(Path.Combine(fixture, "programs")).FullName;
        var previous = Directory.CreateDirectory(Path.Combine(fixture, "previous")).FullName;
        var existingExecutable = Path.Combine(previous, "UeDtLauncher.exe");
        var newExecutable = Path.Combine(fixture, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, existingExecutable);
        File.Copy(ConsoleStreamsTests.Launcher, newExecutable);
        var oldConfig = Path.Combine(previous, "launcher.json");
        File.WriteAllText(oldConfig, previousConfiguration);
        var linkPath = Path.Combine(desktop, "DT Launcher.lnk");
        using (var link = new WindowsShellLink
        {
            TargetPath = existingExecutable, Arguments = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(oldConfig),
            WorkingDirectory = previous, Description = "UE-DT Launcher per-user shortcut"
        }) link.Save(linkPath);
        foreach (var path in new[] { existingExecutable, newExecutable, oldConfig, linkPath })
            LauncherShortcutTests.SetCurrentOwner(path);
        using (var identity = WindowsIdentity.GetCurrent())
            Assert.Equal(identity.User, new FileInfo(linkPath).GetAccessControl(AccessControlSections.Owner)
                .GetOwner(typeof(SecurityIdentifier)));
        using (WindowsPortableStorage.OpenUpdateRegistration(existingExecutable)) { }
        using (WindowsPortableStorage.OpenUpdateRegistration(oldConfig)) { }
        Assert.True(WindowsIntegration.SupportsConfigBoundShortcuts(existingExecutable));
        var original = File.ReadAllBytes(linkPath);
        var output = Path.Combine(fixture, "launcher.json");
        var (profile, session, application) = await StartAuthorizedEnrollmentAsync(root);
        await using var server = application;
        var result = await EnrollmentWizard.FinishAsync(profile, session, output, finishShortcuts: path =>
            EnrollmentWizard.CompleteWindowsShortcuts(path, diagnosticRoot: fixture, disambiguateRegistration: true,
                locations: (newExecutable, desktop, programs)));

        Assert.True(result.Confirmed);
        Assert.Equal(original, File.ReadAllBytes(linkPath));
        var fallback = Path.Combine(desktop, WindowsIntegration.DisambiguatedShortcutName("DT Launcher", newExecutable));
        Assert.True(File.Exists(fallback));
        Assert.Contains(fallback, result.Shortcuts?.Notice);
        if (verified)
        {
            Assert.DoesNotContain("손상", result.Shortcuts?.Notice);
        }
        else
        {
            Assert.Contains("손상", result.Shortcuts?.Notice);
            Assert.Contains(oldConfig, result.Shortcuts?.Notice);
            Assert.Contains("정리", result.Shortcuts?.Notice);
        }
    }

    [Fact]
    public async Task ApprovedNewKeyUsesTheExistingCredentialNameAndCannotBeReset()
    {
        var output = Path.Combine(root, "launcher.json");
        var (profile, session, application) = await StartAuthorizedEnrollmentAsync(output + ".enrollment", prepareNewRequest: true);
        await using var server = application;
        var before = await EnrollmentWizard.ReadSessionAsync(session);
        var request = await EnrollmentWizard.PrepareAsync(profile, before.Bundle.ClientId, Path.GetDirectoryName(session)!);
        Assert.NotNull(before.PendingId);
        var permanent = DeviceCredentials.PathFor(before.Bundle.ClientId);
        Assert.False(File.Exists(permanent));
        var beforeBytes = await File.ReadAllBytesAsync(session);
        var blocked = await Assert.ThrowsAsync<CliArgumentException>(() =>
            EnrollmentWizard.ResetAsync(profile, session, output, request.RequestSha256));
        Assert.Contains("먼저 등록 확인", blocked.Message);
        Assert.True(File.Exists(request.RequestPath));
        Assert.Equal(beforeBytes, await File.ReadAllBytesAsync(session));

        var result = await EnrollmentWizard.FinishAsync(profile, session, output, finishShortcuts: _ => new(null));
        Assert.True(result.Confirmed);
        var config = await JsonFiles.ReadAsync<LauncherConfig>(output);
        Assert.Equal(before.Bundle.ClientId, config.Security.CredentialName);
        Assert.True(File.Exists(permanent));
        Assert.Equal(before.Bundle.KeyId, DeviceCredentials.Read(before.Bundle.ClientId).KeyId);
        Assert.Equal(permanent, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(permanent)!, "*.keycred")));
        Assert.True((await EnrollmentWizard.ReadSessionAsync(session)).Confirmed);
        await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.ResetAsync(profile, session, output, request.RequestSha256));
        Assert.True(File.Exists(permanent));
        Assert.True(File.Exists(output));
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShortcutNameConflictPreservesBothLinksAndReportsTheBlockedLocation(bool gui)
    {
        if (!OperatingSystem.IsWindows()) return;
        WindowsPortableStorage.EnsurePrivateDirectory(root);
        var previous = Directory.CreateDirectory(Path.Combine(root, "previous")).FullName;
        var current = Directory.CreateDirectory(Path.Combine(root, "current")).FullName;
        var desktop = Directory.CreateDirectory(Path.Combine(root, "desktop")).FullName;
        var programs = Directory.CreateDirectory(Path.Combine(root, "programs")).FullName;
        var oldExe = Path.Combine(previous, "UeDtLauncher.exe");
        var newExe = Path.Combine(current, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, oldExe);
        File.Copy(ConsoleStreamsTests.Launcher, newExe);
        var previousConfig = Path.Combine(previous, "launcher.json");
        File.WriteAllText(previousConfig, "{broken");
        var original = Path.Combine(desktop, "DT Launcher.lnk");
        using (var link = new WindowsShellLink
        {
            TargetPath = oldExe, Arguments = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(previousConfig),
            WorkingDirectory = previous, Description = "UE-DT Launcher per-user shortcut"
        }) link.Save(original);
        var collision = Path.Combine(desktop, WindowsIntegration.DisambiguatedShortcutName("DT Launcher", newExe, desktop));
        using (var userLink = new WindowsShellLink { TargetPath = Path.Combine(Environment.SystemDirectory, "notepad.exe") })
            userLink.Save(collision);
        foreach (var path in new[] { oldExe, newExe, previousConfig, original, collision })
            LauncherShortcutTests.SetCurrentOwner(path);
        var originalBytes = File.ReadAllBytes(original);
        var collisionBytes = File.ReadAllBytes(collision);

        var output = Path.Combine(current, "launcher.json");
        var (profile, session, application) = await StartAuthorizedEnrollmentAsync(output + ".enrollment");
        await using var server = application;
        EnrollmentShortcuts Complete(string path) =>
            EnrollmentWizard.CompleteWindowsShortcuts(path, diagnosticRoot: root, disambiguateRegistration: true,
                locations: (newExe, desktop, programs));
        string message;
        if (gui)
        {
            var window = new MainWindow(new(output, LauncherConfigSource.Explicit, false), null,
                new() { HasSeenFirstRunGuide = true }, false, preferencesPath: Path.Combine(root, "ui.json"));
            try
            {
                window.Show();
                var enrollment = window.OpenEnrollmentAsync(profile, Complete);
                var dialog = Assert.Single(window.OwnedWindows);
                var finish = EnrollmentControl<Button>(dialog, "enrollment-finish");
                await WaitForAsync(() => finish.IsEnabled);
                finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitForAsync(() => finish.IsEnabled && Equals(finish.Content, "계속"));
                message = EnrollmentControl<SelectableTextBlock>(dialog, "enrollment-status").Text!;
                finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await enrollment.WaitAsync(TimeSpan.FromSeconds(10));
            }
            finally
            {
                foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
                window.Close();
            }
        }
        else
        {
            using var transcript = new StringWriter();
            Assert.Equal(0, await Program.RunEnrollmentWizardAsync(
                ["finish", "--profile", profile, "--session", session, "--output", output], transcript, Complete));
            message = transcript.ToString();
        }

        Assert.True(File.Exists(output));
        Assert.Equal(originalBytes, File.ReadAllBytes(original));
        Assert.Equal(collisionBytes, File.ReadAllBytes(collision));
        Assert.Single(Directory.EnumerateFiles(programs, "*.lnk"));
        Assert.DoesNotContain("새 이름으로 만들었습니다", message);
        Assert.Contains("기존 바로가기 유지", message);
        Assert.Contains(original, message);
        Assert.Contains(previousConfig, message);
        Assert.Contains(collision, message);
        Assert.Contains("다시", message);
    }

    [AvaloniaFact]
    public async Task GuiWizardShowsPartialShortcutFailureAndContinuesWithTheSavedRegistration()
    {
        if (!OperatingSystem.IsWindows()) return;
        var output = Path.Combine(root, "launcher.json");
        var (profile, _, application) = await StartAuthorizedEnrollmentAsync(output + ".enrollment");
        await using var server = application;
        var window = new MainWindow(new(output, LauncherConfigSource.Explicit, false), null,
            new() { HasSeenFirstRunGuide = true }, false, preferencesPath: Path.Combine(root, "ui.json"));
        var preferences = Path.Combine(root, "ui.json");
        var adjacent = Path.Combine(root, "adjacent", "launcher.config.json");
        var selected = Path.Combine(root, "launcher.json");
        using var instance = LauncherGuiInstance.TryReserve(preferences, LauncherEdition.General, configPath: adjacent);
        Assert.NotNull(instance);
        App.BindActivation(instance, window);
        try
        {
            window.Show();
            Assert.True(await Activate(adjacent));
            Assert.False(await Activate(selected));
            var completion = window.OpenEnrollmentAsync(profile, path => CompleteWithFixtureShortcuts(path, partialFailure: true));
            var dialog = Assert.Single(window.OwnedWindows);
            var finish = Assert.Single(dialog.GetLogicalDescendants().OfType<Button>(),
                button => AutomationProperties.GetAutomationId(button) == "enrollment-finish");
            var status = Assert.Single(dialog.GetLogicalDescendants().OfType<TextBlock>(),
                text => AutomationProperties.GetAutomationId(text) == "enrollment-status");
            Assert.IsType<SelectableTextBlock>(status);
            await WaitForAsync(() => finish.IsEnabled);
            finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => finish.IsEnabled && Equals(finish.Content, "계속"));
            AssertShortcutResult(status.Text!, partialFailure: true);
            finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await completion.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.DoesNotContain(dialog, window.OwnedWindows);
            Assert.False(dialog.IsVisible);
            Assert.True(File.Exists(output));
            Assert.True(await Activate(selected));
            Assert.False(await Activate(adjacent));
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
            window.Close();
        }

        Task<bool> Activate(string path) => Task.Run(() =>
            LauncherGuiInstance.ActivateExisting(preferences, LauncherEdition.General, path, TimeSpan.FromSeconds(1)));
    }

    [AvaloniaFact]
    public async Task GuiWizardCopiesThePublicRequestAndRestoresAnUnconfirmedReportOnReentry()
    {
        if (!OperatingSystem.IsWindows()) return;
        var output = Path.Combine(root, "launcher.json");
        var (profile, sessionPath, application) = await StartAuthorizedEnrollmentAsync(output + ".enrollment", authorizeDevice: false);
        await using var server = application;
        var sessionBytes = await File.ReadAllBytesAsync(sessionPath);
        var session = await EnrollmentWizard.ReadSessionAsync(sessionPath);
        var request = EnrollmentWizard.RequestPath(sessionPath, session.Bundle);
        var window = new MainWindow(new(output, LauncherConfigSource.Explicit, false), null,
            new() { HasSeenFirstRunGuide = true }, false, preferencesPath: Path.Combine(root, "ui.json"));
        try
        {
            window.Show();
            var completion = window.OpenEnrollmentAsync(profile);
            var dialog = Assert.Single(window.OwnedWindows);
            var finish = FindControl<Button>(dialog, "enrollment-finish");
            var step = FindControl<TextBlock>(dialog, "enrollment-step");
            await WaitForAsync(() => finish.IsEnabled);
            Assert.Equal("2 / 3 · 관리자에게 전달", step.Text);
            await VerifyCopyAsync(dialog, "enrollment-copy-request-path", request);
            finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => finish.IsEnabled && Equals(finish.Content, "등록 다시 확인"));
            Assert.Equal("3 / 3 · 등록 확인", step.Text);
            Assert.False(File.Exists(output));
            var report = output + ".doctor.json";
            Assert.True(File.Exists(report));
            await VerifyCopyAsync(dialog, "enrollment-copy-report-path", report);
            dialog.Close();
            await completion.WaitAsync(TimeSpan.FromSeconds(10));

            var reopening = window.OpenEnrollmentAsync(profile);
            var restored = Assert.Single(window.OwnedWindows);
            await WaitForAsync(() => FindControl<Button>(restored, "enrollment-copy-report-path").IsVisible);
            Assert.Equal("3 / 3 · 등록 확인", FindControl<TextBlock>(restored, "enrollment-step").Text);
            Assert.Equal(report, FindControl<TextBox>(restored, "enrollment-report-path").Text);
            Assert.Equal(sessionBytes, await File.ReadAllBytesAsync(sessionPath));
            Assert.False(File.Exists(output));
            restored.Close();
            await reopening.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
            window.Close();
        }

        static T FindControl<T>(Window dialog, string id) where T : Control => Assert.Single(
            dialog.GetLogicalDescendants().OfType<T>(), child => AutomationProperties.GetAutomationId(child) == id);

        static async Task VerifyCopyAsync(Window dialog, string buttonId, string expected)
        {
            var clipboard = Assert.IsAssignableFrom<IClipboard>(dialog.Clipboard);
            var button = FindControl<Button>(dialog, buttonId);
            Assert.True(button.IsVisible);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => FindControl<TextBlock>(dialog, "enrollment-copy-feedback").Text == "파일 경로를 복사했습니다.");
            Assert.Equal(expected, await clipboard.TryGetTextAsync());
        }
    }

    [AvaloniaFact]
    public async Task GuiWizardRejectsAnApprovedSessionSubstitutedAfterShowingADifferentRequest()
    {
        if (!OperatingSystem.IsWindows()) return;
        var output = Path.Combine(root, "launcher.json");
        var (profilePath, approvedSession, application) = await StartAuthorizedEnrollmentAsync(Path.Combine(root, "approved"));
        await using var server = application;
        var profile = await EnrollmentWizard.ReadProfileAsync(profilePath);
        var displayed = await WriteSessionAsync("pc-displayed", profile, output + ".enrollment");
        var window = new MainWindow(new(output, LauncherConfigSource.Explicit, false), null,
            new() { HasSeenFirstRunGuide = true }, false, preferencesPath: Path.Combine(root, "ui.json"));
        var shortcutCalls = 0;
        try
        {
            window.Show();
            var operation = window.OpenEnrollmentAsync(displayed.Profile, _ => { shortcutCalls++; return new(null); });
            var dialog = Assert.Single(window.OwnedWindows);
            var finish = EnrollmentControl<Button>(dialog, "enrollment-finish");
            var status = EnrollmentControl<TextBlock>(dialog, "enrollment-status");
            await WaitForAsync(() => finish.IsEnabled);
            Assert.EndsWith("pc-displayed.enroll.json", EnrollmentControl<TextBox>(dialog, "enrollment-request-path").Text);

            File.Copy(approvedSession, displayed.Session, overwrite: true);
            finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForAsync(() => status.Text?.Contains("표시된 등록 요청이 바뀌었습니다.", StringComparison.Ordinal) == true && finish.IsEnabled);

            Assert.False(File.Exists(output));
            Assert.False(File.Exists(output + ".doctor.json"));
            Assert.Empty(Directory.EnumerateFiles(root, "release-public-*.pem"));
            Assert.Equal(0, shortcutCalls);
            dialog.Close();
            await operation.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task GuiWizardStartsAtDeliveryWhenTheSamePcHasANewRequest()
    {
        if (!OperatingSystem.IsWindows()) return;
        var output = Path.Combine(root, "launcher.json");
        var (profile, sessionPath, application) = await StartAuthorizedEnrollmentAsync(output + ".enrollment", authorizeDevice: false);
        await using var server = application;
        var session = await EnrollmentWizard.ReadSessionAsync(sessionPath);
        var previous = await EnrollmentWizard.PrepareAsync(profile, session.Bundle.ClientId, Path.GetDirectoryName(sessionPath)!);
        var failed = await EnrollmentWizard.FinishAsync(profile, sessionPath, output, displayedRequestSha256: previous.RequestSha256);
        Assert.False(failed.Confirmed);
        var reportBytes = await File.ReadAllBytesAsync(failed.ReportPath);
        File.Move(previous.RequestPath, Path.Combine(root, "previous.enroll.json"));
        await JsonFiles.WriteAsync(sessionPath, session with
        { Bundle = session.Bundle with { CreatedAtUtc = session.Bundle.CreatedAtUtc.AddMinutes(1) } });

        var window = new MainWindow(new(output, LauncherConfigSource.Explicit, false), null,
            new() { HasSeenFirstRunGuide = true }, false, preferencesPath: Path.Combine(root, "ui.json"));
        try
        {
            window.Show();
            var operation = window.OpenEnrollmentAsync(profile);
            var dialog = Assert.Single(window.OwnedWindows);
            var finish = EnrollmentControl<Button>(dialog, "enrollment-finish");
            await WaitForAsync(() => finish.IsEnabled);
            Assert.Equal("2 / 3 · 관리자에게 전달", EnrollmentControl<TextBlock>(dialog, "enrollment-step").Text);
            Assert.False(EnrollmentControl<Button>(dialog, "enrollment-copy-report-path").IsVisible);
            Assert.True(EnrollmentControl<Button>(dialog, "enrollment-copy-request-path").IsVisible);
            Assert.NotEqual(previous.RequestSha256, EnrollmentRejection.RequestDigest(await File.ReadAllBytesAsync(previous.RequestPath)));
            Assert.Equal(reportBytes, await File.ReadAllBytesAsync(failed.ReportPath));
            Assert.False(File.Exists(output));
            dialog.Close();
            await operation.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
            window.Close();
        }
    }

    private static T EnrollmentControl<T>(Window dialog, string id) where T : Control => Assert.Single(
        dialog.GetLogicalDescendants().OfType<T>(), child => AutomationProperties.GetAutomationId(child) == id);

    private async Task<(string Profile, string Session, WebApplication Application)> StartAuthorizedEnrollmentAsync(
        string directory, bool authorizeDevice = true, bool prepareNewRequest = false)
    {
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        var origin = $"http://127.0.0.1:{((IPEndPoint)reservation.LocalEndpoint).Port}";
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var profile = new EnrollmentProfile(1, origin, "demo", "prod", "stable", LauncherBuildInfo.Profile, "release-1",
            key.ExportSubjectPublicKeyInfoPem(), EnrollmentWizard.Digest(key.ExportSubjectPublicKeyInfo()));
        (string Profile, string Session) files;
        if (prepareNewRequest)
        {
            reservation.Stop();
            var profilePath = Path.Combine(directory, EnrollmentWizard.ProfileFileName);
            await JsonFiles.WriteAsync(profilePath, profile);
            var prepared = await EnrollmentWizard.PrepareAsync(profilePath, "pc-authorized", directory);
            files = (profilePath, prepared.SessionPath);
        }
        else files = await WriteSessionAsync("pc-authorized", profile, directory);
        var session = await EnrollmentWizard.ReadSessionAsync(files.Session);
        var settings = new DistributionSettings
        {
            Root = Directory.CreateDirectory(Path.Combine(root, "server")).FullName,
            PublicUrl = origin, ListenUrl = origin, AuthenticationMode = "request-signature-v1",
            SigningKeyPath = Path.Combine(root, "signing.pem"), PolicyPath = Path.Combine(root, "policy.json")
        };
        await File.WriteAllTextAsync(settings.SigningKeyPath, key.ExportPkcs8PrivateKeyPem());
        await JsonFiles.WriteAsync(settings.PolicyPath, new AccessPolicy
        {
            Clients = [new() { Id = session.Bundle.ClientId, Addresses = ["127.0.0.1/32"],
                Grants = [new() { ProjectId = "demo", Environment = "prod", Channel = "stable" }] }]
        });
        var store = new IntakeStore(settings);
        if (authorizeDevice)
            new DistributionDeviceKeys(store).Add(session.Bundle.ClientId, new(1, session.Bundle.KeyId, session.Bundle.PublicKeyPem));
        var app = DistributionHttp.CreateApplication(store);
        reservation.Stop();
        try { await app.StartAsync(); }
        catch { await app.DisposeAsync(); throw; }
        return (files.Profile, files.Session, app);
    }

    private EnrollmentShortcuts CompleteWithFixtureShortcuts(string path, bool partialFailure)
    {
        // Confirm both durable files are present before Windows integration starts.
        Assert.True(File.Exists(path));
        using var report = JsonDocument.Parse(File.ReadAllText(path + ".doctor.json"));
        Assert.True(report.RootElement.GetProperty("confirmed").GetBoolean());
        var desktop = Path.Combine(root, "desktop");
        var programs = Path.Combine(root, "programs");
        if (partialFailure) File.WriteAllText(programs, "reserved test file");
        return EnrollmentWizard.CompleteWindowsShortcuts(path, CreateLinks, Path.Combine(root, "shortcut-diagnostics"));

        LauncherShortcutsResult CreateLinks(string config)
        {
            if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
            return WindowsIntegration.CreateLauncherShortcuts(config, ConsoleStreamsTests.Launcher, desktop, programs);
        }
    }

    private void AssertShortcutResult(string text, bool partialFailure)
    {
        var desktop = Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "desktop"), "*.lnk"));
        Assert.True(File.Exists(desktop));
        if (!partialFailure)
        {
            Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "programs"), "*.lnk"));
            Assert.DoesNotContain("지원 ID", text);
            return;
        }
        Assert.Equal("reserved test file", File.ReadAllText(Path.Combine(root, "programs")));
        Assert.Contains("등록을 완료했습니다", text);
        Assert.Contains("shortcuts create --config", text);
        var id = System.Text.RegularExpressions.Regex.Match(text, "지원 ID: ([a-f0-9]{32})").Groups[1].Value;
        Assert.NotEmpty(id);
        var log = Assert.Single(Directory.EnumerateFiles(Path.Combine(root, "shortcut-diagnostics"), "*.json"));
        using var record = JsonDocument.Parse(File.ReadAllText(log));
        Assert.Equal("shortcuts-create:" + id, record.RootElement.GetProperty("source").GetString());
        Assert.Equal("start-menu/storage-failed", record.RootElement.GetProperty("message").GetString());
    }

    private static async Task WaitForAsync(Func<bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!ready()) await Task.Delay(20, timeout.Token);
    }

    [Fact]
    public async Task ReplacedSessionProfileIsRejectedBeforeNetworkOrPublication()
    {
        var input = await WriteSessionAsync("pc-a");
        var session = await JsonFiles.ReadAsync<EnrollmentSession>(input.Session);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var origin = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        await JsonFiles.WriteAsync(input.Session, session with { Profile = MakeProfile(origin) });
        var output = Path.Combine(root, "output", "launcher.json");

        await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.FinishAsync(input.Profile, input.Session, output));

        Assert.False(listener.Pending());
        Assert.False(Directory.Exists(Path.GetDirectoryName(output)));
    }

    [Fact]
    public async Task ResetRequiresExactConfirmationAndBindsCleanupToThePendingRequest()
    {
        var profile = Path.Combine(root, EnrollmentWizard.ProfileFileName);
        var output = Path.Combine(root, "launcher.json");
        var directory = output + ".enrollment";
        using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var approvedProfile = MakeProfile() with { PublicKeyPem = signingKey.ExportSubjectPublicKeyInfoPem(),
            PublicKeySha256 = EnrollmentWizard.Digest(signingKey.ExportSubjectPublicKeyInfo()) };
        await JsonFiles.WriteAsync(profile, approvedProfile);
        var first = await EnrollmentWizard.PrepareAsync(profile, "demo-pc01", directory);
        var before = await File.ReadAllBytesAsync(first.RequestPath);
        var keyPath = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(DeviceCredentials.PathFor("fixture"))!, "*.keycred"));
        var keyBytes = await File.ReadAllBytesAsync(keyPath);
        string[] command = ["reset", "--profile", profile, "--session", first.SessionPath, "--output", output];
        using var messages = new StringWriter();
        var blocked = await Assert.ThrowsAsync<CliArgumentException>(() =>
            Program.RunEnrollmentWizardAsync(command, messages, input: new StringReader("y")));
        Assert.Contains("먼저 등록 확인", blocked.Message);
        var rejection = new EnrollmentRejectionResult(approvedProfile.Validate(), first.RequestSha256,
            EnrollmentRejection.ExistingKey, CanReset: true, DateTimeOffset.UtcNow.AddMinutes(5));
        string Sign(string value) => JsonSerializer.Serialize(new DetachedSignatureEnvelope
        {
            KeyId = approvedProfile.SigningKeyId, Signature = ManifestSignatureVerifier.Sign(value, signingKey.ExportPkcs8PrivateKeyPem())
        }, JsonFiles.Options);
        var wrongReceipt = EnrollmentRejection.EncodeReceipt(rejection with { RequestSha256 = new string('0', 64) }, Sign);
        await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.ResetAsync(profile, first.SessionPath,
            output, first.RequestSha256, wrongReceipt));
        var unsigned = EnrollmentRejection.EncodeReceipt(rejection, _ =>
            JsonSerializer.Serialize(new { keyId = approvedProfile.SigningKeyId, signature = (string?)null }));
        await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.ResetAsync(profile, first.SessionPath,
            output, first.RequestSha256, unsigned));
        var receipt = EnrollmentRejection.EncodeReceipt(rejection, Sign);
        command = [.. command, "--rejection", receipt];
        Assert.Equal(1, await Program.RunEnrollmentWizardAsync(command, messages, input: new StringReader("yes")));
        Assert.Equal(before, await File.ReadAllBytesAsync(first.RequestPath));
        Assert.Equal(keyBytes, await File.ReadAllBytesAsync(keyPath));

        await File.WriteAllTextAsync(first.RequestPath, "another file");
        await Assert.ThrowsAsync<IOException>(() => Program.RunEnrollmentWizardAsync(command, messages, input: new StringReader("y")));
        Assert.Equal("another file", await File.ReadAllTextAsync(first.RequestPath));
        Assert.Equal(keyBytes, await File.ReadAllBytesAsync(keyPath));
        await File.WriteAllBytesAsync(first.RequestPath, before);
        File.Move(first.SessionPath, first.SessionPath + ".verified-reset");
        var interrupted = await EnrollmentWizard.ReadInterruptedResetAsync(approvedProfile, first.SessionPath);
        Assert.True(interrupted?.InterruptedReset);
        await Assert.ThrowsAsync<CliArgumentException>(() =>
            EnrollmentWizard.ResetAsync(profile, first.SessionPath, output, first.RequestSha256));
        Assert.Equal(keyBytes, await File.ReadAllBytesAsync(keyPath));
        Assert.Equal(0, await Program.RunEnrollmentWizardAsync(command, messages, input: new StringReader("y")));
        Assert.False(File.Exists(first.RequestPath));
        Assert.False(File.Exists(first.SessionPath));
        Assert.False(File.Exists(keyPath));
        Assert.Equal(keyBytes, await File.ReadAllBytesAsync(keyPath + ".abandoned"));
        var next = await EnrollmentWizard.PrepareAsync(profile, "demo-pc01b", directory);
        Assert.NotEqual(first.RequestSha256, next.RequestSha256);
        Assert.Equal("demo-pc01b", (await EnrollmentWizard.ReadSessionAsync(next.SessionPath)).Bundle.ClientId);
    }

    [Fact]
    public async Task RealServerRejectionLetsTheClientResetAndSubmitANewName()
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var existing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var baseProfile = MakeProfile() with
        {
            PublicKeyPem = signer.ExportSubjectPublicKeyInfoPem(),
            PublicKeySha256 = EnrollmentWizard.Digest(signer.ExportSubjectPublicKeyInfo())
        };
        var settings = new DistributionSettings
        {
            Root = Directory.CreateDirectory(Path.Combine(root, "store")).FullName,
            PublicUrl = baseProfile.ServerUrl, AuthenticationMode = "request-signature-v1",
            SigningKeyId = baseProfile.SigningKeyId, SigningKeyPath = Path.Combine(root, "private.pem"),
            PolicyPath = Path.Combine(root, "policy.json")
        };
        var settingsPath = Path.Combine(root, "server.json");
        await File.WriteAllTextAsync(settings.SigningKeyPath, signer.ExportPkcs8PrivateKeyPem());
        await JsonFiles.WriteAsync(settings.PolicyPath, new AccessPolicy());
        await JsonFiles.WriteAsync(settingsPath, settings);
        var store = new IntakeStore(settings);
        new DistributionDeviceKeys(store).Add("lab-pc01", new(1, "lab-pc01-key", existing.ExportSubjectPublicKeyInfoPem()));

        var profile = Path.Combine(root, EnrollmentWizard.ProfileFileName);
        var output = Path.Combine(root, "client", "launcher.config.json");
        var directory = output + ".enrollment";
        await JsonFiles.WriteAsync(profile, baseProfile);
        var old = await EnrollmentWizard.PrepareAsync(profile, "lab-pc01", directory);
        using var response = new StringWriter();
        using var errors = new StringWriter();
        Assert.Equal(1, await ClientEnrollment.RunAsync(
            ["--request", old.RequestPath, "--address", "192.0.2.7", "--grant", "demo:prod:stable", "--dry-run", "--config", settingsPath],
            response, errors));
        var receipt = Assert.Single(response.ToString().Split(Environment.NewLine),
            line => line.StartsWith(EnrollmentRejection.ReceiptPrefix, StringComparison.Ordinal));
        var result = EnrollmentWizard.ReadRejection(baseProfile, old.RequestSha256, receipt);
        Assert.Equal(EnrollmentRejection.ExistingKey, result.Reason);
        Assert.Equal(old.RequestSha256, result.RequestSha256);
        Assert.True(result.CanReset);
        Assert.True(EnrollmentWizard.ReadRejection(baseProfile, old.RequestSha256.ToLowerInvariant(), receipt).CanReset);
        await EnrollmentWizard.ResetAsync(profile, old.SessionPath, output, old.RequestSha256, receipt);
        Assert.False(File.Exists(old.RequestPath));
        Assert.False(File.Exists(old.SessionPath));
        var next = await EnrollmentWizard.PrepareAsync(profile, "lab-pc01b", directory);
        var options = new EnrollmentOptions(settingsPath, "", "", ["demo:prod:stable"], true, false, next.RequestPath, Address: "192.0.2.7");
        var confirmation = await ClientEnrollment.RunSingleAsync(settings, options, TextWriter.Null);
        await ClientEnrollment.RunSingleAsync(settings, options with { DryRun = false, Confirmation = confirmation }, TextWriter.Null);
        Assert.Contains(new DistributionDeviceKeys(store).List(), key => key.KeyId == "lab-pc01b-key" && key.ClientId == "lab-pc01b");
    }

    [Fact]
    public async Task RejectionResetRemovesObservedAddressRequestFile()
    {
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var baseProfile = MakeProfile() with
        {
            PublicKeyPem = signer.ExportSubjectPublicKeyInfoPem(),
            PublicKeySha256 = EnrollmentWizard.Digest(signer.ExportSubjectPublicKeyInfo())
        };
        var profile = Path.Combine(root, EnrollmentWizard.ProfileFileName);
        var output = Path.Combine(root, "client", "launcher.config.json");
        var directory = output + ".enrollment";
        await JsonFiles.WriteAsync(profile, baseProfile);

        var draft = await EnrollmentWizard.PrepareAsync(profile, "lab-pc-obs", directory, publishRequest: false);
        var session = await EnrollmentWizard.ReadSessionAsync(draft.SessionPath);
        var observedBundle = session.Bundle with
        {
            Observation = new EnrollmentObservation("172.20.0.5", DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "fixture-proof")
        };
        var observedSession = session with { Bundle = observedBundle, Draft = false };
        await JsonFiles.WritePrivateAsync(draft.SessionPath, observedSession);
        var observedRequestPath = EnrollmentWizard.RequestPath(draft.SessionPath, observedBundle);
        Assert.Equal("lab-pc-obs@172.20.0.5.enroll.json", Path.GetFileName(observedRequestPath));
        var requestBytes = JsonSerializer.SerializeToUtf8Bytes(observedBundle, JsonFiles.Options);
        await File.WriteAllBytesAsync(observedRequestPath, requestBytes);
        var requestSha = EnrollmentRejection.RequestDigest(requestBytes);
        var rejection = new EnrollmentRejectionResult(baseProfile.Validate(), requestSha,
            EnrollmentRejection.ExistingKey, CanReset: true, DateTimeOffset.UtcNow.AddMinutes(5));
        string Sign(string value) => JsonSerializer.Serialize(new DetachedSignatureEnvelope
        {
            KeyId = baseProfile.SigningKeyId, Signature = ManifestSignatureVerifier.Sign(value, signer.ExportPkcs8PrivateKeyPem())
        }, JsonFiles.Options);
        var receipt = EnrollmentRejection.EncodeReceipt(rejection, Sign);

        await EnrollmentWizard.ResetAsync(profile, draft.SessionPath, output, requestSha, receipt);
        Assert.False(File.Exists(observedRequestPath));
        Assert.False(File.Exists(draft.SessionPath));

        var next = await EnrollmentWizard.PrepareAsync(profile, "lab-pc-obs-new", directory);
        Assert.True(File.Exists(next.RequestPath));
        Assert.Single(Directory.GetFiles(directory, "*.enroll.json"), next.RequestPath);
    }

    [Fact]
    public async Task DraftCanBeResetBeforePublicRequestIsCreated()
    {
        var profile = Path.Combine(root, EnrollmentWizard.ProfileFileName);
        var output = Path.Combine(root, "launcher.json");
        await JsonFiles.WriteAsync(profile, MakeProfile());
        var draft = await EnrollmentWizard.PrepareAsync(profile, "demo-pc01", output + ".enrollment", publishRequest: false);
        Assert.False(draft.Published);
        Assert.False(File.Exists(draft.RequestPath));
        await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.FinishAsync(profile, draft.SessionPath, output));
        await EnrollmentWizard.ResetAsync(profile, draft.SessionPath, output, draft.RequestSha256);
        Assert.False(File.Exists(draft.SessionPath));
        var next = await EnrollmentWizard.PrepareAsync(profile, "demo-pc01b", output + ".enrollment");
        Assert.True(next.Published);
        Assert.True(File.Exists(next.RequestPath));
    }

    [Fact]
    public async Task ResetPreservesPublishedConfigurationAndPreviouslyApprovedSession()
    {
        var profile = Path.Combine(root, EnrollmentWizard.ProfileFileName);
        var output = Path.Combine(root, "launcher.json");
        await JsonFiles.WriteAsync(profile, MakeProfile());
        var request = await EnrollmentWizard.PrepareAsync(profile, "demo-pc01", output + ".enrollment");
        var session = await EnrollmentWizard.ReadSessionAsync(request.SessionPath);
        await File.WriteAllTextAsync(output, "preserve-existing");
        await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.ResetAsync(profile, request.SessionPath, output, request.RequestSha256));
        Assert.Equal("preserve-existing", await File.ReadAllTextAsync(output));
        await JsonFiles.WriteAsync(request.SessionPath, session with { Confirmed = true });
        var otherOutput = Path.Combine(root, "different-launcher.json");
        await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.ResetAsync(profile, request.SessionPath, otherOutput, request.RequestSha256));
        Assert.True(File.Exists(request.RequestPath));
        Assert.True((await EnrollmentWizard.ReadSessionAsync(request.SessionPath)).Confirmed);
    }

    [Theory]
    [InlineData(EnrollmentRejection.ExistingName)]
    [InlineData(EnrollmentRejection.RevokedName)]
    [InlineData(EnrollmentRejection.ExistingKey)]
    [InlineData(EnrollmentRejection.DifferentRegistration)]
    public void WizardShowsTheExactKnownOperatorReason(string reason)
    {
        Assert.Equal(reason, EnrollmentRejection.NameConflictReason(" " + reason + " "));
        Assert.Null(EnrollmentRejection.NameConflictReason("온라인 연결 실패"));
    }

    [Fact]
    public async Task ExistingBearerNamePreventsKeyCreation()
    {
        var profile = Path.Combine(root, EnrollmentWizard.ProfileFileName);
        await JsonFiles.WriteAsync(profile, MakeProfile());
        CredentialStore.Save("existing", "fixture-token");
        var output = Path.Combine(root, "request");

        var failure = await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.PrepareAsync(profile, "existing", output));

        Assert.Contains("다른 PC 이름", failure.Message);
        Assert.Equal("fixture-token", CredentialStore.Read("existing"));
        Assert.False(File.Exists(DeviceCredentials.PathFor("existing")));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task DifferentSigningKeyIdGivesNextActionWithoutReplacingKey()
    {
        var profile = Path.Combine(root, EnrollmentWizard.ProfileFileName);
        await JsonFiles.WriteAsync(profile, MakeProfile());
        DeviceCredentials.Generate("existing", "operator-assigned");
        var path = DeviceCredentials.PathFor("existing");
        var original = File.ReadAllBytes(path);
        var output = Path.Combine(root, "request");

        var failure = await Assert.ThrowsAsync<CliArgumentException>(() => EnrollmentWizard.PrepareAsync(profile, "existing", output));

        Assert.Contains("다른 PC 이름", failure.Message);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task DifferentSessionsCannotReplaceEachOthersReport()
    {
        var first = await WriteSessionAsync("pc-a");
        var second = await WriteSessionAsync("pc-b");
        var output = Path.Combine(root, "launcher.json");
        var referenceFirst = await EnrollmentWizard.FinishAsync(first.Profile, first.Session, Path.Combine(root, "reference-a.json"));
        var referenceSecond = await EnrollmentWizard.FinishAsync(second.Profile, second.Session, Path.Combine(root, "reference-b.json"));
        var results = await Task.WhenAll(CompleteAsync(first), CompleteAsync(second));
        Assert.Single(results, result => result);

        var winner = results[0] ? first : second;
        var loser = results[0] ? second : first;
        var report = output + ".doctor.json";
        var owned = await File.ReadAllBytesAsync(report);
        Assert.False(await CompleteAsync(loser));
        Assert.Equal(owned, await File.ReadAllBytesAsync(report));
        using var document = JsonDocument.Parse(owned);
        using var reference = JsonDocument.Parse(await File.ReadAllBytesAsync((results[0] ? referenceFirst : referenceSecond).ReportPath));
        Assert.Equal(reference.RootElement.GetProperty("configurationSha256").GetString(),
            document.RootElement.GetProperty("configurationSha256").GetString());
        Assert.True(await CompleteAsync(winner));

        async Task<bool> CompleteAsync((string Profile, string Session) input)
        {
            try
            {
                var result = await EnrollmentWizard.FinishAsync(input.Profile, input.Session, output,
                    finishShortcuts: _ => throw new InvalidOperationException("Unconfirmed enrollment cannot create shortcuts"));
                Assert.False(result.Confirmed);
                return true;
            }
            catch (Exception error) when (error is CliArgumentException or IOException) { return false; }
        }
    }

    private async Task<(string Profile, string Session)> WriteSessionAsync(string name, EnrollmentProfile? profile = null,
        string? directory = null)
    {
        directory ??= Path.Combine(root, name);
        var profilePath = Path.Combine(directory, EnrollmentWizard.ProfileFileName);
        var sessionPath = Path.Combine(directory, EnrollmentWizard.SessionFileName);
        profile ??= MakeProfile();
        await JsonFiles.WriteAsync(profilePath, profile);
        var device = DeviceCredentials.Generate(name, name + "-key");
        var bundle = new DeviceEnrollmentBundle(1, name, device.KeyId, device.PublicKeyPem, "fixture", [], DateTimeOffset.UtcNow);
        await JsonFiles.WriteAsync(sessionPath, new EnrollmentSession(1, LauncherBuildInfo.Platform, profile, bundle));
        return (profilePath, sessionPath);
    }

    private static EnrollmentProfile MakeProfile(string origin = "http://127.0.0.1:1")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new(1, origin, "demo", "prod", "stable", "general", "release-1",
            key.ExportSubjectPublicKeyInfoPem(), EnrollmentWizard.Digest(key.ExportSubjectPublicKeyInfo()));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", originalRoot);
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}
