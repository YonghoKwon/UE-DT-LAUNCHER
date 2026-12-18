using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Styling;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

internal sealed class LauncherTray : IDisposable
{
    private const string CheckLabel = "새 버전 확인";
    private const string CheckDescription = "3D 프로그램 새 버전 확인";
    private readonly Application _app;
    private readonly MainWindow _window;
    private readonly TrayIcon _icon;
    private readonly WindowIcon _normal = LauncherArtwork.WindowIcon();
    private readonly WindowIcon _update = LauncherArtwork.TrayIcon("update");
    private readonly WindowIcon _disconnected = LauncherArtwork.TrayIcon("disconnected");
    private readonly NativeMenu _menu = new();
    private readonly NativeMenuItem _version = new() { IsEnabled = false };
    private readonly NativeMenuItem _launcherUpdate = new() { IsEnabled = false };
    private readonly NativeMenuItem _autoApply = new(MainWindow.AutoApplyLauncherUpdateLabel)
        { ToggleType = NativeMenuItemToggleType.CheckBox };
    private readonly NativeMenuItem _check = CreateCheckItem();
    private readonly NativeMenuItem _lastCheck = new() { IsEnabled = false };
    private readonly NativeMenuItem _updates = new() { IsEnabled = false };
    private readonly NativeMenuItem _work = new() { IsEnabled = false, IsVisible = false };
    private readonly List<NativeMenuItem> _rows = [];
    private readonly NativeMenuItemSeparator _separator = new();
    private readonly Action<string, bool, bool>? _notify;
    private LauncherUpdateSlot? _lastNotifiedCandidate;

    internal LauncherTray(Application app, MainWindow window, TrayIcon icon, bool activate = true, Action<string, bool, bool>? notify = null)
    {
        (_app, _window, _icon) = (app, window, icon);
        _notify = notify ?? (icon.NativeMenuExporter is null ? null : (project, completed, canLaunch) =>
            WindowsTrayNotification.TryShow(project, completed, canLaunch, window.TrayNotificationFailureLogger()));
        var open = new NativeMenuItem("런처 열기");
        var exit = new NativeMenuItem("완전 종료");
        var cleanLogs = new NativeMenuItem("로그 파일 정리");
        var verifyLauncher = new NativeMenuItem(MainWindow.UpdateCheckLabel);
        verifyLauncher.Click += (_, _) =>
        {
            if (_active && window.LauncherUpdateCheckAvailable && window.OpenFromTray()) window.ShowLauncherUpdateCheck();
        };
        cleanLogs.Click += async (_, _) => { if (_active) await window.CleanLogsFromTrayAsync(); };
        open.Click += (_, _) => { if (_active) window.OpenFromTray(); };
        _check.Click += async (_, _) => { if (_active) await window.CheckTrayUpdatesAsync(); };
        exit.Click += async (_, _) => { if (_active) await window.ExitFromTrayAsync(); };
        _autoApply.Click += async (_, _) =>
        {
            if (_active) await window.ToggleAutoApplyLauncherUpdateAsync();
            if (!_disposed) Render();
        };
        _menu.Items.Add(_version);
        _menu.Items.Add(open);
        _menu.Items.Add(_work);
        _menu.Items.Add(_check);
        _menu.Items.Add(_launcherUpdate);
        if (OperatingSystem.IsWindows()) _menu.Items.Add(verifyLauncher);
        _menu.Items.Add(_autoApply);
        _menu.Items.Add(_lastCheck);
        _menu.Items.Add(_updates);
        _menu.Items.Add(new NativeMenuItemSeparator());
        if (OperatingSystem.IsWindows()) _menu.Items.Add(cleanLogs);
        _menu.Items.Add(exit);
        _menu.Opening += (_, _) =>
        {
            open.IsEnabled = exit.IsEnabled = _active;
            _check.IsEnabled = _active && window.TrayCheckAvailable;
            _autoApply.IsChecked = window.AutoApplyLauncherUpdateEnabled;
            cleanLogs.IsEnabled = _active && window.LogCleanupAvailable;
            verifyLauncher.IsVisible = window.LauncherUpdateCheckAvailable;
        };
        _icon.Menu = _menu;
        _icon.Clicked += (_, _) => { if (_active) window.OpenFromTray(); };
        _window.TrayStatusChanged += Render;
        _window.TrayWorkChanged += RenderWork;
        _window.TrayWorkEnded += NotifyWork;
        LauncherUpdateStartup.StatusChanged += QueueRender;
        LauncherUpdateStartup.StartupCheckFailed += NotifyStartupFailure;
        Render();
        RenderWork();
        TrayIcon.SetIcons(app, new TrayIcons { icon });
        _icon.IsVisible = true;
        window.EnableTrayWithProgress((config, platform, progress, token) =>
            CatalogSnapshotService.LoadAsync(config, platform, token, includeImages: false, progress: progress));
        if (activate) Activate();
    }

    internal void Activate()
    {
        _active = true;
    }

