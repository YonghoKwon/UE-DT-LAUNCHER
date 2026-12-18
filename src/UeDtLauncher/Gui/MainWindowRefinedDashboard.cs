using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow : Window
{
    private readonly LauncherStartupOptions _startupOptions;
    private readonly LauncherDashboardViewModel _viewModel = new();
    private LauncherConfig _config { get => _viewModel.Config; set => _viewModel.Config = value; }
    private ProjectUiConfig _selectedProject { get => _viewModel.SelectedProject; set => _viewModel.SelectedProject = value; }
    private CatalogSnapshot _catalog { get => _viewModel.Catalog; set => _viewModel.Catalog = value; }
    private string _search { get => _viewModel.Search; set => _viewModel.Search = value; }
    private string _catalogState { get => _viewModel.CatalogState; set => _viewModel.CatalogState = value; }
    private string _installState { get => _viewModel.InstallState; set => _viewModel.InstallState = value; }
    private string _installDetail { get => _viewModel.InstallDetail; set => _viewModel.InstallDetail = value; }
    private string _releaseNotes { get => _viewModel.ReleaseNotes; set => _viewModel.ReleaseNotes = value; }
    private bool _running
    {
        get => _viewModel.Running;
        set
        {
            _viewModel.Running = value;
            if (value) _trayCheck?.Cancel();
            else DispatchPendingTrayCheck();
            RenderLauncherUpdate();
        }
    }
    private string _agentState { get => _viewModel.AgentState; set => _viewModel.AgentState = value; }
    private bool _agentStatusRefreshing;
    private bool _startupInitialized;
    private bool _showStartupSkeleton;
    private Exception? _configurationError;
    private readonly ILauncherUiBackend _uiBackend;
    private readonly Func<string, Task<LauncherConfig>> _runtimeConfigLoader;
    private readonly Func<LauncherConfig, bool, Action<string>, Task<PortableMaintenanceResult>> _runPortableMaintenance;
    private readonly Func<string, CancellationToken, Task<LauncherConfig>> _readOnlyRuntimeConfigLoader;
    private readonly Func<LauncherConfig, RollbackPreview, Task<LauncherRestoreResult>> _restorePreview;
    private readonly Func<LauncherConfig, Task<RollbackPreview?>> _managedRollbackPreview;
    private readonly Func<LauncherConfig, string, CancellationToken, Task<CatalogSnapshot>>? _catalogLoader;
    private readonly Func<string, bool, DoctorTarget?, CancellationToken, Task<(DoctorReport Report, string? PortableOrigin)>> _doctor;
    private readonly Func<Task<ManagedAgentResponse>> _agentStatusProbe;
    private bool _windowMetricsInitialized;
    private bool _allowAutomaticChecks;
    private readonly string? _preferencesPath;
    internal Task StartupCompletion { get; private set; } = Task.CompletedTask;
    private int _layoutBucket = -1;
    private int _nextTabIndex;
    private readonly DispatcherTimer _agentStatusTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly Dictionary<string, Bitmap> _projectVisualCache = new(StringComparer.OrdinalIgnoreCase);

    private TextBox? _configPathBox;
    private TextBox? _logBox;
    private TextBlock? _statusText;
    private TextBlock? _percentText;
    private ProgressBar? _progress;
    private StackPanel? _projectList;
    private readonly List<Button> _actionButtons = new();
    private FileLogger? _fileLogger;

    // Download speed tracking for the status line.
    private TextBlock? _downloadDetails;

    private string BaseDir => LauncherUpdateStartup.BaseDirectory;
    private string ConfigPath => ResolvePath(_configPathBox?.Text ?? _configDraft ?? _startupOptions.ConfigPath);
    private bool IsDeveloper => _viewModel.IsDeveloper;
    private string CurrentPlatform => OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
    private ProjectStatePaths SelectedStatePaths =>
        _selectedRuntimeConfig is { } runtime
            ? new ProjectStatePaths(Path.GetDirectoryName(runtime.InstallStatePath)!, runtime.StagingDir, runtime.BackupDir,
                runtime.InstalledManifestPath, runtime.InstallStatePath, runtime.AppPidPath, LauncherPaths.UpdateLockPath(runtime))
            : LauncherPaths.For(_config, ConfigPath, _selectedProject.ProjectId, CurrentPlatform);
    private LauncherConfig? _selectedRuntimeConfig;
    private bool UsesDistributionServer => _config.IsManagedDeployment || !string.IsNullOrWhiteSpace(_config.DistributionServerUrl);

    public MainWindow() : this(LauncherStartupOptions.Discover(Array.Empty<string>()))
    {
    }

    public MainWindow(LauncherStartupOptions startupOptions) : this(startupOptions, null, null, true) { }

    internal MainWindow(LauncherStartupOptions startupOptions, LauncherDashboardViewModel? model, LauncherUiPreferences? preferences, bool startServices, ILauncherUiBackend? backend = null,
        Func<LauncherConfig, string, CancellationToken, Task<CatalogSnapshot>>? catalogLoader = null,
        Func<string, bool, DoctorTarget?, CancellationToken, Task<(DoctorReport Report, string? PortableOrigin)>>? doctor = null,
        Func<string, Task<LauncherConfig>>? runtimeConfigLoader = null,
        Func<LauncherConfig, RollbackPreview, Task<LauncherRestoreResult>>? restorePreview = null,
        Func<LauncherConfig, Task<RollbackPreview?>>? managedRollbackPreview = null,
        string? preferencesPath = null,
        Func<Task<ManagedAgentResponse>>? agentStatusProbe = null,
        Func<LauncherConfig, bool, Action<string>, Task<PortableMaintenanceResult>>? runPortableMaintenance = null,
        bool deferServices = false, string? enrollmentProfilePath = null)
    {
        _uiBackend = backend ?? new LauncherUiBackend();
        _runtimeConfigLoader = runtimeConfigLoader ??
            (path => LauncherPaths.LoadResolvedAsync(path, default, false, LauncherBuildInfo.RequireGuiRegistration));
        _runPortableMaintenance = runPortableMaintenance ?? RunPortableMaintenanceAsync;
        _readOnlyRuntimeConfigLoader = runtimeConfigLoader is null
            ? (path, token) => LauncherPaths.LoadResolvedAsync(path, token, true, LauncherBuildInfo.RequireGuiRegistration)
            : (path, _) => runtimeConfigLoader(path);
        _managedRollbackPreview = managedRollbackPreview ?? PreviewManagedRollbackAsync;
        _restorePreview = restorePreview ?? ((config, preview) => config.IsManagedDeployment
            ? RestoreManagedPreviewAsync(config, preview)
            : Task.Run(async () => { await BackupManager.RestoreSelectionAsync(config, preview.BackupId, expectedFingerprint: preview.MetadataFingerprint); return new LauncherRestoreResult(LauncherRestoreDisposition.Applied); }));
        _catalogLoader = catalogLoader;
        _doctor = doctor ?? ((path, online, target, token) => LauncherDoctor.RunWithConnectionAsync(path, online, target, token,
            validateDisplay: online ? LauncherBuildInfo.RequireGuiRegistration : null));
        _agentStatusProbe = agentStatusProbe ?? (() => new ManagedAgentClient().SendAsync("status", timeout: TimeSpan.FromSeconds(2)));
        _startupOptions = startupOptions;
        _enrollmentProfilePath = enrollmentProfilePath ??
            Path.Combine(LauncherUpdateStartup.BaseDirectory, EnrollmentWizard.ProfileFileName);
        _allowAutomaticChecks = startServices && !deferServices;
        _preferencesPath = preferencesPath;
        if (model is not null) _viewModel = model;
        if (IsDeveloper) _developerHistory.CollectionChanged += (_, _) => RefreshDeveloperHistory();
        _preferences = preferences ?? (startServices ? LauncherUiPreferences.Load(preferencesPath) : new());
        InitializeComponent();
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (model is null) LoadConfig();
        else { ResetTrayStatus(); SelectProject(); }
        _showStartupSkeleton = startServices && _configurationError is null;
        Build();

        _agentStatusTimer.Tick += async (_, _) => await PollStatusAsync();
        StartStatusPolling();
        AttachPresentation(this, startServices);
        if (_allowAutomaticChecks) Opened += (_, _) => StartOpenedServices();
    }

    internal bool CanConfirmLauncherStartup => _configurationError is null;

    internal void StartDeferredServices()
    {
        _allowAutomaticChecks = true;
        StartStatusPolling();
        StartOpenedServices();
    }

    private void StartOpenedServices()
    {
        if (_startupStarted) return;
        _startupStarted = true;
        StartupCompletion = StartAsync();
    }

    private async Task StartAsync()
    {
        await RebindUserLoggerAsync();
        if (_windowClosed) return;
        if (IsPresentationVisible && CanRunWindowsFirstLaunch)
            await OpenWindowsFirstLaunchAsync();
        if (_windowClosed) return;
        await InitializeStartupAsync();
        if (_windowClosed) return;
        await ShowFirstRunGuideAsync();
        OfferRecommendationChange();
    }

    private async Task InitializeStartupAsync()
    {
        if (_startupInitialized) return;
        _startupInitialized = true;
        if (_configurationError is not null)
        {
            _viewModel.GeneralState = GeneralLauncherState.ConfigurationRequired;
            CaptureStartupFailure();
            HideStartupSkeleton();
            return;
        }

        _viewModel.GeneralState = GeneralLauncherState.Checking;
        if (!_showStartupSkeleton)
        {
            _showStartupSkeleton = true;
            Build();
        }
        try
        {
            if (OperatingSystem.IsWindows() && !_config.IsManagedDeployment && _config.SchemaVersion == 3 &&
                _config.Security.AuthenticationMode == "request-signature-v1" && _config.Security.CredentialName is { } name)
            {
                // Startup can recover the current account's private key ACL. Read-only
                // diagnostics use the ordinary reader and leave the filesystem alone.
                try { _ = DeviceCredentials.ReadForCurrentSession(name, DeviceCredentials.StorageLayout("portable")); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                    System.Security.Cryptography.CryptographicException or JsonException) { }
            }
            var serviceAvailable = await RefreshAgentStatusAsync();
            if (_config.IsManagedDeployment && !serviceAvailable)
            {
                _installState = "확인 필요";
                _installDetail = "업데이트 서비스에 연결한 뒤 다시 확인해 주세요.";
                _viewModel.GeneralState = GeneralLauncherState.RecoverableError;
                _presentation.Title = "업데이트 서비스 연결이 필요합니다"; _presentation.Percent = null;
                RecordDeveloperHistory("서비스 연결", "확인", LauncherHistoryResult.Failed);
                SetErrorDetails(LauncherUiError.From(new AgentConnectionException(new IOException())));
                return;
            }
            if (await RefreshCatalog(false, suppressDialog: true) && HasProject)
                await RefreshAuthorizedSelectionAsync(suppressDialog: true);
        }
        finally
        {
            CaptureStartupFailure();
            HideStartupSkeleton();
        }
    }

    private void HideStartupSkeleton()
    {
        if (!_showStartupSkeleton) return;
        _showStartupSkeleton = false;
        if (IsPresentationVisible && (!ShowsProjectCards || StartupFailureVisible)) Build();
    }

    private void LoadConfig() => ApplyDisplayConfig(ReadDisplayConfig(ConfigPath));

    private static (LauncherConfig Config, Exception? Error) ReadDisplayConfig(string path)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<LauncherConfig>(ReadDisplayText(path), JsonFiles.Options)
                ?? throw new ArgumentException("Launcher configuration is empty.");
            LauncherBuildInfo.RequireGuiRegistration(parsed);
            if (parsed.Projects is null || parsed.Security is null || parsed.Performance is null ||
                parsed.Projects.Any(p => p is null || string.IsNullOrWhiteSpace(p.ProjectId) || p.VisibleToProfiles is null || p.VisibleToProfiles.Any(v => v is null)))
                throw new ArgumentException("Launcher display configuration is incomplete.");
            foreach (var project in parsed.Projects)
                if (string.IsNullOrWhiteSpace(project.DisplayName)) project.DisplayName = project.ProjectId;
            return (parsed, null);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return (new LauncherConfig(), new FileNotFoundException("Launcher display configuration is missing."));
        }
        catch (UnauthorizedAccessException)
        {
            return (new LauncherConfig(), new ConfigurationAccessException());
        }
        catch (Exception error)
        {
            return (new LauncherConfig(), error);
        }
    }

    private static string ReadDisplayText(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            using var input = PortableConfigGeneration.OpenForRead(path);
            using var reader = new StreamReader(input);
            return reader.ReadToEnd();
        }
        try { return File.ReadAllText(path); }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() &&
            EnrollmentWizard.IsWindowsUserConfiguration(path, LauncherUpdateStartup.BaseDirectory))
        {
            WindowsPortableStorage.RepairOwnedFile(path, requireProtectedAcl: false);
            return File.ReadAllText(path);
        }
    }

    private readonly Dictionary<string, (string? DisplayName, string? HeroPath, string? ThumbnailPath)> _localProjectVisuals =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _legacyRegistrationRole;

    private void ApplyDisplayConfig((LauncherConfig Config, Exception? Error) display)
    {
        _installedAppsDialog?.Close();
        InvalidateProjectStorage();
        _legacyRegistrationRole = IsDeveloper && display.Error is null && !display.Config.HasExplicitClientProfile;
        (_config, _configurationError) = display;
        _localProjectVisuals.Clear();
        foreach (var project in _config.Projects)
            _localProjectVisuals.TryAdd(project.ProjectId, (project.DisplayName, project.HeroPath, project.ThumbnailPath));
        ResetTrayStatus();
        ResetProjectCards();
        if (_configurationError is { } failure)
        {
            var error = LauncherUiError.From(failure switch
            {
                FileNotFoundException => new AgentOperationException(
                    MissingEnrollmentProfile ? "enrollment-profile-missing" : "not-configured",
                    Guid.NewGuid().ToString("N"), "Launcher display configuration is missing."),
                ConfigurationAccessException => failure,
                _ => new ArgumentException("Invalid launcher configuration.", failure)
            });
            _presentation.Title = "런처 설정을 확인해 주세요.";
            RecordDeveloperHistory("화면 설정", "확인", LauncherHistoryResult.Failed);
            SetErrorDetails(error);
            if (!_startupInitialized) _startupSupportId = error.SupportId;
            _installState = "설정 확인 필요";
            _installDetail = failure is CliArgumentException ? failure.Message : error.Message;
            _viewModel.GeneralState = GeneralLauncherState.ConfigurationRequired;
        }

        _config.TargetPlatform = CurrentPlatform;
        if (!IsDeveloper)
        {
            _config.Environment = "prod";
            _config.Channel = "stable";
            _config.VersionPolicy = "latest";
            _config.RequestedVersion = null;
        }
        _agentState = _config.IsManagedDeployment ? LauncherDashboardViewModel.ConnectionLabel(IsDeveloper, ServiceConnectionState.Checking) : "로컬 모드";
        _serviceVersion = null;
        _lastServiceCheck = null;

        if (_config.Projects.Count == 0)
        {
            _config.Projects.Add(new ProjectUiConfig
            {
                ProjectId = _config.ProjectId ?? "ue-dt-project",
                DisplayName = _config.ProjectId ?? "UE-DT 프로젝트",
                Description = IsDeveloper ? "개발자용 배포 프로젝트입니다." : "운영 안정화 배포 프로젝트입니다.",
                Status = IsDeveloper ? "개발 중" : "안정 버전",
                InstallPath = _config.InstallDir,
                Technology = CurrentPlatform,
                IsPinned = true
            });
        }
        SelectProject();
    }

    private void SelectProject()
    {
        var projects = _viewModel.ProjectsForProfile().ToList();
        _selectedProject = projects.FirstOrDefault(p => string.Equals(p.ProjectId, _config.ProjectId, StringComparison.OrdinalIgnoreCase))
            ?? projects.FirstOrDefault()
            ?? new ProjectUiConfig { ProjectId = "", DisplayName = "사용 가능한 프로젝트가 없습니다" };
        _config.ProjectId = _selectedProject.ProjectId;
        UpdateReleaseNotes();
    }

    private IEnumerable<ProjectUiConfig> VisibleProjects()
    {
        return _viewModel.VisibleProjects();
    }

    private void Build()
    {
        if (!_windowClosed && (!_releasePresentation || _presentationWindow is not null))
            BuildEnterprise();
    }

    private double CurrentLayoutWidth() => PresentationWindow.ClientSize.Width > 0
        ? PresentationWindow.ClientSize.Width : PresentationWindow.Width;
    private int VisibleProjectCount() => _viewModel.ProjectsForProfile().Take(2).Count();
    private LauncherLayoutPolicy CurrentLayout() => LauncherLayoutPolicy.For(CurrentLayoutWidth(), VisibleProjectCount(), IsDeveloper);
    private static int GeneralLayoutBucket(double width) => width < 800 ? 0 : width < 1100 ? 1 : 2;


}
