using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

public sealed partial class App : Application
{
    internal LauncherGuiInstance? GuiInstance { get; set; }
    internal bool UninstallStandalone { get; set; }
    internal string[]? UninstallStandaloneArgs { get; set; }
    internal PortableUninstallUi.WorkerLaunch? UninstallWorker { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Styles.Add(LauncherTray.CheckItemAccessibilityStyle());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (OperatingSystem.IsWindows() && UninstallWorker is { } worker)
            {
                PortableUninstallUi.StartWorker(desktop, worker);
            }
            else if (OperatingSystem.IsWindows() && UninstallStandalone)
            {
                PortableUninstallUi.StartStandalone(desktop, UninstallStandaloneArgs ?? desktop.Args ?? Array.Empty<string>());
            }
            else
            {
                var startup = LauncherStartupOptions.Discover(desktop.Args ?? Array.Empty<string>(),
                    baseDirectory: LauncherUpdateStartup.BaseDirectory);
                StartDesktop(desktop, startup);
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void StartDesktop(IClassicDesktopStyleApplicationLifetime desktop, LauncherStartupOptions startup)
    {
        var trial = LauncherUpdateStartup.IsTrial;
        var startInTray = trial && LauncherUpdateStartup.TrialStartsInTray;
        var window = new MainWindow(startup, null, null, startServices: true, deferServices: trial);
        desktop.MainWindow = window;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        if (trial)
        {
            window.Opacity = 0;
            window.IsEnabled = false;
            window.ShowActivated = false;
            if (startInTray) window.ShowInTaskbar = false;
            if (!window.CanConfirmLauncherStartup) throw new InvalidDataException("Launcher window could not load its configuration.");
        }

        var icon = new TrayIcon { IsVisible = false };
        LauncherTray? tray = null;
        if (icon.NativeMenuExporter is not null)
        {
            tray = new LauncherTray(this, window, icon, activate: !trial);
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            window.EnablePresentationRelease(presentation => desktop.MainWindow = presentation, () =>
            {
                tray.Dispose();
                Dispatcher.UIThread.Post(() => desktop.TryShutdown());
            });
            desktop.Exit += (_, _) => window.EndSession();
        }
        else
        {
            icon.Dispose();
            if (trial) throw new InvalidOperationException("Launcher tray is unavailable.");
        }

        if (trial)
        {
            window.Opened += async (_, _) =>
            {
                LauncherGuiInstance? reserved = null;
                var enabled = 0;
                if (!await LauncherUpdateStartup.ConfirmTrialAsync(() =>
                {
                    reserved = LauncherGuiInstance.TryReserve(LauncherUiPreferences.DefaultPath, LauncherBuildInfo.Edition,
                        LauncherUpdateStartup.TrialAttempt, startup.ConfigPath);
                    if (reserved is null) return false;
                    reserved.SetActivationHandler(token => Volatile.Read(ref enabled) == 1
                        ? Dispatcher.UIThread.InvokeAsync(window.OpenFromTray, DispatcherPriority.Normal, token).GetTask()
                        : Task.FromResult(false));
                    reserved.SetUninstallCloseHandler(() => Dispatcher.UIThread.Post(async () => await window.ExitFromTrayAsync()));
                    return true;
                }, () => reserved?.Dispose(), async () => await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!startInTray) window.Opacity = 1;
                    return window.IsVisible;
                }, DispatcherPriority.Background)))
                {
                    desktop.Shutdown(1);
                    return;
                }
                desktop.Exit += (_, _) => reserved!.Dispose();
                if (OperatingSystem.IsWindows()) WindowsPackEntry.TryInstall(LauncherUpdateStartup.BaseDirectory);
                window.BindActivationConfiguration = reserved!.BindConfigPath;
                tray!.Activate();
                window.IsEnabled = true;
                Volatile.Write(ref enabled, 1);
                if (startInTray)
                {
                    window.ReleaseTrialWindowToTray();
                    tray.NotifyLauncherUpdate("런처 업데이트 완료");
                }
                else
                {
                    window.ShowActivated = true;
                    window.Activate();
                }
                window.StartDeferredServices();
                _ = LauncherUpdateStartup.WatchTrialControllerAsync(() =>
                    Dispatcher.UIThread.Post(() => desktop.TryShutdown()));
                if (!LauncherUpdateStartup.TrialIsRecovery) await window.CheckAppliedLauncherUpdateAsync(startInTray);
                LauncherUpdateStartup.BeginStaging(announceStartupFailure: true);
            };
        }
        else
        {
            if (OperatingSystem.IsWindows()) WindowsPackEntry.TryInstall(LauncherUpdateStartup.BaseDirectory);
            if (GuiInstance is { } instance) BindActivation(instance, window);
            window.Opened += (_, _) => LauncherUpdateStartup.BeginStaging(announceStartupFailure: true);
        }
        desktop.Exit += (_, _) => LauncherUpdateStartup.EndStaging();
    }

    internal static void BindActivation(LauncherGuiInstance instance, MainWindow window)
    {
        window.BindActivationConfiguration = instance.BindConfigPath;
        instance.SetActivationHandler(token => Dispatcher.UIThread.InvokeAsync(
            window.OpenFromTray, DispatcherPriority.Normal, token).GetTask());
        instance.SetUninstallCloseHandler(() => Dispatcher.UIThread.Post(async () => await window.ExitFromTrayAsync()));
    }
}
