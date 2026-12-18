using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private Window? _presentationWindow;
    private bool _releasePresentation;
    private bool _closeToTray;
    private bool _startingInTray;
    private Action<Window?>? _presentationChanged;
    private Action? _sessionEnded;
    private (PixelPoint Position, Size Size, WindowState State)? _windowPlacement;
    private Window PresentationWindow => _presentationWindow ?? this;

    internal void ReleaseTrialWindowToTray()
    {
        _startingInTray = true;
        _closeToTray = true;
        Close();
    }
    private bool IsPresentationVisible => (!_releasePresentation || _presentationWindow is not null) &&
        PresentationWindow.IsVisible;

    // The tray and in-flight operations own the dashboard session. The native window and
    // its controls belong to the current presentation and can be recreated independently.
    internal void EnablePresentationRelease(Action<Window?> presentationChanged, Action sessionEnded)
    {
        _releasePresentation = true;
        _presentationChanged = presentationChanged;
        _sessionEnded = sessionEnded;
    }

    private void AttachPresentation(Window window, bool? trackEnvironment = null)
    {
        _presentationWindow = window;
        var platform = window.PlatformSettings;
        var observeEnvironment = trackEnvironment ?? _allowAutomaticChecks;
        if (observeEnvironment && platform is not null)
            platform.ColorValuesChanged += OnColorValuesChanged;
        window.Closing += HideToTrayOnClose;
        window.SizeChanged += OnSizeChanged;
        window.ScalingChanged += OnScalingChanged;
        window.Closed += (_, _) =>
        {
            if (observeEnvironment && platform is not null)
                platform.ColorValuesChanged -= OnColorValuesChanged;
            window.Closing -= HideToTrayOnClose;
            window.SizeChanged -= OnSizeChanged;
            window.ScalingChanged -= OnScalingChanged;
            ReleasePresentation(window);
            _presentationWindow = null;
            _presentationChanged?.Invoke(null);
            if (_closeToTray)
            {
                _closeToTray = false;
                if (!_startingInTray) BeginTrayNotice();
                _startingInTray = false;
            }
            else EndSession();
        };

        void OnColorValuesChanged(object? sender, Avalonia.Platform.PlatformColorValues args) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_presentationWindow, window)) return;
                Build();
                RefreshOpenDialogs();
                RecordDisplayDiagnostic();
            });

        void OnSizeChanged(object? sender, SizeChangedEventArgs args)
        {
            UpdateActionDetailsLimit();
            RecordDisplayDiagnostic();
            var nextBucket = GeneralLayoutBucket(args.NewSize.Width);
            if (!_windowMetricsInitialized || nextBucket == _layoutBucket) return;
            _layoutBucket = nextBucket;
            Build();
        }

        void OnScalingChanged(object? sender, EventArgs args)
        {
            Build();
            RecordDisplayDiagnostic();
        }
    }

    private void RememberWindowPlacement(Window window)
    {
        var state = window.WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
        _windowPlacement = (window.Position, new Size(window.Width, window.Height), state);
    }

    private Window CreatePresentation()
    {
        var window = new Window { WindowStartupLocation = WindowStartupLocation.CenterScreen };
        _windowMetricsInitialized = false;
        _lastDisplayDiagnostic = null;
        if (_windowPlacement is { } placement &&
            window.Screens.All.Any(screen => screen.WorkingArea.Contains(placement.Position)))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = placement.Position;
            window.Width = placement.Size.Width;
            window.Height = placement.Size.Height;
            _windowMetricsInitialized = true;
            window.WindowState = placement.State;
        }
        AttachPresentation(window);
        Build();
        _presentationChanged?.Invoke(window);
        return window;
    }

    private void ReleasePresentation(Window window)
    {
        _configDraft = _configPathBox?.Text ?? _configDraft;
        window.Content = null;
        _configPathBox = _logBox = _developerHistoryText = null;
        _statusText = _percentText = null;
        _serviceLabel = _stageLabel = _announcer = _downloadCancellationGuidance = _downloadDetails = null;
        _progress = null;
        _projectList = null;
        _developerServiceVersion = null;
        _enterpriseProjects = null;
        _projectSearchEmpty = null;
        _enterpriseScroll = _actionDetails = null;
        _projectCardsView = null;
        _actionButtons.Clear();
        _selectionControls.Clear();
        ReleaseLauncherUpdatePanel();
        DisposeProjectBitmaps();
        _launcherMark?.Dispose();
        _launcherMark = null;
    }

    private void DisposeProjectBitmaps()
    {
        _projectCardImages.Clear();
        foreach (var bitmap in _projectVisualCache.Values)
            bitmap.Dispose();
        _projectVisualCache.Clear();
        foreach (var bitmap in _heroBitmapsByWidth.Values.SelectMany(cache => cache.Values))
            bitmap.Dispose();
        _heroBitmapsByWidth.Clear();
    }

    internal void EndSession()
    {
        if (_windowClosed) return;
        _windowClosed = true;
        InvalidateProjectStorage();
        _trayLifetime.Cancel();
        _trayLifetime.Dispose();
        _trayNotice?.Close();
        _projectCardLifetime.Cancel();
        _runtimeWatches.Clear();
        _agentStatusTimer.Stop();
        _sessionEnded?.Invoke();
    }
}
