using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

public sealed partial class App : Application
{
    internal LauncherGuiInstance? GuiInstance { get; set; }
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Styles.Add(LauncherTray.CheckItemAccessibilityStyle());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var startup = LauncherStartupOptions.Discover(desktop.Args ?? Array.Empty<string>(),
                baseDirectory: LauncherUpdateStartup.BaseDirectory);
            if (LauncherUpdateStartup.IsTrial)
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var trialWindow = new MainWindow(startup, null, null, startServices: false)
                {
                    ShowActivated = false,
                    Opacity = 0,
                    IsEnabled = false
                };
                desktop.MainWindow = trialWindow;
                trialWindow.Opened += async (_, _) =>
                {
                    using var tray = new TrayIcon { IsVisible = false };
                    if (tray.NativeMenuExporter is null || !await LauncherUpdateStartup.ConfirmTrialAsync())
                    {
                        desktop.Shutdown(1);
                        return;
                    }
                    var instance = LauncherGuiInstance.AcquireOrActivate(LauncherUiPreferences.DefaultPath, LauncherBuildInfo.Edition);
                    if (instance is null)
                    {
                        desktop.Shutdown(0);
                        return;
                    }
                    // Desktop lifetime owns the activation receiver after an accepted trial.
                    GuiInstance = instance;
                    desktop.Exit += (_, _) => instance.Dispose();
                    trialWindow.Close();
                    StartDesktop(desktop, startup, show: true);
                };
            }
            else StartDesktop(desktop, startup, show: false);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void StartDesktop(IClassicDesktopStyleApplicationLifetime desktop, LauncherStartupOptions startup, bool show)
    {
        var window = new MainWindow(startup);
        desktop.MainWindow = window;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        if (GuiInstance is { } instance)
            instance.SetActivationHandler(token => Dispatcher.UIThread.InvokeAsync(
                window.OpenFromTray, DispatcherPriority.Normal, token).GetTask());

        var icon = new TrayIcon { IsVisible = false };
        if (icon.NativeMenuExporter is not null)
        {
            var tray = new LauncherTray(this, window, icon);
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.EnablePresentationRelease(presentation => desktop.MainWindow = presentation, () =>
            {
                tray.Dispose();
                Dispatcher.UIThread.Post(() => desktop.TryShutdown());
            });
            desktop.Exit += (_, _) => window.EndSession();
        }
        else icon.Dispose();
        window.Opened += (_, _) => LauncherUpdateStartup.BeginStaging();
        desktop.Exit += (_, _) => LauncherUpdateStartup.EndStaging();
        if (show) window.Show();
    }
}
