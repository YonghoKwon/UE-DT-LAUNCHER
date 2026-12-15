using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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
            Resize(owner, dpi);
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
            Resize(confirmation, dpi);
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
            Resize(all, dpi);
            Assert.Contains(all.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == backup.App.Path);
            Assert.Contains(all.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("바로 되돌릴 수 없습니다") == true);
            AssertTextFits(all);
            Capture(all, "confirm-all", dpi);
            all.Close();

            var retained = target.Items.Single(item => item.Path == changed);
            var result = owner.CreateAppRemovalResult(owner, new(1024, [retained], [location], Incomplete: true));
            result.Show(owner);
            Resize(result, dpi);
            Assert.Contains("일부 남음", result.Title);
            Assert.Contains(result.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.Contains("내용이 바뀐 설치 파일 1개") == true);
            AssertTextFits(result);
            Capture(result, "result-partial", dpi);
            result.Close();
        }
        finally { owner.Close(); }
    }

    private static void Resize(Window window, int dpi)
    {
        var scale = dpi / 96d;
        typeof(TopLevel).GetMethod("HandleScalingChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(window, [scale]);
        window.SizeToContent = SizeToContent.Manual;
        window.MinWidth = Math.Min(window.MinWidth, 800 / scale);
        window.MinHeight = Math.Min(window.MinHeight, 600 / scale);
        window.Width = 800 / scale;
        window.Height = 600 / scale;
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Assert.Equal(800 / scale, window.ClientSize.Width, 1);
        Assert.Equal(600 / scale, window.ClientSize.Height, 1);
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

    private static void Capture(Window window, string name, int dpi)
    {
        if (Environment.GetEnvironmentVariable("UE_DT_APP_REMOVAL_EVIDENCE_DIR") is not { } directory) return;
        using var bitmap = new RenderTargetBitmap(new PixelSize(800, 600), new Vector(dpi, dpi));
        var adorners = window.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.AdornerLayer>()
            .Where(layer => layer.IsVisible).ToArray();
        foreach (var layer in adorners) layer.IsVisible = false;
        try { bitmap.Render(window); }
        finally { foreach (var layer in adorners) layer.IsVisible = true; }
        bitmap.Save(Path.Combine(directory, $"{name}-800x600-{dpi}dpi.png"));
    }
}
