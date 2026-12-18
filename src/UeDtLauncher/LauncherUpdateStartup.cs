using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

internal static partial class LauncherUpdateStartup
{
    private const string SlotArgument = "--launcher-slot-session";
    private const string SlotFallbackEnvironment = "UE_DT_LAUNCHER_SLOT_INVENTORY_FALLBACK";
    private const string FallbackNotice = "런처 새 버전 적용 실패 — 이전 버전 사용 중";
    private const string SlotInventoryFallbackNotice = "런처 새 버전 폴더의 파일 구성이 변경되어 이전 버전을 사용 중입니다.";
    private const string Administrator = "런처 업데이트는 관리자가 진행합니다.";
    internal const string FirstLaunchPendingNotice = "런처 자체 업데이트 보류 · 처음 설정의 업데이트 확인을 마치세요";
    private static string? _root;
    private static PortableLauncherUpdate? _update;
    private static LauncherConfig? _config;
    private static string? _diagnosticConfigPath;
    private static LauncherUpdateReason _startupReason = LauncherUpdateReason.Configuration;
    private static Exception? _startupError;
    private static bool _managed;
    private static NamedPipeClientStream? _trial;
    private static NamedPipeClientStream? _trialController;
    private static string? _attempt;
    private static LauncherUpdateSlot? _trialSlot;
    private static SingleInstanceLock? _session;
    private static readonly CancellationTokenSource StagingLifetime = new();
    private static readonly TimeSpan StagingShutdownGrace = TimeSpan.FromSeconds(2);
    private static Task? _staging;
    private static LauncherUpdateSlot? _verifiedForAutoApply;
    internal sealed record StageNotice(string Text, bool Downloading = false, int? Percent = null,
        bool Verifying = false, bool Ready = false, LauncherUpdateSlot? Candidate = null);
    private static StageNotice? _stageNotice;
    private static LauncherUpdateFolderFailure[] _folderFailures = [];
    private static bool _applied;
    private static bool _startupCheckStarted;
    private static bool _slotInventoryRejected;
    private static bool _firstLaunchPending;
    private sealed record TrialProcess(Process Process, NamedPipeServerStream? Channel, LauncherGuiInstance? Receiver) : IDisposable
    {
        public void Dispose()
        {
            Channel?.Dispose();
            Receiver?.Dispose();
            Process.Dispose();
        }
    }

    internal static string BaseDirectory => _root ?? AppContext.BaseDirectory;

    internal static string CrashLogDirectory(string directory) =>
        LauncherSlotPaths.Default(Path.Combine(directory, "logs"));

    internal static string? LogCleanupLauncherDirectory(string? executable, string configPath)
    {
        if (executable is null || !Path.IsPathFullyQualified(executable) || Path.GetDirectoryName(executable) is not { } directory)
            return null;
        if (LauncherSlotPaths.Find(directory) is not { } location) return directory;
        return IsRecordedSlot(location, executable, ["--config", configPath], dispatchMode: null) ? location.Bootstrap : null;
    }

    internal static bool IsDownloading => Volatile.Read(ref _stageNotice)?.Downloading == true;
    internal static StageNotice? UpdatePresentation => Volatile.Read(ref _stageNotice) is
        { } status && (status.Downloading || status.Verifying || status.Ready) ? status : null;
    internal static bool Applied => Volatile.Read(ref _applied);
    internal static bool IsFirstLaunchPending => Volatile.Read(ref _firstLaunchPending);
    internal static HttpClient? StagingClientForTest { get; set; }
    internal static string? StagingVersionForTest { get; set; }
    internal static Task? CurrentStagingTask => _staging;
    internal static LauncherUpdateFolderFailure[] FolderFailures => Volatile.Read(ref _folderFailures);

    internal static void SetFirstLaunchPending(bool pending)
    {
        Volatile.Write(ref _firstLaunchPending, pending);
        if (pending)
        {
            if (_update is null) SetStageNotice(new(FirstLaunchPendingNotice));
        }
        else if (Volatile.Read(ref _stageNotice)?.Text == FirstLaunchPendingNotice)
        {
            Volatile.Write(ref _stageNotice, null);
            StatusChanged?.Invoke();
        }
    }

