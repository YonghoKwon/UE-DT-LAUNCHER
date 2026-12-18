using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class LauncherRestartUpdateTests
{
    [Theory]
    [InlineData(false, null, null, false, true)]
    [InlineData(false, "restart", "restart", false, true)]
    [InlineData(true, "restart", "restart", false, false)]
    [InlineData(false, "restart", null, false, false)]
    [InlineData(false, "restart", "another", false, false)]
    [InlineData(false, null, null, true, false)]
    public void OnlyTheBoundAutomaticRestartStartsInTheTray(bool openWindow, string? saved, string? inherited,
        bool recovery, bool expected)
    {
        var receipt = new PortableLauncherUpdate.AutoApplyReceipt("registered.json", "launcher.lnk", 42, "43",
            Dispatched: true, RestartId: saved, OpenWindow: openWindow);
        Assert.Equal(expected, LauncherUpdateStartup.StartsInTray(receipt, "registered.json", inherited, recovery));
        Assert.False(LauncherUpdateStartup.StartsInTray(receipt, "other.json", inherited, recovery));
        Assert.False(LauncherUpdateStartup.StartsInTray(receipt with { Dispatched = false }, "registered.json", inherited, recovery));
    }

    [AvaloniaTheory]
    [InlineData(false, 1366, 768, 1.0)]
    [InlineData(false, 1366, 768, 1.5)]
    [InlineData(true, 1366, 768, 1.0)]
    [InlineData(true, 1366, 768, 1.5)]
    public void DashboardAndTrayShareProgressAndOnlyOfferRestartAfterVerification(bool developer, int width, int height,
        double scale)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var model = new LauncherDashboardViewModel(developer ? LauncherEdition.Developer : LauncherEdition.General);
        var window = new MainWindow(new(Path.Combine(fixture.Path, "registration.json"),
            LauncherConfigSource.Explicit, true), model, new(), false);
        try
        {
            window.Show();
            typeof(TopLevel).GetMethod("HandleScalingChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [scale]);
            var size = new Size(width / scale, height / scale);
            window.SizeToContent = SizeToContent.Manual;
            window.Width = size.Width;
            window.Height = size.Height;
            typeof(Window).GetMethod("HandleResized", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(window, [size, WindowResizeReason.User]);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal(size.Width, window.ClientSize.Width, 1);
            Assert.Equal(size.Height, window.ClientSize.Height, 1);
            var status = Find<TextBlock>("launcher-self-update-status");
            var progress = Find<ProgressBar>("launcher-self-update-progress");
            var restart = Find<Button>("restart-launcher-update");
            var trayVersion = new NativeMenuItem();
            var trayStatus = new NativeMenuItem();
            var download = LauncherUpdateStartup.DownloadPresentation(37);
            window.RenderLauncherUpdate(download, runtime: false, work: false);
            LauncherTray.RenderLauncherUpdateRows(trayVersion, trayStatus, download.Text, applied: false);
            Assert.Equal(trayStatus.Header, status.Text);
            Assert.Equal(37, progress.Value);
            Assert.False(progress.IsIndeterminate);
            Assert.False(restart.IsVisible);
            Capture("downloading");

            window.RenderLauncherUpdate(LauncherUpdateStartup.DownloadPresentation(null), runtime: false, work: false);
            Assert.True(progress.IsIndeterminate);
            window.RenderLauncherUpdate(LauncherUpdateStartup.DownloadPresentation(100), runtime: false, work: false);
            Assert.Equal(LauncherUpdateStartup.VerifyingNotice, status.Text);
            Assert.True(progress.IsIndeterminate);
            Assert.False(restart.IsVisible);

            Assert.Equal(LauncherUpdateStartup.PreparedNotice, LauncherUpdateStartup.PreparedPresentation(null).Text);
            var ready = LauncherUpdateStartup.PreparedPresentation(new("1.3.2", "test-hash", "test-origin"));
            window.RenderLauncherUpdate(ready, runtime: false, work: false);
            Assert.Equal("런처 업데이트 준비됨 · 1.3.2", status.Text);
            Assert.True(restart.IsVisible);
            Assert.True(restart.IsEnabled);
            var label = Assert.IsType<TextBlock>(restart.Content);
            Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(label.Foreground).Color);
            Capture("ready");
            window.RenderLauncherUpdate(ready, runtime: true, work: false);
            Assert.False(restart.IsEnabled);
            Assert.Equal(LauncherVisualTokens.TextColor(developer, false),
                Assert.IsAssignableFrom<ISolidColorBrush>(label.Foreground).Color);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), block =>
                block.IsEffectivelyVisible && block.Text == MainWindow.RestartRuntimeBlocked);
            Capture("runtime-blocked");
            window.RenderLauncherUpdate(ready, runtime: false, work: true);
            Assert.False(restart.IsEnabled);
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), block =>
                block.IsEffectivelyVisible && block.Text == MainWindow.RestartWorkBlocked);
        }
        finally { window.Close(); }

        T Find<T>(string id) where T : Control =>
            Assert.Single(window.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

        void Capture(string state)
        {
            window.UpdateLayout();
            if (Environment.GetEnvironmentVariable("UE_DT_LAUNCHER_RESTART_EVIDENCE_DIR") is not { } directory) return;
            var dpi = 96 * scale;
            using var bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(dpi, dpi));
            bitmap.Render(window);
            bitmap.Save(Path.Combine(directory, $"{(developer ? "developer" : "general")}-{state}-{dpi:0}dpi.png"));
        }
    }

    [AvaloniaTheory]
    [InlineData(false, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(true, true, false)]
    public async Task AppliedUpdateChecksOnceAndPreservesManualRetry(bool developer, bool inTray, bool success)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var called = 0;
        var supportId = Guid.NewGuid().ToString("N");
        var preferences = Path.Combine(fixture.Path, "ui.json");
        var edition = developer ? LauncherEdition.Developer : LauncherEdition.General;
        var model = new LauncherDashboardViewModel(edition);
        var window = new MainWindow(new(Path.Combine(fixture.Path, "registration.json"),
            LauncherConfigSource.Explicit, true), model, new(), false, preferencesPath: preferences)
        {
            VerifyUpdateForTest = (_, _) =>
            {
                Interlocked.Increment(ref called);
                return Task.FromResult(new Program.UpdateCheckResult(success ? 0 : 6, "verified",
                    success ? "ok" : "failed", SupportId: success ? null : supportId));
            }
        };
        try
        {
            if (!inTray) window.Show();
            var automatic = window.CheckAppliedLauncherUpdateAsync(inTray);
            await window.CheckAppliedLauncherUpdateAsync(inTray);
            await automatic;
            await Until(() => Volatile.Read(ref called) == 1);
            if (success) await Until(() => VerifiedVersion() is not null);
            if (inTray) Assert.Empty(window.OwnedWindows);
            else
            {
                var dialog = Assert.Single(window.OwnedWindows);
                await Until(() => dialog.GetVisualDescendants().OfType<TextBlock>()
                    .Any(block => block.Text == (success ? "확인 완료" : "확인 필요")));
                dialog.Close();
            }
            if (!success)
            {
                Assert.Null(VerifiedVersion());
                if (inTray)
                {
                    Assert.True(window.OpenFromTray());
                    var dialog = Assert.Single(window.OwnedWindows);
                    await Until(() => dialog.GetVisualDescendants().OfType<TextBox>().Any(box => box.Text == supportId));
                    Assert.Equal(1, Volatile.Read(ref called));
                    dialog.Close();
                }
                window.ShowLauncherUpdateCheck();
                await Until(() => Volatile.Read(ref called) == 2);
            }
        }
        finally
        {
            foreach (var child in window.OwnedWindows.ToArray()) child.Close();
            window.Close();
        }

        string? VerifiedVersion()
        {
            var persisted = LauncherUiPreferences.Load(preferences);
            return developer ? persisted.VerifiedDeveloperLauncherVersion : persisted.VerifiedGeneralLauncherVersion;
        }

        static async Task Until(Func<bool> condition)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!condition()) await Task.Delay(15, limit.Token);
        }
    }
}
