using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class WindowsFirstInstallUxTests
{
    private const string TestVersion = "2.0.0";
    private static readonly string TestCommit = new('a', 40);

    [AvaloniaFact]
    public async Task Fix160_1_EnrollmentStepStaysAtStep1UntilRequestFilePublished()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("fix160-step1");
        var (profilePath, configPath) = CreateEnrollmentFixture(root.Path);
        var window = new MainWindow(new(configPath, LauncherConfigSource.Explicit, false), null, new(), false,
            preferencesPath: Path.Combine(root.Path, "ui.json"));
        try
        {
            window.Show();
            var dialogTask = window.OpenEnrollmentAsync(profilePath, firstLaunch: false);
            var dialog = await WaitForOwnedDialogAsync(window, "Windows 런처 클라이언트 등록");
            await WaitUntilAsync(() => FindByName<Button>(dialog, "enrollment-prepare")?.IsEnabled == true);

            Assert.Equal("1 / 3 · 요청 만들기", FindByName<TextBlock>(dialog, "enrollment-step")?.Text);

            // Create draft -> must stay at 1 / 3, open-folder button must stay hidden
            FindByName<TextBox>(dialog, "enrollment-pc-name")!.Text = "fix160-pc01";
            ClickButton(FindByName<Button>(dialog, "enrollment-prepare")!);
            await WaitUntilAsync(() => FindByName<Button>(dialog, "enrollment-publish")?.IsVisible == true);

            Assert.Equal("1 / 3 · 요청 만들기", FindByName<TextBlock>(dialog, "enrollment-step")?.Text);
            Assert.False(FindByName<Button>(dialog, "enrollment-open-request-folder")?.IsVisible ?? true);
            await CaptureLayoutsAsync(dialog, "enrollment-draft", 420);

            // Close and reopen draft -> must still be 1 / 3
            dialog.Close();
            await dialogTask;

            dialogTask = window.OpenEnrollmentAsync(profilePath, firstLaunch: false);
            dialog = await WaitForOwnedDialogAsync(window, "Windows 런처 클라이언트 등록");
            await WaitUntilAsync(() => FindByName<Button>(dialog, "enrollment-publish")?.IsVisible == true);
            Assert.Equal("1 / 3 · 요청 만들기", FindByName<TextBlock>(dialog, "enrollment-step")?.Text);

            dialog.Close();
            await dialogTask;
            var session = Path.Combine(configPath + ".enrollment", EnrollmentWizard.SessionFileName);
            File.Move(session, session + ".verified-reset");
            dialogTask = window.OpenEnrollmentAsync(profilePath, firstLaunch: false);
            dialog = await WaitForOwnedDialogAsync(window, "Windows 런처 클라이언트 등록");
            await WaitUntilAsync(() => FindByName<Button>(dialog, "enrollment-reset")?.IsVisible == true);
            Assert.Equal("1 / 3 · 요청 만들기", FindByName<TextBlock>(dialog, "enrollment-step")?.Text);
            Assert.False(FindByName<Button>(dialog, "enrollment-open-request-folder")?.IsVisible);
            await CaptureLayoutsAsync(dialog, "enrollment-interrupted-reset", 420);
            dialog.Close();
            await dialogTask;
            File.Move(session + ".verified-reset", session);
            dialogTask = window.OpenEnrollmentAsync(profilePath, firstLaunch: false);
            dialog = await WaitForOwnedDialogAsync(window, "Windows 런처 클라이언트 등록");
            await WaitUntilAsync(() => FindByName<Button>(dialog, "enrollment-publish")?.IsVisible == true);

            // Publish request -> now transitions to 2 / 3 and shows [폴더 열기]
            ClickButton(FindByName<Button>(dialog, "enrollment-publish")!);
            await WaitUntilAsync(() => FindByName<TextBox>(dialog, "enrollment-request-path")?.IsVisible == true);
            Assert.Equal("2 / 3 · 관리자에게 전달", FindByName<TextBlock>(dialog, "enrollment-step")?.Text);
            await CaptureLayoutsAsync(dialog, "enrollment-published", 420);

            dialog.Close();
            await dialogTask;
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Fix160_2_OpenRequestFolderHandlesCommaSpaceKoreanAndFailureGuidance()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("fix160, 공백 한글 폴더");
        var (profilePath, configPath) = CreateEnrollmentFixture(root.Path);
        string? openedPath = null;
        var shouldFail = false;

        var window = new MainWindow(new(configPath, LauncherConfigSource.Explicit, false), null, new(), false,
            preferencesPath: Path.Combine(root.Path, "ui.json"))
        {
            SelectEnrollmentRequestInExplorerForTest = path =>
            {
                if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
                if (shouldFail) throw new IOException("simulated explorer failure");
                WindowsIntegration.SelectFileInExplorer(path, item =>
                {
                    Assert.NotEqual(IntPtr.Zero, item);
                    return 0;
                });
                openedPath = path;
            }
        };
        try
        {
            window.Show();
            var dialogTask = window.OpenEnrollmentAsync(profilePath, firstLaunch: false);
            var dialog = await WaitForOwnedDialogAsync(window, "Windows 런처 클라이언트 등록");
            await WaitUntilAsync(() => FindByName<Button>(dialog, "enrollment-prepare")?.IsEnabled == true);

            FindByName<TextBox>(dialog, "enrollment-pc-name")!.Text = "fix160-pc02";
            ClickButton(FindByName<Button>(dialog, "enrollment-prepare")!);
            await WaitUntilAsync(() => FindByName<Button>(dialog, "enrollment-publish")?.IsVisible == true);
            ClickButton(FindByName<Button>(dialog, "enrollment-publish")!);
            await WaitUntilAsync(() => FindByName<TextBox>(dialog, "enrollment-request-path")?.IsVisible == true);

            var requestPath = FindByName<TextBox>(dialog, "enrollment-request-path")!.Text!;
            Assert.Contains("fix160, 공백 한글 폴더", requestPath);
            Assert.True(File.Exists(requestPath));

            // The real Windows Shell parser resolves the path. The final Explorer call is replaced.
            var openButton = Assert.IsType<Button>(FindByName<Button>(dialog, "enrollment-open-request-folder"));
            ClickButton(openButton);
            await WaitUntilAsync(() => (FindByName<TextBlock>(dialog, "enrollment-copy-feedback")?.Text ?? "").Contains("열었습니다"));
            Assert.Equal(requestPath, openedPath);

            // 3) Button click failure -> guides user to copy path
            openedPath = null;
            shouldFail = true;
            ClickButton(openButton);
            await WaitUntilAsync(() => (FindByName<TextBlock>(dialog, "enrollment-copy-feedback")?.Text ?? "").Contains("경로 복사"));
            Assert.Contains("요청 파일 경로 복사", FindByName<TextBlock>(dialog, "enrollment-copy-feedback")?.Text ?? "");

            dialog.Close();
            await dialogTask;
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Fix160_3_UnregisteredMainScreenShowsOnlyRegistrationNoticeAndCorruptedConfigKeepsError()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("fix160-unreg");
        var missingConfig = Path.Combine(root.Path, "launcher.config.json");
        var (profilePath, _) = CreateEnrollmentFixture(root.Path);

        // 1) Unregistered general screen (FileNotFoundException + enrollment available)
        var unregistered = new MainWindow(new(missingConfig, LauncherConfigSource.Missing, false), null, new(), false,
            preferencesPath: Path.Combine(root.Path, "ui-unreg.json"), enrollmentProfilePath: profilePath);
        try
        {
            unregistered.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(FindByName<TextBlock>(unregistered, "unregistered-notice"));
            Assert.Equal("Windows 런처 클라이언트 등록이 아직 끝나지 않았습니다", FindByName<TextBlock>(unregistered, "unregistered-notice")!.Text);
            Assert.NotNull(FindByName<Button>(unregistered, "open-enrollment"));
            Assert.Null(FindByName<Control>(unregistered, "deployment-catalog-error"));
            Assert.Null(FindByName<Control>(unregistered, "startup-failure"));
            Assert.Null(FindByName<Control>(unregistered, "error-details"));
            Assert.Null(FindByName<Control>(unregistered, "launcher-update-check"));
            await CaptureLayoutsAsync(unregistered, "registration-deferred", 640);
        }
        finally
        {
            unregistered.Close();
        }

        // 2) Corrupted config (exists, invalid JSON) -> must NOT show unregistered-notice, must keep error
        var brokenConfig = Path.Combine(root.Path, "broken.config.json");
        File.WriteAllText(brokenConfig, "{not-valid-json");
        var corrupted = new MainWindow(new(brokenConfig, LauncherConfigSource.Explicit, true), null, new(), false,
            preferencesPath: Path.Combine(root.Path, "ui-broken.json"), enrollmentProfilePath: profilePath);
        try
        {
            corrupted.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(FindByName<Control>(corrupted, "unregistered-notice"));
            Assert.Null(FindByName<Control>(corrupted, "open-enrollment"));
            Assert.NotNull(FindByName<Control>(corrupted, "error-details"));
            await CaptureLayoutsAsync(corrupted, "registration-corrupted", 640, checkTextLayout: false);
        }
        finally
        {
            corrupted.Close();
        }
    }

    [AvaloniaFact]
    public async Task Fix160_4a_FirstRunGuideShowsOnceAfterFirstLaunchUpdateCheckCompletes()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("fix160-guide");
        var config = Path.Combine(root.Path, "launcher.config.json");
        await File.WriteAllTextAsync(config, "{}");
        var profile = Path.Combine(root.Path, "company-enrollment.json");
        await File.WriteAllTextAsync(profile, "{}");
        await WindowsFirstLaunch.RememberProfileAsync(config, profile);

        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new MainWindow(new(config, LauncherConfigSource.Explicit, true), null, new(), false,
            preferencesPath: Path.Combine(root.Path, "ui.json"))
        {
            VerifyUpdateForTest = (_, _) =>
            {
                done.TrySetResult(true);
                return Task.FromResult(new Program.UpdateCheckResult(0, Slot: "base", Doctor: "ok", CheckedVersion: "1.2.2"));
            }
        };
        try
        {
            window.Show();
            window.ShowLauncherUpdateCheck(requireFirstLaunchBase: true);
            await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await WaitUntilAsync(() => OperatingSystem.IsWindows() && !WindowsFirstLaunch.IsPending(config));

            var updateDialog = await WaitForOwnedDialogAsync(window, MainWindow.UpdateCheckLabel);
            await WaitUntilAsync(() => FindByName<TextBlock>(updateDialog, "launcher-update-check-summary")?.Text == "확인 완료");
            Assert.False(LauncherUiPreferences.Load(Path.Combine(root.Path, "ui.json")).HasSeenFirstRunGuide);
            updateDialog.Close();

            var guideDialog = await WaitForOwnedDialogAsync(window, "DT Launcher에 오신 것을 환영합니다");
            Assert.Equal(new[] { "설치", "실행", "업데이트", "지원 정보 복사" },
                guideDialog.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).Where(text =>
                    text is "설치" or "실행" or "업데이트" or "지원 정보 복사"));
            await CaptureLayoutsAsync(guideDialog, "first-run-guide", 420);
            guideDialog.Close();
            Dispatcher.UIThread.RunJobs();

            // Must not appear a second time
            var prefs = LauncherUiPreferences.Load(Path.Combine(root.Path, "ui.json"));
            Assert.True(prefs.HasSeenFirstRunGuide);
            window.Close();
            var reopened = new MainWindow(new(config, LauncherConfigSource.Explicit, true), null, prefs, true,
                preferencesPath: Path.Combine(root.Path, "ui.json"));
            try
            {
                reopened.Show();
                await reopened.StartupCompletion.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.DoesNotContain(reopened.OwnedWindows, dialog => dialog.Title == guideDialog.Title);
            }
            finally { reopened.Close(); }
        }
        finally
        {
            LauncherUpdateStartup.SetFirstLaunchPending(false);
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("network", "서버 연결 또는 응답 실패")]
    [InlineData("forbidden", "이 PC의 런처 요청이 거부됐습니다")]
    [InlineData("missing", "서버 목록에 이 버전이 없음")]
    [InlineData("unknown", "원인 확인 필요")]
    public async Task Fix160_4b_VerificationDialogShowsTheSupportedCause(string failure, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new TempPrivateDirectory("fix160-verification");
        var config = Path.Combine(root.Path, "launcher.config.json");
        await File.WriteAllTextAsync(config, "{}");
        var window = new MainWindow(new(config, LauncherConfigSource.Explicit, true), null, new(), false,
            preferencesPath: Path.Combine(root.Path, "ui.json"));
        try
        {
            window.Show();
            Exception error = failure switch
            {
                "network" => new HttpRequestException(HttpRequestError.ConnectionError, "fixture"),
                "forbidden" => new HttpRequestException("fixture", null, HttpStatusCode.Forbidden),
                "missing" => new LauncherVersionNotListedException(TestVersion),
                _ => new CryptographicException("fixture")
            };
            var dialogTask = window.FinishWindowsFirstLaunchAsync(config, _ => Task.FromException(error), root.Path);
            var dialog = await WaitForOwnedDialogAsync(window, "Windows 런처 처음 설정");
            await WaitUntilAsync(() => FindByName<Button>(dialog, "first-launch-verify-retry")?.IsVisible == true);
            var message = FindByName<SelectableTextBlock>(dialog, "first-launch-verification")!.Text!;
            Assert.Contains(expected, message);
            Assert.Contains("할 일", message);
            Assert.Contains("관리자에게 전할 말", message);
            Assert.Contains("지원 ID", message);
            await CaptureLayoutsAsync(dialog, "verification-" + failure, 420);
            dialog.Close();
            await dialogTask;
        }
        finally
        {
            window.Close();
        }
    }

    [Fact]
    public async Task Fix160_4b_VerificationFailureClassifiesFourCausesWithoutGuessing()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string supportId = "0123456789abcdef0123456789abcdef";

        // 1) Server connection failure (network error & timeout)
        var networkMsg = WindowsFirstLaunch.FormatVerificationFailure(
            new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"), supportId, TestVersion);
        Assert.Contains("서버 연결 또는 응답 실패", networkMsg);
        Assert.Contains("할 일", networkMsg);
        Assert.Contains("관리자에게 전할 말", networkMsg);
        Assert.Contains(supportId, networkMsg);

        var timeoutMsg = WindowsFirstLaunch.FormatVerificationFailure(
            new CatalogTimeoutException("timeout", new TimeoutException(), waitingForResponse: true), supportId, TestVersion);
        Assert.Contains("서버 연결 또는 응답 실패", timeoutMsg);
        var headerTimeout = new DistributionResponseHeadersTimeoutException(new OperationCanceledException());
        Assert.Contains("서버 연결 또는 응답 실패",
            WindowsFirstLaunch.FormatVerificationFailure(headerTimeout, supportId, TestVersion));

        // 2) HTTP 403 explicitly denies the request.
        var forbiddenMsg = WindowsFirstLaunch.FormatVerificationFailure(
            new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden), supportId, TestVersion);
        Assert.Contains("이 PC의 런처 요청이 거부됐습니다", forbiddenMsg);
        Assert.Contains("할 일", forbiddenMsg);
        Assert.Contains("관리자에게 전할 말", forbiddenMsg);
        Assert.Contains(supportId, forbiddenMsg);

        // 3) The signed catalog lists other versions on this track and omits the running build.
        using var root = new TempPrivateDirectory("fix160-ver");
        using var fixture = new PortableLauncherUpdateTests.Fixture(root: root.Path);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var differentVersionClient = fixture.Client(null, deadline, version: "1.0.0");
        var notListed = await Assert.ThrowsAsync<LauncherVersionNotListedException>(() =>
            fixture.Update.ReadPublishedExecutableAsync(fixture.Config, TestVersion, TestCommit, deadline.Token, differentVersionClient));
        var notListedMsg = WindowsFirstLaunch.FormatVerificationFailure(notListed, supportId, TestVersion);
        Assert.Contains("서버 목록에 이 버전이 없음", notListedMsg);
        Assert.Contains(TestVersion, notListedMsg);
        Assert.Contains("게시 여부", notListedMsg);
        Assert.Contains("해당 버전 열람 권한", notListedMsg);

        // 4) Other / ambiguous failure -> must NOT guess permission or unpublished
        Exception[] ambiguous =
        [
            new CryptographicException("hash mismatch"),
            new HttpRequestException("authentication failed", null, HttpStatusCode.Unauthorized),
            new HttpRequestException("unavailable", null, HttpStatusCode.ServiceUnavailable),
            new HttpRequestException("unspecified HTTP failure"),
            new CatalogTimeoutException("local trust lease timeout"),
            new OperationCanceledException("overall verification deadline")
        ];
        foreach (var error in ambiguous)
        {
            var message = WindowsFirstLaunch.FormatVerificationFailure(error, supportId, TestVersion);
            Assert.Contains("원인 확인 필요", message);
            Assert.DoesNotContain("서버 연결 또는 응답 실패", message);
            Assert.DoesNotContain("이 PC의 런처 요청이 거부됐습니다", message);
            Assert.DoesNotContain("서버 목록에 이 버전이 없음", message);
            Assert.Contains(supportId, message);
        }
    }

    private static async Task CaptureLayoutsAsync(Window window, string name, int narrowWidth, bool checkTextLayout = true)
    {
        window.SizeToContent = SizeToContent.Manual;
        window.MaxHeight = 720;
        foreach (var width in new[] { 1280, narrowWidth })
        {
            window.Width = width;
            window.Height = 720;
            window.UpdateLayout();
            await WaitUntilAsync(() => window.ClientSize == new Size(width, 720));
            window.UpdateLayout();
            Assert.Equal(new Size(width, 720), window.ClientSize);
            if (checkTextLayout)
            {
                foreach (var text in window.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(text.Text)))
                {
                    Assert.True(text.TextLayout.Width <= text.Bounds.Width + 1 && text.TextLayout.Height <= text.Bounds.Height + 1,
                        $"Text does not fit at {width}px: {text.Text}");
                }
            }
            if (Environment.GetEnvironmentVariable("UE_DT_FIRST_INSTALL_EVIDENCE_DIR") is { } directory)
            {
                // Render the arranged visual tree synchronously so the capture cannot use a stale compositor frame.
                using var frame = new RenderTargetBitmap(new PixelSize(width, 720));
                var adornerLayers = window.GetVisualDescendants().OfType<AdornerLayer>()
                    .Where(layer => layer.IsVisible).ToArray();
                foreach (var layer in adornerLayers) layer.IsVisible = false;
                try { frame.Render(window); }
                finally
                {
                    foreach (var layer in adornerLayers) layer.IsVisible = true;
                }
                frame.Save(Path.Combine(directory, $"fix160-{name}-{width}x720.png"));
            }
        }
    }

    private static (string ProfilePath, string ConfigPath) CreateEnrollmentFixture(string directory)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pem = key.ExportSubjectPublicKeyInfoPem();
        var sha = Convert.ToHexString(SHA256.HashData(key.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
        var profile = new
        {
            schemaVersion = 1,
            serverUrl = "http://127.0.0.1:1/",
            projectId = "demo",
            environment = "prod",
            channel = "stable",
            role = "general",
            signingKeyId = "test-signer",
            publicKeyPem = pem,
            publicKeySha256 = sha
        };
        var profilePath = Path.Combine(directory, "company-enrollment.json");
        File.WriteAllBytes(profilePath, JsonSerializer.SerializeToUtf8Bytes(profile));
        var configPath = Path.Combine(directory, "launcher.config.json");
        return (profilePath, configPath);
    }

    private static async Task<Window> WaitForOwnedDialogAsync(Window owner, string title)
    {
        for (var i = 0; i < 60; i++)
        {
            Dispatcher.UIThread.RunJobs();
            var match = owner.OwnedWindows.FirstOrDefault(w => w.Title == title);
            if (match is not null) return match;
            await Task.Delay(25);
        }
        throw new TimeoutException($"Timed out waiting for dialog '{title}'.");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 80; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(25);
        }
        throw new TimeoutException("Timed out waiting for UI condition.");
    }

    private static T? FindByName<T>(Visual root, string automationId) where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c =>
            Avalonia.Automation.AutomationProperties.GetAutomationId(c) == automationId);

    private static void ClickButton(Button button) =>
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    private sealed class TempPrivateDirectory : IDisposable
    {
        private readonly string? _originalDataRoot = Environment.GetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT");
        private readonly DirectoryInfo _root;
        internal string Path { get; }

        internal TempPrivateDirectory(string leafName)
        {
            var baseDir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "uedt-fix160-" + Guid.NewGuid().ToString("N"));
            if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(baseDir);
            else Directory.CreateDirectory(baseDir);
            _root = new DirectoryInfo(baseDir);
            var leaf = System.IO.Path.Combine(baseDir, leafName);
            if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(leaf);
            else Directory.CreateDirectory(leaf);
            Path = leaf;
            Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", System.IO.Path.Combine(baseDir, "data"));
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("UE_DT_AGENT_DATA_ROOT", _originalDataRoot);
            try { _root.Delete(recursive: true); } catch { }
        }
    }
}