    internal static async Task<bool> OnFirstLaunchCompletedAsync(string configPath, CancellationToken cancellationToken = default,
        Func<bool>? isStillCurrent = null, Func<string, CancellationToken, Task<LauncherConfig>>? readConfigAsync = null,
        string? rootOverride = null, string? executableOverride = null)
    {
        SetFirstLaunchPending(false);
        if (!OperatingSystem.IsWindows() || _managed || _update is not null || string.IsNullOrWhiteSpace(configPath) ||
            (readConfigAsync is null && !File.Exists(configPath))) return false;
        try
        {
            var root = rootOverride ?? BaseDirectory;
            var executable = executableOverride ?? Environment.ProcessPath;
            var update = new PortableLauncherUpdate(root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
            if (executable is null || !string.Equals(Path.GetFileName(executable), update.ExecutableName, StringComparison.Ordinal))
                return false;
            var reader = readConfigAsync ?? ((path, token) => JsonFiles.ReadAsync<LauncherConfig>(path, token));
            var config = await reader(configPath, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested || (isStillCurrent is not null && !isStillCurrent()))
                return false;
            LauncherBuildInfo.RequireGuiRegistration(config);
            if (config.IsManagedDeployment) return false;
            LauncherPaths.ResolveInPlace(config, configPath);
            LauncherConfigValidator.Validate(config);
            if (!PortableLauncherUpdate.Eligible(config)) return false;
            using var paths = update.BindProtectedPaths(config, configPath);
            if (cancellationToken.IsCancellationRequested || (isStillCurrent is not null && !isStillCurrent()))
                return false;
            if (!HoldSession(update)) return false;
            if (cancellationToken.IsCancellationRequested || (isStillCurrent is not null && !isStillCurrent()))
            {
                ReleaseSession();
                return false;
            }
            _root = root;
            _diagnosticConfigPath = Path.GetFullPath(configPath);
            _config = config;
            _update = update;
            _startupError = null;
            StatusChanged?.Invoke();
            return true;
        }
        catch (Exception error) when (Expected(error)) { return false; }
    }

    internal static void ResetStateForTest()
    {
        ReleaseSession();
        _root = null;
        _update = null;
        _config = null;
        _diagnosticConfigPath = null;
        _startupError = null;
        _managed = false;
        _startupCheckStarted = false;
        _staging = null;
        StagingClientForTest = null;
        StagingVersionForTest = null;
        Volatile.Write(ref _firstLaunchPending, false);
        Volatile.Write(ref _stageNotice, null);
    }

    internal static string? Notice()
    {
        if (_managed) return Administrator;
        var status = Volatile.Read(ref _stageNotice);
        if (_slotInventoryRejected)
            return status?.Text is { } detail && detail != FallbackNotice
                ? SlotInventoryFallbackNotice + "\n" + detail : SlotInventoryFallbackNotice;
        if (status is not null) return status.Text;
        try { return _update?.Notice; }
        catch (Exception error) when (Expected(error)) { return null; }
    }

    internal static bool IsTrial => _trial is not null;
    internal static string TrialAttempt => _attempt ?? throw new InvalidOperationException("No launcher trial was started.");
    internal static event Action? StatusChanged;
    internal static event Action<string>? StartupCheckFailed;

    internal static bool WantsGui(string[] args) =>
        Program.StartsGui(args.Length >= 3 && args[0] == SlotArgument ? args[3..] : args);

    internal static bool TryEnter(ref string[] args, out int exit, bool powershell = false)
    {
        exit = 0;
        var executable = Environment.ProcessPath;
        if (executable is null || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux())) return false;
        var directory = Path.GetDirectoryName(executable)!;
        var dispatch = args.Length >= 3 && args[0] == SlotArgument;
        var location = LauncherSlotPaths.Find(directory);
        var fromSlot = location is not null && IsRecordedSlot(location, executable, args, dispatch ? args[1] : null);
        string? pipe = null;
        if (dispatch)
        {
            if (!fromSlot || args[1] is not ("active" or "trial" or "probe") ||
                !Guid.TryParseExact(args[2], "N", out _))
            {
                exit = 2;
                return true;
            }
            if (args[1] == "trial") pipe = args[2];
            if (args[1] == "active")
                _slotInventoryRejected = Environment.GetEnvironmentVariable(SlotFallbackEnvironment) == "1";
            args = args[3..];
        }
        _root = fromSlot ? location!.Bootstrap : directory;

        var gui = Program.StartsGui(args);
        var buildInfo = args.SequenceEqual(["--build-info"]);
        var activePath = Program.RequestsActiveLauncherPath(args);
        var cli = OperatingSystem.IsLinux() && !gui && Program.StartsClientRun(args);
        var query = Program.SlotQuery(args);
        var applicable = OperatingSystem.IsWindows() && gui || cli || buildInfo || activePath || query is not null;
        // A damaged or unconfirmed candidate is never allowed to stage updates in its own directory.
        if (!applicable || fromSlot && buildInfo || location is not null && !fromSlot) return false;

        var phase = LauncherUpdateReason.Configuration;
        try
        {
            var update = new PortableLauncherUpdate(_root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
            if (!string.Equals(Path.GetFileName(executable), update.ExecutableName, StringComparison.Ordinal)) return false;
            var configPath = gui || buildInfo && OperatingSystem.IsWindows()
                ? LauncherStartupOptions.Discover(Program.GuiArgs(args), baseDirectory: _root).ConfigPath
                : query == "doctor" ? Program.QueryDoctorConfigPath(args) : Program.ClientConfigPath(args);
            if (!buildInfo && !activePath && query is null) _diagnosticConfigPath = Path.GetFullPath(configPath);
            _managed = IsManagedRoot(_root);
            if (!File.Exists(configPath))
            {
                if (pipe is not null) throw new InvalidDataException("Launcher trial configuration is unavailable.");
                if (gui && !args.Contains("--config") &&
                    !args.Contains(WindowsIntegration.ShortcutGuiCommand)) _diagnosticConfigPath = null;
                return false;
            }
            // Managed GUI display configurations can contain only the selected project.
            var config = JsonFiles.ReadAsync<LauncherConfig>(configPath).GetAwaiter().GetResult();
            if (gui) LauncherBuildInfo.RequireGuiRegistration(config);
            else LauncherBuildInfo.RequireClientRegistration(config);
            _managed |= config.IsManagedDeployment;
            if (_managed)
            {
                if (pipe is not null) throw new InvalidDataException("Launcher trial cannot use a managed configuration.");
                if (cli) Console.Error.WriteLine(Administrator);
                return false;
            }
            LauncherPaths.ResolveInPlace(config, configPath);
            LauncherConfigValidator.Validate(config);
            if (!PortableLauncherUpdate.Eligible(config))
            {
                _startupReason = LauncherUpdateReason.Ineligible;
                if (pipe is not null) throw new InvalidDataException("Launcher trial configuration is ineligible.");
                return false;
            }
            if (OperatingSystem.IsWindows() && gui && WindowsFirstLaunch.IsBase(_root, executable) &&
                EnrollmentWizard.IsWindowsUserConfiguration(configPath, _root) && WindowsFirstLaunch.IsPending(configPath))
            {
                _diagnosticConfigPath = null;
                SetFirstLaunchPending(true);
                return false;
            }
            phase = LauncherUpdateReason.ProtectedPath;
            _config = config;
            using var paths = update.BindProtectedPaths(config, configPath);
            _update = update;

            if (pipe is not null)
            {
                var trialState = update.ReadState();
                _trialSlot = trialState.Trial;
                if (_trialSlot is null || trialState.TrialAttempt is { } recordedAttempt && recordedAttempt != pipe ||
                    !SafePath.FileSystemComparer.Equals(executable, update.Executable(_trialSlot)))
                    throw new InvalidDataException("Launcher process does not match the staged trial.");
                _attempt = pipe;
                if (OperatingSystem.IsWindows()) ReadTrialRestart(update, trialState, _trialSlot, configPath);
                _trial = new NamedPipeClientStream(".", "ue-dt-launcher-update-" + pipe, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                _trial.Connect(5000);
                if (cli && !ConfirmTrialAsync().GetAwaiter().GetResult())
                {
                    exit = 1;
                    return true;
                }
                return false;
            }
            if (buildInfo)
            {
                var output = UseKnownSlot(update.ConfirmedSlots(update.ReadState()), (slot, token) =>
                {
                    var expected = update.VerifySlotAsync(config, slot, token).GetAwaiter().GetResult();
                    return ProbeAsync(update.Executable(slot), expected, token).GetAwaiter().GetResult();
                });
                if (output is null) return false;
                Program.MachineStdout().Write(output);
                return true;
            }
            if (activePath)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                exit = WriteActiveLauncherPathAsync(update, config, Program.MachineStdout(), Console.Error, deadline.Token)
                    .GetAwaiter().GetResult();
                return true;
            }

            if (fromSlot)
            {
                if (gui) HoldSession(update);
                RecordSlotInventoryFallback(config, cli);
                return false;
            }
            phase = LauncherUpdateReason.StateRead;
            var initial = update.ReadState();
            if (query is not null)
            {
                var queryArgs = args;
                using var delegated = UseKnownSlot(update.ConfirmedSlots(initial).Where(slot => slot == initial.Active), (slot, token) =>
                {
                    update.VerifySlotAsync(config, slot, token).GetAwaiter().GetResult();
                    return Start(update.Executable(slot), queryArgs, "active", powershell: powershell);
                });
                if (delegated is null) return false;
                delegated.WaitForExit();
                exit = delegated.ExitCode;
                return true;
            }
            var configBoundShortcut = gui && OperatingSystem.IsWindows();
            var activationConfig = configBoundShortcut ? configPath : null;
            // A slot built before direct-start binding still honors the explicit shortcut entry.
            var launchArgs = configBoundShortcut ? [WindowsIntegration.ShortcutGuiCommand, "--config", configPath] : args;
            TrialProcess? promoted = null;
            var lockUnavailable = false;
            SingleInstanceLock? lease = null;
            try { update.TryLock(out lease); }
            catch (Exception error) when (Expected(error)) { lockUnavailable = true; }
            if (lease is not null)
            {
                using (lease)
                {
                    var state = update.RecoverStartupState();
                    var ownsSession = !gui || HoldSession(update);
                    if (!ownsSession && ActivateExistingGui(activationConfig)) return true;
                    if (ownsSession && state.Pending is { } pending)
                    {
                        promoted = TryCandidate(update, config, state, pending, launchArgs, gui, configPath, configBoundShortcut);
                        if (promoted is null) state = update.ReadState();
                    }
                    initial = state;
                }
            }
            else if (gui && !lockUnavailable)
            {
                if (ActivateExistingGui(activationConfig)) return true;
                if (initial.Trial is not null)
                {
                    if (activationConfig is null || ActivateExistingGui(activationConfig, TimeSpan.FromSeconds(30))) return true;
                    throw new LauncherConfigActivationException();
                }
                HoldSession(update);
            }
            if (promoted is not null)
            {
                using (promoted)
                {
                    if (gui)
                    {
                        promoted.Process.WaitForExit();
                        exit = promoted.Process.ExitCode;
                    }
                    else
                    {
                        try { exit = ForwardCliAsync(promoted.Process).GetAwaiter().GetResult(); }
                        catch (Exception error) when (Expected(error)) { exit = 1; }
                    }
                }
                return true;
            }
            if (cli && update.Notice is { } status) Console.Error.WriteLine(status);
            using var normal = UseKnownSlot(update.ConfirmedSlots(initial), (slot, token) =>
            {
                try { update.VerifySlotAsync(config, slot, token).GetAwaiter().GetResult(); }
                catch (LauncherUpdateSlotInventoryException) { _slotInventoryRejected = true; throw; }
                var target = update.Executable(slot);
                if (!CanDelegateLauncherStart(target, configBoundShortcut)) return null;
                ReleaseSession();
                return Start(target, launchArgs, "active");
            });
            if (normal is null)
            {
                RecordSlotInventoryFallback(config, cli);
                return false;
            }
            if (!gui)
            {
                normal.WaitForExit();
                exit = normal.ExitCode;
            }
            return true;
        }
        catch (Exception error) when (error is not PortableConfigurationReadTimeoutException && Expected(error))
        {
            if (activePath)
            {
                if (error is CryptographicException or InvalidDataException)
                    Console.Error.WriteLine(DiagnosticRedactor.Redact(error.Message));
                CliErrors.Write(Console.Error, error);
                exit = 1;
                return true;
            }
            if (!dispatch)
            {
                _startupError = error;
                _startupReason = phase;
                if (phase == LauncherUpdateReason.ProtectedPath && _diagnosticConfigPath is { } path)
                {
                    var check = LauncherUpdateDiagnostics.Result(phase, error);
                    Volatile.Write(ref _folderFailures, check.PathFailure?.UpdateFolders ?? []);
                    LauncherUpdateDiagnostics.Write(BaseDirectory, path, check, phase, error, _config);
                }
                return false;
            }
            exit = 1;
            return true;
        }
    }

    internal static async Task<int> WriteActiveLauncherPathAsync(PortableLauncherUpdate update, LauncherConfig config,
        TextWriter output, TextWriter error, CancellationToken token)
    {
        var state = update.ReadState();
        if (state.Active is null)
        {
            if (!update.HasNoSlotHistory() &&
                !await update.VerifyFirstPendingSlotAsync(config, state, token).ConfigureAwait(false) &&
                !await update.VerifyFirstFailedLinuxUpdateAsync(config, state, token).ConfigureAwait(false))
                throw new InvalidDataException("활성 슬롯의 상태 또는 승인 기록을 확인할 수 없습니다.");
            error.WriteLine("launcher-slot-absent");
            return 8;
        }
        var slot = update.ConfirmedSlots(state).FirstOrDefault(candidate => candidate == state.Active)
            ?? throw new InvalidDataException("활성 슬롯의 상태 또는 승인 기록을 확인할 수 없습니다.");
        await update.VerifySlotAsync(config, slot, token).ConfigureAwait(false);
        output.WriteLine(update.Executable(slot));
        return 0;
    }

    private static bool IsRecordedSlot(LauncherSlotPaths.Location location, string executable, string[] args, string? dispatchMode)
    {
        try
        {
            LauncherConfig? config = null;
            if (dispatchMode is null && FindSlotConfig(location.Bootstrap, args) is { } configPath)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                config = JsonFiles.ReadAsync<LauncherConfig>(configPath, timeout.Token).GetAwaiter().GetResult();
                LauncherPaths.ResolveInPlace(config, configPath);
                if (!PortableLauncherUpdate.Eligible(config)) return false;
            }
            return LauncherSlotPaths.MatchesRecordedExecutable(location, executable, dispatchMode is "trial" or "probe", config);
        }
        catch (Exception error) when (error is not PortableConfigurationReadTimeoutException && Expected(error)) { return false; }
    }