    private void Render()
    {
        var status = _window.TrayStatus;
        _lastCheck.Header = status.LastCheckedAt is { } checkedAt
            ? $"{status.LastCheckLabel} · {checkedAt.ToLocalTime():yyyy-MM-dd HH:mm}"
            : $"{status.LastCheckLabel} · 기록 없음";
        _updates.Header = $"3D 프로그램 · {status.UpdateLabel}";
        var updatePresentation = LauncherUpdateStartup.UpdatePresentation;
        var launcherNotice = updatePresentation?.Text ?? LauncherUpdateStartup.Notice();
        if (launcherNotice == PortableLauncherUpdate.ReadyNotice && _window.AutoApplyLauncherUpdateEnabled &&
            _window.CanOfferAutoApplyLauncherUpdate)
            launcherNotice = "런처 업데이트 준비됨";
        RenderLauncherUpdateRows(_version, _launcherUpdate, launcherNotice, LauncherUpdateStartup.Applied);
        _autoApply.IsVisible = _window.CanOfferAutoApplyLauncherUpdate;
        _autoApply.IsChecked = _window.AutoApplyLauncherUpdateEnabled;
        if (_active && updatePresentation is { Ready: true, Candidate: { } candidate } &&
            candidate != _lastNotifiedCandidate && _window.CanOfferAutoApplyLauncherUpdate &&
            !_window.AutoApplyLauncherUpdateEnabled)
        {
            _lastNotifiedCandidate = candidate;
            NotifyLauncherUpdate(LauncherUpdateStartup.PreparedNotice);
        }
        var edition = LauncherBuildInfo.Edition == LauncherEdition.Developer ? "DT Launcher 개발자" : "DT Launcher";
        (_icon.Icon, _icon.ToolTipText) = status.ConnectionFailed ? (_disconnected, $"{edition} · 서비스 연결 안 됨")
            : status.HasUpdate ? (_update, $"{edition} · 업데이트 있음")
            : status.CheckFailed ? (_normal, $"{edition} · 새 버전 확인 필요") : (_normal, edition);
        _menu.Items.Remove(_separator);
        foreach (var row in _rows) _menu.Items.Remove(row);
        _rows.Clear();
        foreach (var project in status.Projects.Take(5))
            _rows.Add(new NativeMenuItem($"{project.Name}: {project.Status}") { IsEnabled = false });
        if (status.Projects.Count > 5)
            _rows.Add(new NativeMenuItem($"외 {status.Projects.Count - 5}개") { IsEnabled = false });
        if (_rows.Count == 0) return;
        var afterSummary = _menu.Items.IndexOf(_updates) + 1;
        _menu.Items.Insert(afterSummary, _separator);
        for (var index = 0; index < _rows.Count; index++)
            _menu.Items.Insert(afterSummary + 1 + index, _rows[index]);
    }

    private void RenderWork()
    {
        _work.Header = _window.TrayWorkLabel;
        _work.IsVisible = _work.Header is not null;
    }

    private void NotifyWork(string project, bool completed, bool canLaunch)
    {
        if (_active) _notify?.Invoke(project, completed, canLaunch);
    }

    private void NotifyStartupFailure(string notice) => Dispatcher.UIThread.Post(() =>
    {
        if (!_disposed && _active)
        {
            if (!_window.TryShowUpdateFolders())
                WindowsTrayNotification.TryShowLauncherFailure(notice, _window.TrayNotificationFailureLogger(),
                    () => Dispatcher.UIThread.Post(() =>
                    {
                        if (!_disposed && _active && _window.LauncherUpdateCheckAvailable && _window.OpenFromTray())
                            _window.ShowLauncherUpdateCheck();
                    }));
        }
    });

    private void QueueRender() => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        Render();
        _window.RenderLauncherUpdate();
        _window.OnLauncherUpdateStatusChanged();
    });

    internal void NotifyLauncherUpdate(string text) =>
        WindowsTrayNotification.TryShowLauncherUpdate(text, _window.TrayNotificationFailureLogger(),
            () => Dispatcher.UIThread.Post(() => { if (!_disposed && _active) _window.OpenFromTray(); }));

    private bool _disposed;
    private bool _active;

    internal static NativeMenuItem CreateCheckItem() => new(CheckLabel) { ToolTip = CheckDescription };
    internal static void RenderLauncherUpdateRows(NativeMenuItem version, NativeMenuItem status, string? notice, bool applied)
    {
        version.Header = "런처 " + MainWindow.LauncherDisplayVersion + (applied ? " · 업데이트 적용됨" : "");
        status.Header = notice;
        status.IsVisible = notice is not null;
    }

    // Avalonia's Windows tray creates a managed MenuItem and copies the tooltip,
    // while the automation name belongs to the generated control.
    internal static Style CheckItemAccessibilityStyle() => new(selector => selector
        .OfType<MenuFlyoutPresenter>().Descendant().OfType<MenuItem>()
        .PropertyEquals(HeaderedSelectingItemsControl.HeaderProperty, CheckLabel))
    {
        Setters = { new Setter(AutomationProperties.NameProperty, CheckDescription) }
    };

    public void Dispose()
    {
        _disposed = true;
        LauncherUpdateStartup.StatusChanged -= QueueRender;
        LauncherUpdateStartup.StartupCheckFailed -= NotifyStartupFailure;
        _window.TrayStatusChanged -= Render;
        _window.TrayWorkChanged -= RenderWork;
        _window.TrayWorkEnded -= NotifyWork;
        // Avalonia removes and disposes the former icon when its collection is detached.
        TrayIcon.SetIcons(_app, null);
    }
}
