using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.Reflection;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class LauncherUpdateSupportUiTests
{
    [AvaloniaFact]
    public async Task RecoveryRefreshKeepsCopyUnavailableUntilAnIdIsKnown()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new PortableUninstallTests.Fixture();
        var config = Path.Combine(root.Path, "launcher.config.json");
        var checkId = Guid.NewGuid().ToString("N");
        var firstId = Guid.NewGuid().ToString("N");
        var secondId = Guid.NewGuid().ToString("N");
        var requests = System.Threading.Channels.Channel.CreateUnbounded<TaskCompletionSource<LauncherUpdateStartup.RecoveryStatus>>();
        var window = new MainWindow(new(config, LauncherConfigSource.Explicit, true), null, new(), false)
        {
            VerifyUpdateForTest = (_, _) => Task.FromResult(new Program.UpdateCheckResult(5, SupportId: checkId)),
            RecoverUpdateForTest = (_, _, _, token) =>
            {
                var reply = new TaskCompletionSource<LauncherUpdateStartup.RecoveryStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
                requests.Writer.TryWrite(reply);
                return reply.Task.WaitAsync(token);
            }
        };
        window.Show();
        try
        {
            window.ShowLauncherUpdateCheck();
            var dialog = Assert.Single(window.OwnedWindows);
            IEnumerable<Button> Copies() => dialog.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && AutomationProperties.GetName(button) == "지원 ID 복사");
            async Task WaitForMessage(string message)
            {
                var timeout = DateTime.UtcNow.AddSeconds(5);
                while (!dialog.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == message) &&
                       DateTime.UtcNow < timeout) await Task.Delay(20);
                Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), x => x.Text == message);
            }
            void AssertPending()
            {
                Assert.Empty(Copies());
                Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<TextBox>(), box => box.IsEffectivelyVisible &&
                    AutomationProperties.GetAutomationId(box) is "launcher-update-check-support" or "launcher-recovery-support");
            }
            Task<TaskCompletionSource<LauncherUpdateStartup.RecoveryStatus>> Next() =>
                requests.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

            var first = await Next();
            AssertPending();
            first.SetResult(new("잠금으로 확인할 수 없습니다.", Recheck: true));
            await WaitForMessage("잠금으로 확인할 수 없습니다.");
            AssertPending();

            var recheck = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button =>
                AutomationProperties.GetAutomationId(button) == "launcher-recovery-recheck");
            recheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var manual = await Next();
            await WaitForMessage("업데이트 복구 확인 중");
            AssertPending();
            manual.SetResult(new("첫 복구 결과", SupportId: firstId, Recheck: true));
            await WaitForMessage("첫 복구 결과");
            Assert.Single(Copies()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(firstId, await dialog.Clipboard!.TryGetTextAsync());

            Assert.IsType<Action>(typeof(LauncherUpdateStartup)
                .GetField("StatusChanged", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)).Invoke();
            var automatic = await Next();
            await WaitForMessage("업데이트 복구 확인 중");
            AssertPending();
            automatic.SetResult(new("새 복구 결과", SupportId: secondId));
            await WaitForMessage("새 복구 결과");
            Assert.Single(Copies()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(secondId, await dialog.Clipboard!.TryGetTextAsync());
            var details = Assert.Single(dialog.GetVisualDescendants().OfType<Expander>());
            details.IsExpanded = true;
            dialog.UpdateLayout();
            Assert.Contains(details.GetVisualDescendants().OfType<TextBox>(), box => box.Text == checkId);
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(3, "skipped", true)]
    [InlineData(4, "skipped", true)]
    [InlineData(5, "skipped", true)]
    [InlineData(6, "failed", true)]
    [InlineData(7, "skipped", true)]
    [InlineData(0, "ok", true)]
    [InlineData(6, "failed", false)]
    public async Task UpdateCheckShowsAndCopiesOneSupportId(int exitCode, string doctor, bool hasRecoveryId)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var root = new PortableUninstallTests.Fixture();
        var config = Path.Combine(root.Path, "launcher.config.json");
        var checkId = Guid.NewGuid().ToString("N");
        var recoveryId = hasRecoveryId ? Guid.NewGuid().ToString("N") : null;
        var recoveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<LauncherUpdateStartup.RecoveryStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new MainWindow(new(config, LauncherConfigSource.Explicit, true), null, new(), false,
            preferencesPath: Path.Combine(root.Path, "ui.json"))
        {
            VerifyUpdateForTest = (_, _) => Task.FromResult(new Program.UpdateCheckResult(exitCode,
                Doctor: doctor, SupportId: checkId)),
            RecoverUpdateForTest = (_, _, _, token) =>
            {
                recoveryStarted.TrySetResult();
                return response.Task.WaitAsync(token);
            }
        };
        try
        {
            window.Show();
            window.ShowLauncherUpdateCheck();
            var dialog = Assert.Single(window.OwnedWindows);
            await recoveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<TextBox>(), box =>
                box.IsEffectivelyVisible && box.Text == checkId);
            response.SetResult(new("복구 확인 결과", SupportId: recoveryId));
            var timeout = DateTime.UtcNow.AddSeconds(5);
            while (!dialog.GetVisualDescendants().OfType<TextBlock>().Any(x => x.Text == "복구 확인 결과") &&
                   DateTime.UtcNow < timeout)
                await Task.Delay(20);
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), x => x.Text == "복구 확인 결과");

            var fields = dialog.GetVisualDescendants().OfType<TextBox>().Where(box => box.IsEffectivelyVisible &&
                AutomationProperties.GetAutomationId(box) is "launcher-update-check-support" or "launcher-recovery-support");
            var primaryId = recoveryId ?? checkId;
            Assert.Equal(primaryId, Assert.Single(fields).Text);
            var copy = Assert.Single(dialog.GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && AutomationProperties.GetName(button) == "지원 ID 복사");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(primaryId, await dialog.Clipboard!.TryGetTextAsync());
            var log = Assert.IsType<LauncherOperationPresentation>(typeof(MainWindow)
                .GetField("_presentation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)).LogText;
            Assert.Contains(checkId, log);

            if (recoveryId is not null)
            {
                Assert.Contains(recoveryId, log);
                var details = Assert.Single(dialog.GetVisualDescendants().OfType<Expander>());
                Assert.False(details.IsExpanded);
                details.IsExpanded = true;
                dialog.UpdateLayout();
                Assert.Contains(details.GetVisualDescendants().OfType<TextBox>(), box => box.Text == checkId);
            }
        }
        finally
        {
            foreach (var dialog in window.OwnedWindows.ToArray()) dialog.Close();
            window.Close();
        }
    }
}