    private static string? FindSlotConfig(string bootstrap, string[] args)
    {
        var startup = LauncherStartupOptions.Discover(Program.GuiArgs(args), baseDirectory: bootstrap);
        if (startup.ConfigExists) return startup.ConfigPath;
        if (startup.ConfigSource != LauncherConfigSource.Explicit && OperatingSystem.IsWindows())
        {
            var registered = EnrollmentWizard.WindowsUserConfiguration(bootstrap);
            if (File.Exists(registered)) return registered;
        }
        return null;
    }

    private static void RecordSlotInventoryFallback(LauncherConfig config, bool cli)
    {
        if (!_slotInventoryRejected || _diagnosticConfigPath is not { } path) return;
        const LauncherUpdateReason reason = LauncherUpdateReason.SlotInventoryFallback;
        LauncherUpdateDiagnostics.Write(BaseDirectory, path, LauncherUpdateDiagnostics.Result(reason), reason, null, config);
        if (cli) Console.Error.WriteLine(SlotInventoryFallbackNotice);
    }

    private static bool ActivateExistingGui(string? configPath, TimeSpan? wait = null) =>
        LauncherGuiInstance.ActivateExisting(LauncherUiPreferences.DefaultPath, LauncherBuildInfo.Edition, configPath, wait);

    internal static bool CanDelegateLauncherStart(string executable, bool configBoundShortcut) =>
        !configBoundShortcut || WindowsIntegration.SupportsConfigBoundShortcuts(executable);

    internal static void ReleaseSession()
    {
        _session?.Dispose();
        _session = null;
    }

    internal static async Task<bool> ConfirmTrialAsync(Func<bool>? reserveActivation = null, Action? releaseActivation = null,
        Func<Task<bool>>? showTrialWindow = null)
    {
        var pipe = _trial;
        _trial = null;
        if (pipe is null) return true;
        var accepted = false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            await WritePhaseAsync(pipe, 1, timeout.Token).ConfigureAwait(false);
            await ReadPhaseAsync(pipe, 2, timeout.Token).ConfigureAwait(false);
            if (OperatingSystem.IsWindows() && reserveActivation?.Invoke() != true)
                return false;
            _update!.WriteHealth(_attempt!, _trialSlot!);
            await WritePhaseAsync(pipe, 3, timeout.Token).ConfigureAwait(false);
            await ReadPhaseAsync(pipe, 4, timeout.Token).ConfigureAwait(false);
            if (OperatingSystem.IsWindows())
            {
                if (showTrialWindow is null || !await showTrialWindow().WaitAsync(timeout.Token).ConfigureAwait(false))
                    return false;
                _update.WriteWindowStarted(_attempt!, _trialSlot!);
            }
            await WritePhaseAsync(pipe, 5, timeout.Token).ConfigureAwait(false);
            // After acknowledging readiness, the durable record is the only commit decision.
            accepted = await WaitForCommitAsync(pipe, () => _update.IsCommitted(_attempt!, _trialSlot!),
                controllerRequired: OperatingSystem.IsWindows()).ConfigureAwait(false);
            if (accepted)
            {
                Volatile.Write(ref _applied, true);
                if (OperatingSystem.IsWindows()) _trialController = pipe;
                else Console.Error.WriteLine($"런처 {LauncherBuildInfo.Version.Split('+', 2)[0]} 업데이트 적용됨");
            }
            return accepted;
        }
        catch (Exception error) when (Expected(error)) { return false; }
        finally
        {
            if (!accepted) releaseActivation?.Invoke();
            if (!ReferenceEquals(_trialController, pipe)) pipe.Dispose();
        }
    }

    internal static async Task<bool> WaitForCommitAsync(Stream pipe, Func<bool> committed, bool controllerRequired)
    {
        using var stop = new CancellationTokenSource();
        var closed = pipe.ReadAsync(new byte[1], stop.Token).AsTask();
        try
        {
            while (!closed.IsCompleted)
            {
                if (committed()) return true;
                await Task.WhenAny(closed, Task.Delay(50)).ConfigureAwait(false);
            }
            return !controllerRequired && committed();
        }
        finally
        {
            stop.Cancel();
            try { await closed.ConfigureAwait(false); }
            catch (Exception error) when (Expected(error)) { }
        }
    }

    internal static async Task WatchTrialControllerAsync(Action disconnected)
    {
        using var pipe = Interlocked.Exchange(ref _trialController, null);
        if (pipe is null) return;
        try { await pipe.ReadAsync(new byte[1], StagingLifetime.Token).ConfigureAwait(false); }
        catch (Exception error) when (Expected(error)) { }
        if (!StagingLifetime.IsCancellationRequested) disconnected();
    }

    internal static void BeginStaging(bool announceStartupFailure = false, bool manual = false)
    {
        if (Volatile.Read(ref _restartScheduled)) return;
        if (_slotInventoryRejected && announceStartupFailure && !_startupCheckStarted)
        {
            _startupCheckStarted = true;
            StartupCheckFailed?.Invoke(SlotInventoryFallbackNotice);
        }
        if (IsFirstLaunchPending)
        {
            SetStageNotice(new(FirstLaunchPendingNotice));
            if (manual) StartupCheckFailed?.Invoke(FirstLaunchPendingNotice);
            return;
        }
        if (_managed || _diagnosticConfigPath is null || _staging?.IsCompleted == false) return;
        announceStartupFailure &= !_startupCheckStarted;
        _startupCheckStarted = true;
        Volatile.Write(ref _verifiedForAutoApply, null);
        SetStageNotice(new(CheckingNotice));
        _staging = Task.Run(() => StageAsync(StagingLifetime.Token, announceStartupFailure, retryAuthentication: manual));
        if (OperatingSystem.IsWindows()) _staging.GetAwaiter().OnCompleted(() => StatusChanged?.Invoke());
    }

    internal static string? DiagnosticCommand()
    {
        if (!OperatingSystem.IsWindows() || _managed || _diagnosticConfigPath is not { } config ||
            Environment.ProcessPath is not { } executable) return null;
        return BuildDoctorCommand(executable, config);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static async Task<(LauncherUpdateFolderFailure[] Folders, bool Ready)> RecheckWindowsFoldersAsync()
    {
        // Finish the prior startup diagnostic before replacing its state.
        if (_staging is { } staging) await staging.ConfigureAwait(false);
        if (_managed || _config is not { } config || _diagnosticConfigPath is not { } configPath) return ([], false);
        var update = new PortableLauncherUpdate(BaseDirectory, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
        var folders = await Task.Run(update.InspectWindowsUpdateFolders).ConfigureAwait(false);
        Volatile.Write(ref _folderFailures, folders);
        if (folders.Length != 0) return (folders, false);
        try
        {
            using var paths = update.BindProtectedPaths(config, configPath);
            if (!HoldSession(update)) return ([], false);
            _startupError = null;
            _update = update;
            return ([], true);
        }
        catch (Exception error) when (Expected(error)) { return ([], false); }
    }

    internal static string BuildDoctorCommand(string executable, string config)
    {
        // Only the ASCII Base64 alphabet enters PowerShell's parser. The decoded paths are arguments.
        static string PathArgument(string value) =>
            $"([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}')))";
        return $$"""
        & {
            {{OperatorPowerShell.FailureReporter}}
            $exe = {{PathArgument(executable)}}
            $rc = 127
            try {
                if (![IO.File]::Exists($exe)) { throw '업데이트 진단 실행 파일을 찾을 수 없습니다.' }
                $global:LASTEXITCODE = $null
                & $exe --powershell doctor --online --config {{PathArgument(config)}} --format text |
                    ForEach-Object { ConvertFrom-Json -InputObject $_ } | Out-Host
                if ($null -ne $global:LASTEXITCODE) { $rc = $global:LASTEXITCODE }
                if ($rc -ne 0) { & $writeUedtError 'doctor' $rc '-' '온라인 진단의 실행 결과를 확인하세요.' }
            } catch {
                if ($null -ne $global:LASTEXITCODE -and [IO.File]::Exists($exe)) { $rc = $global:LASTEXITCODE }
                & $writeUedtError 'doctor' $rc '-' '' $_
            } finally { $global:LASTEXITCODE = $rc }
        }
        """;
    }

    internal static void EndStaging() =>
        DrainStagingAsync(StagingLifetime, _staging, StagingShutdownGrace).GetAwaiter().GetResult();

    internal static async Task DrainStagingAsync(CancellationTokenSource lifetime, Task? staging, TimeSpan grace)
    {
        var cancellation = lifetime.CancelAsync();
        try
        {
            await (staging is null ? cancellation : Task.WhenAll(cancellation, staging)).WaitAsync(grace)
                .ConfigureAwait(false);
        }
        catch (Exception error) when (error is TimeoutException || Expected(error)) { }
    }

    internal static async Task StageAsync(CancellationToken cancellationToken, bool announceStartupFailure = false,
        bool retryAuthentication = false)
    {
        if (_managed || _diagnosticConfigPath is not { } path) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var reason = _startupReason;
        var phase = reason;
        var error = _startupError;
        if (_config is not null && _update is not null)
        {
            error = null;
            int? downloaded = null;
            try
            {
                reason = await _update.StageAsync(_config, StagingVersionForTest ?? LauncherBuildInfo.Version, timeout.Token,
                    testClient: StagingClientForTest,
                    onPhase: current =>
                    {
                        phase = current;
                        if (!OperatingSystem.IsWindows()) return;
                        if (current == LauncherUpdateReason.PayloadVerification)
                            SetStageNotice(new(VerifyingNotice, Verifying: true));
                        else if (current == LauncherUpdateReason.Download)
                            SetStageNotice(DownloadPresentation(downloaded));
                    },
                    onProgress: OperatingSystem.IsWindows()
                        ? percent =>
                        {
                            downloaded = percent;
                            SetStageNotice(DownloadPresentation(percent));
                        }
                        : null, configPath: path, onReady: slot => Volatile.Write(ref _verifiedForAutoApply, slot),
                    retryAuthentication: retryAuthentication).ConfigureAwait(false);
            }
            catch (Exception failure) when (failure is not (OutOfMemoryException or StackOverflowException or AccessViolationException))
            {
                error = failure;
                reason = FailureReason(phase, failure, cancellationToken);
            }
        }
        var recordedReason = _slotInventoryRejected && reason != LauncherUpdateReason.Ready
            ? LauncherUpdateReason.SlotInventoryFallback : reason;
        var result = LauncherUpdateDiagnostics.Result(reason, error);
        Volatile.Write(ref _folderFailures, result.PathFailure?.UpdateFolders ?? []);
        var recorded = recordedReason == reason ? result : LauncherUpdateDiagnostics.Result(recordedReason, error);
        LauncherUpdateDiagnostics.Write(BaseDirectory, path, recorded, error is null ? recordedReason : phase, error, _config);
        var notice = CheckNotice(result);
        SetStageNotice(OperatingSystem.IsWindows() && reason == LauncherUpdateReason.Ready
            ? PreparedPresentation(Volatile.Read(ref _verifiedForAutoApply)) : new(notice));
        if (announceStartupFailure && NeedsStartupNotice(result)) StartupCheckFailed?.Invoke(RecoveryFailureNotice() ?? notice);
        if (OperatingSystem.IsLinux()) Console.Error.WriteLine(notice);
    }

    internal static LauncherUpdateReason FailureReason(LauncherUpdateReason phase, Exception failure, CancellationToken lifetime) =>
        failure switch
        {
            OperationCanceledException when lifetime.IsCancellationRequested => LauncherUpdateReason.Cancelled,
            OperationCanceledException or TimeoutException => LauncherUpdateReason.Timeout,
            _ => phase
        };

    internal static bool NeedsStartupNotice(LauncherUpdateCheck result) => result.Result is "failed" or "fallback";

    private static void SetStageNotice(StageNotice notice)
    {
        if (Interlocked.Exchange(ref _stageNotice, notice) != notice) StatusChanged?.Invoke();
    }

    internal const string CheckingNotice = "런처 새 버전 확인 중";
    internal const string VerifyingNotice = "런처 새 버전 검증 중";
    internal const string PreparedNotice = "런처 업데이트 준비됨";
    internal static StageNotice PreparedPresentation(LauncherUpdateSlot? candidate) =>
        new(candidate?.Version is { Length: > 0 } version ? $"{PreparedNotice} · {version}" : PreparedNotice,
            Ready: true, Candidate: candidate);
    internal static string DownloadNotice(int percent) => $"런처 새 버전 받는 중 · {percent}%";
    internal static StageNotice DownloadPresentation(int? percent) => percent switch
    {
        >= 100 => new(VerifyingNotice, Verifying: true),
        int value => new(DownloadNotice(value), Downloading: true, Percent: value),
        _ => new("런처 새 버전 받는 중", Downloading: true)
    };

    internal static string CheckNotice(LauncherUpdateCheck check) => check.Reason switch
    {
        "up-to-date" => "런처 최신 버전 사용 중",
        "slot-inventory-fallback" => SlotInventoryFallbackNotice,
        "fallback" or "candidate-rejected" => FallbackNotice,
        "ready" => PortableLauncherUpdate.ReadyNotice,
        "cancelled" => "런처 업데이트 확인이 취소됨",
        "protected-path" when check.PathFailure?.UpdateFolders is { Length: > 0 } =>
            "런처 업데이트 확인 실패 · 업데이트 폴더 권한을 확인해 주세요",
        "protected-path" when check.PathFailure?.DirectoryAccess is { } access =>
            "런처 업데이트 확인 실패 · 업데이트 폴더 권한 문제\n" + access.FormatText(),
        _ => "런처 업데이트 확인 실패 · " + (check.Reason switch
        {
            "configuration" => "런처 설정을 확인해 주세요",
            "ineligible" => "자동 업데이트를 사용할 수 없는 설정",
            "protected-path" => "업데이트 폴더의 위치 또는 권한 문제",
            "update-busy" or "storage-busy" or "trial-in-progress" => "다른 업데이트 작업 진행 중",
            "no-recommendation" => "설치할 수 있는 권장 버전 없음",
            "invalid-version" => "버전 정보 오류",
            "catalog-authentication" or "candidate-authentication" => "Linux 패키징 배포 서버 인증 실패",
            "catalog-policy" or "catalog-freshness" => "배포 목록을 검증하지 못함",
            "catalog-request" or "manifest-request" or "download" => "Linux 패키징 배포 서버에서 파일을 받지 못함",
            "manifest-url" or "manifest-verification" or "payload-verification" => "새 버전 파일을 검증하지 못함",
            "storage-limit" or "disk-full" => "저장 공간 부족",
            "disk-space-unknown" => "런처 드라이브의 여유 공간을 확인해 주세요",
            "timeout" => "확인 시간 초과",
            _ => "업데이트 파일이나 상태를 처리하지 못함"
        })
    };
    private static bool HoldSession(PortableLauncherUpdate update) =>
        _session is not null || update.TrySession(out _session);

    private static TrialProcess? TryCandidate(PortableLauncherUpdate update, LauncherConfig config, LauncherUpdateState state,
        LauncherUpdateSlot pending, string[] args, bool gui, string configPath, bool configBoundShortcut,
        string? recoveryAttempt = null)
    {
        var candidateExited = 0;
        try
        {
            using var authorize = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (recoveryAttempt is null && !update.AuthorizeAsync(config, pending, authorize.Token).GetAwaiter().GetResult())
            {
                update.Save(state with { Pending = null });
                return null;
            }
        }
        catch (Exception error) when (Expected(error)) { return null; }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var build = VerifyPendingCandidate(update, config, state, pending, configBoundShortcut, timeout.Token);
        if (build is null) return null;
        var executable = update.Executable(pending);
        Process? candidate = null;
        NamedPipeServerStream? channel = null;
        LauncherGuiInstance? productionReceiver = null;
        var transferred = false;
        var published = 0;
        var name = recoveryAttempt ?? Guid.NewGuid().ToString("N");
        try
        {
            if (state.Trial != pending || state.TrialAttempt != name)
                update.Save(state with { Trial = pending, TrialAttempt = name });
            ProbeAsync(executable, build, timeout.Token).GetAwaiter().GetResult();
            channel = new NamedPipeServerStream("ue-dt-launcher-update-" + name, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            candidate = Start(executable, args, "trial", name, redirectOutput: !gui, recovery: recoveryAttempt is not null);
            using var untilExit = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            candidate.EnableRaisingEvents = true;
            candidate.Exited += (_, _) =>
            {
                Interlocked.Exchange(ref candidateExited, 1);
                try { untilExit.Cancel(); }
                catch (ObjectDisposedException) { }
            };
            if (candidate.HasExited)
            {
                Interlocked.Exchange(ref candidateExited, 1);
                untilExit.Cancel();
            }
            channel.WaitForConnectionAsync(untilExit.Token).GetAwaiter().GetResult();
            if (PeerPid(channel) != candidate.Id) throw new InvalidDataException("Launcher startup peer did not match.");
            CompleteTrialAsync(channel, () =>
            {
                if (!gui) return;
                productionReceiver = LauncherGuiInstance.TryReserve(LauncherUiPreferences.DefaultPath, LauncherBuildInfo.Edition, configPath: configPath)
                    ?? throw new IOException("The launcher activation receiver is in use.");
                productionReceiver.SetActivationHandler(token => Volatile.Read(ref published) != 0 && !candidate.HasExited
                    ? LauncherGuiInstance.ActivateTrialAsync(LauncherUiPreferences.DefaultPath, LauncherBuildInfo.Edition, name, token)
                    : Task.FromResult(false));
            }, () =>
            {
                if (candidate.HasExited || !update.HasHealth(name, pending, candidate.Id))
                    throw new InvalidDataException("Launcher startup confirmation was invalid.");
            }, () =>
            {
                if (candidate.HasExited) throw new InvalidDataException("Launcher exited before publication.");
                update.ConfirmCandidate(pending, name, candidate.Id);
                untilExit.Token.ThrowIfCancellationRequested();
                try { update.Commit(pending, name); }
                catch (Exception error) when (Expected(error) && update.IsCommitted(name, pending)) { }
            }, untilExit.Token).GetAwaiter().GetResult();
            if (gui && candidate.HasExited)
            {
                update.RejectCommitted(state, pending, name, "candidate-exited");
                if (recoveryAttempt is not null) ReportRecoveryFailure(name, new IOException("candidate-exited"));
                return null;
            }
            Volatile.Write(ref published, 1);
            if (!gui) channel.Dispose();
            transferred = true;
            return new(candidate, gui ? channel : null, productionReceiver);
        }
        catch (Exception error) when (Expected(error))
        {
            var reason = Volatile.Read(ref candidateExited) != 0 ? "candidate-exited" :
                error is OperationCanceledException ? "startup-timeout" : "startup-verification-failed";
            update.Reject(state, pending, reason, name);
            if (recoveryAttempt is not null) ReportRecoveryFailure(name, error);
            return null;
        }
        finally
        {
            if (!transferred)
            {
                channel?.Dispose();
                productionReceiver?.Dispose();
                candidate?.Dispose();
            }
        }
    }

    // The caller holds the startup lock. Verify signed bytes before making a
    // capability rejection durable, so corrupt files cannot set that reason.
    internal static LauncherPayloadBuild? VerifyPendingCandidate(PortableLauncherUpdate update, LauncherConfig config,
        LauncherUpdateState state, LauncherUpdateSlot pending, bool configBoundShortcut, CancellationToken token)
    {
        LauncherPayloadBuild build;
        try
        {
            build = update.VerifyStagedCandidateAsync(config, state, pending, token).GetAwaiter().GetResult();
            if (!configBoundShortcut || WindowsIntegration.ReadConfigBoundShortcutSupport(update.Executable(pending))) return build;
            token.ThrowIfCancellationRequested();
        }
        catch (Exception error) when (Expected(error)) { return null; }
        update.Reject(state, pending, PortableLauncherUpdate.ShortcutIncompatibleReason,
            state.Trial == pending ? state.TrialAttempt : null);
        return null;
    }

    internal static async Task ReadPhaseAsync(Stream pipe, byte expected, CancellationToken token)
    {
        var response = new byte[1];
        if (await pipe.ReadAsync(response, token) != 1 || response[0] != expected)
            throw new InvalidDataException("Launcher startup phase was invalid.");
    }

    private static ValueTask WritePhaseAsync(Stream pipe, byte phase, CancellationToken token) =>
        pipe.WriteAsync(new byte[] { phase }, token);

    internal static async Task CompleteTrialAsync(Stream pipe, Action prepareActivation, Action checkHealth, Action commit, CancellationToken token)
    {
        await ReadPhaseAsync(pipe, 1, token);
        prepareActivation();
        await WritePhaseAsync(pipe, 2, token);
        await ReadPhaseAsync(pipe, 3, token);
        checkHealth();
        await WritePhaseAsync(pipe, 4, token);
        await ReadPhaseAsync(pipe, 5, token);
        token.ThrowIfCancellationRequested();
        commit();
    }

    internal static T? UseKnownSlot<T>(IEnumerable<LauncherUpdateSlot> candidates, Func<LauncherUpdateSlot, CancellationToken, T?> use) where T : class
    {
        foreach (var slot in candidates)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                if (use(slot, timeout.Token) is { } result) return result;
            }
            catch (Exception error) when (Expected(error)) { }
        }
        return null;
    }

    private static async Task<string> ProbeAsync(string executable, LauncherPayloadBuild build, CancellationToken token)
    {
        var (output, result) = await ReadBuildInfoAsync(executable, token);
        using var json = JsonDocument.Parse(output);
        var value = json.RootElement;
        var expected = LauncherBuildInfo.Edition == LauncherEdition.Developer ? build.Developer : build.General;
        if (result != 0 || value.GetProperty("version").GetString() != expected ||
            value.GetProperty("edition").GetString() != LauncherBuildInfo.Edition.ToString() ||
            value.GetProperty("platform").GetString() != LauncherBuildInfo.Platform)
            throw new InvalidDataException("Launcher build-info does not match the signed payload.");
        return output;
    }

    private static async Task<(string Output, int Exit)> ReadBuildInfoAsync(string executable, CancellationToken token)
    {
        using var process = Start(executable, ["--build-info"], "probe", redirectOutput: true);
        var buffer = new char[4097];
        var count = await process.StandardOutput.ReadBlockAsync(buffer, token);
        if (count == buffer.Length) throw new InvalidDataException("Launcher build-info is too large.");
        await process.WaitForExitAsync(token);
        return (new string(buffer, 0, count), process.ExitCode);
    }

    private static async Task<int> ForwardCliAsync(Process process)
    {
        using var stdout = Console.OpenStandardOutput();
        using var stderr = Console.OpenStandardError();
        await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(stdout),
            process.StandardError.BaseStream.CopyToAsync(stderr), process.WaitForExitAsync());
        return process.ExitCode;
    }

    private static Process Start(string executable, string[] args, string mode, string? attempt = null,
        bool redirectOutput = false, bool powershell = false, bool recovery = false)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = redirectOutput,
            RedirectStandardError = redirectOutput
        };
        if (powershell) start.ArgumentList.Add("--powershell");
        start.ArgumentList.Add(SlotArgument);
        start.ArgumentList.Add(mode);
        start.ArgumentList.Add(attempt ?? Guid.NewGuid().ToString("N"));
        if (mode == "active" && _slotInventoryRejected) start.Environment[SlotFallbackEnvironment] = "1";
        else start.Environment.Remove(SlotFallbackEnvironment);
        if (recovery) start.Environment[RecoveryTrialEnvironment] = attempt;
        else start.Environment.Remove(RecoveryTrialEnvironment);
        if (mode != "trial" || recovery) start.Environment.Remove(RestartEnvironment);
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException("The launcher slot could not start.");
    }

    internal static bool IsManagedRoot(string root, string? overrideInstallRoot = null) =>
        SafePath.IsInside(ManagedLauncherPathLayout.SystemInstallRoot(), root, SafePath.FileSystemComparison) ||
        ((overrideInstallRoot ?? ManagedLauncherPathLayout.OverrideInstallRoot()) is { } customRoot &&
            SafePath.IsInside(customRoot, root, SafePath.FileSystemComparison));

    private static int PeerPid(NamedPipeServerStream pipe)
    {
        var handle = pipe.SafePipeHandle;
        if (OperatingSystem.IsWindows())
            return GetNamedPipeClientProcessId(handle, out var pid) ? pid : -1;
        uint size = 3 * sizeof(int);
        return GetPeerCredentials(handle, 1, 17, out var credentials, ref size) == 0 && size == 3 * sizeof(int)
            ? credentials.Pid : -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PeerCredentials { public int Pid; public uint User; public uint Group; }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int processId);

    [DllImport("libc", EntryPoint = "getsockopt")]
    private static extern int GetPeerCredentials(SafePipeHandle socket, int level, int option, out PeerCredentials value, ref uint size);

    internal static bool Expected(Exception error) => error is IOException or InvalidDataException or FormatException or UnauthorizedAccessException or
        ArgumentException or InvalidOperationException or OperationCanceledException or TimeoutException or HttpRequestException or
        CryptographicException or JsonException or System.ComponentModel.Win32Exception or KeyNotFoundException;
}
