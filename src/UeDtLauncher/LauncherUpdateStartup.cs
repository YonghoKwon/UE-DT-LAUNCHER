using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

internal static class LauncherUpdateStartup
{
    private const string SlotArgument = "--launcher-slot-session";
    private const string Administrator = "런처 업데이트는 관리자가 진행합니다.";
    private static string? _root;
    private static PortableLauncherUpdate? _update;
    private static LauncherConfig? _config;
    private static bool _managed;
    private static NamedPipeClientStream? _trial;
    private static string? _attempt;
    private static LauncherUpdateSlot? _trialSlot;
    private static SingleInstanceLock? _session;
    private static readonly CancellationTokenSource StagingLifetime = new();
    private static Task? _staging;

    internal static string BaseDirectory => _root ?? AppContext.BaseDirectory;

    internal static string? Notice()
    {
        if (_managed) return Administrator;
        try { return _update?.Notice; }
        catch (Exception error) when (Expected(error)) { return null; }
    }

    internal static bool IsTrial => _trial is not null;
    internal static event Action? StatusChanged;

    internal static bool WantsGui(string[] args) =>
        Program.StartsGui(args.Length >= 3 && args[0] == SlotArgument ? args[3..] : args);

    internal static bool TryEnter(ref string[] args, out int exit)
    {
        exit = 0;
        var executable = Environment.ProcessPath;
        if (executable is null || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
            !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux())) return false;
        var directory = Path.GetDirectoryName(executable)!;
        var dispatch = args.Length >= 3 && args[0] == SlotArgument;
        string? pipe = null;
        if (dispatch)
        {
            var parent = Directory.GetParent(directory);
            if (parent?.Name != PortableLauncherUpdate.VersionsDirectory ||
                parent.Parent is null || args[1] is not ("active" or "trial" or "probe") ||
                !Guid.TryParseExact(args[2], "N", out _))
            {
                exit = 2;
                return true;
            }
            _root = parent.Parent.FullName;
            if (args[1] == "trial") pipe = args[2];
            args = args[3..];
        }
        else _root = directory;

        var gui = Program.StartsGui(args);
        var buildInfo = args.SequenceEqual(["--build-info"]);
        var cli = OperatingSystem.IsLinux() && !gui && Program.StartsClientRun(args);
        var applicable = OperatingSystem.IsWindows() && gui || cli || buildInfo;
        if (!applicable) return false;

        try
        {
            var update = new PortableLauncherUpdate(_root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
            if (!string.Equals(Path.GetFileName(executable), update.ExecutableName, StringComparison.Ordinal)) return false;
            if (dispatch && buildInfo) return false;
            var configPath = gui || buildInfo && OperatingSystem.IsWindows()
                ? LauncherStartupOptions.Discover(Program.GuiArgs(args), baseDirectory: _root).ConfigPath
                : Program.ClientConfigPath(args);
            _managed = IsManagedRoot(_root);
            if (!File.Exists(configPath))
            {
                if (pipe is not null) throw new InvalidDataException("Launcher trial configuration is unavailable.");
                return false;
            }
            // Managed GUI display configurations can contain only the selected project.
            var config = JsonFiles.ReadAsync<LauncherConfig>(configPath).GetAwaiter().GetResult();
            _managed |= config.IsManagedDeployment;
            if (_managed)
            {
                if (pipe is not null) throw new InvalidDataException("Launcher trial cannot use a managed configuration.");
                if (cli) Console.Error.WriteLine(Administrator);
                return false;
            }
            if (config.Security is null || config.Security.TrustedSigningKeys is null ||
                config.Security.TrustedSigningKeys.Any(key => key is null) || config.Performance is null)
                throw new InvalidDataException("Launcher update configuration is incomplete.");
            LauncherPaths.ResolveInPlace(config, configPath);
            LauncherConfigValidator.Validate(config);
            if (!PortableLauncherUpdate.Eligible(config))
            {
                if (pipe is not null) throw new InvalidDataException("Launcher trial configuration is ineligible.");
                return false;
            }
            update.CheckProtectedPaths(config, configPath);
            _update = update;
            _config = config;

            if (pipe is not null)
            {
                _trialSlot = update.ReadState().Trial;
                if (_trialSlot is null || !SafePath.FileSystemComparer.Equals(executable, update.Executable(_trialSlot)))
                    throw new InvalidDataException("Launcher process does not match the staged trial.");
                _attempt = pipe;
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
                if (VerifiedActive(update, config, update.ReadState()) is not { } active) return false;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var (output, result) = ReadBuildInfoAsync(update.Executable(active), timeout.Token).GetAwaiter().GetResult();
                Console.Write(output);
                exit = result;
                return true;
            }

            if (dispatch)
            {
                if (gui) HoldSession(update);
                return false;
            }
            var initial = update.ReadState();
            if (initial.Active is null && initial.Pending is null && initial.Trial is null)
            {
                if (gui && !HoldSession(update))
                {
                    LauncherGuiInstance.ActivateExisting(LauncherUiPreferences.DefaultPath, LauncherBuildInfo.Edition);
                    return true;
                }
                if (cli && update.Notice is { } notice) Console.Error.WriteLine(notice);
                return false;
            }
            if (gui && !HoldSession(update))
            {
                LauncherGuiInstance.ActivateExisting(LauncherUiPreferences.DefaultPath, LauncherBuildInfo.Edition);
                return true;
            }
            if (update.TryLock(out var lease))
            {
                using (lease)
                {
                    var state = update.ReadState();
                    if (state.Trial is { } abandoned) state = update.Reject(state, abandoned, "interrupted-trial");
                    if (state.Pending is { } pending)
                    {
                        if (TryCandidate(update, config, state, pending, args, gui, out exit)) return true;
                        state = update.ReadState();
                    }
                    initial = state;
                }
            }
            if (cli && update.Notice is { } status) Console.Error.WriteLine(status);
            if (VerifiedActive(update, config, initial) is not { } fallback) return false;
            ReleaseSession();
            using var normal = Start(update.Executable(fallback), args, "active");
            if (!gui)
            {
                normal.WaitForExit();
                exit = normal.ExitCode;
            }
            return true;
        }
        catch (Exception error) when (Expected(error))
        {
            if (!dispatch) return false;
            exit = 1;
            return true;
        }
    }

    internal static void ReleaseSession()
    {
        _session?.Dispose();
        _session = null;
    }

    internal static async Task<bool> ConfirmTrialAsync()
    {
        using var pipe = _trial;
        _trial = null;
        if (pipe is null) return true;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            _update!.WriteHealth(_attempt!, _trialSlot!);
            await pipe.WriteAsync(new byte[] { 1 }, timeout.Token);
            var response = new byte[1];
            var accepted = await pipe.ReadAsync(response, timeout.Token) == 1 && response[0] == 1;
            return accepted && (!OperatingSystem.IsWindows() || _update is not null && HoldSession(_update));
        }
        catch (Exception error) when (Expected(error)) { return false; }
    }

    internal static void BeginStaging()
    {
        if (_config is not null && _update is not null && _staging?.IsCompleted != false)
            _staging = Task.Run(() => StageAsync(StagingLifetime.Token));
    }

    internal static void EndStaging()
    {
        StagingLifetime.Cancel();
    }

    internal static async Task StageAsync(CancellationToken cancellationToken)
    {
        if (_config is null || _update is null) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            await _update.StageAsync(_config, LauncherBuildInfo.Version, timeout.Token).ConfigureAwait(false);
            StatusChanged?.Invoke();
        }
        catch (Exception error) when (Expected(error)) { }
    }

    private static bool HoldSession(PortableLauncherUpdate update) =>
        _session is not null || update.TrySession(out _session);

    private static bool TryCandidate(PortableLauncherUpdate update, LauncherConfig config, LauncherUpdateState state,
        LauncherUpdateSlot pending, string[] args, bool gui, out int exit)
    {
        exit = 0;
        var candidateExited = 0;
        try
        {
            using var authorize = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (!update.AuthorizeAsync(config, pending, authorize.Token).GetAwaiter().GetResult())
            {
                update.Save(state with { Pending = null });
                return false;
            }
        }
        catch (Exception error) when (Expected(error)) { return false; }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var build = update.VerifySlotAsync(config, pending, timeout.Token).GetAwaiter().GetResult();
            var executable = update.Executable(pending);
            update.Save(state with { Trial = pending });
            ProbeAsync(executable, build, timeout.Token).GetAwaiter().GetResult();
            var name = Guid.NewGuid().ToString("N");
            using var pipe = new NamedPipeServerStream("ue-dt-launcher-update-" + name, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var candidate = Start(executable, args, "trial", name);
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
            pipe.WaitForConnectionAsync(untilExit.Token).GetAwaiter().GetResult();
            var response = new byte[1];
            if (pipe.ReadAsync(response, untilExit.Token).AsTask().GetAwaiter().GetResult() != 1 ||
                response[0] != 1 || candidate.HasExited || PeerPid(pipe) != candidate.Id ||
                !update.HasHealth(name, pending, candidate.Id))
                throw new InvalidDataException("Launcher startup confirmation was invalid.");
            update.Save(state with { Active = pending, Previous = state.Active, Pending = null, Trial = null });
            ReleaseSession();
            try { pipe.WriteAsync(new byte[] { 1 }, timeout.Token).AsTask().GetAwaiter().GetResult(); }
            catch (Exception error) when (Expected(error))
            {
                update.Reject(state, pending, "startup-acknowledgement-failed");
                return false;
            }
            if (!gui)
            {
                candidate.WaitForExit();
                exit = candidate.ExitCode;
            }
            return true;
        }
        catch (Exception error) when (Expected(error))
        {
            var reason = Volatile.Read(ref candidateExited) != 0 ? "candidate-exited" :
                error is OperationCanceledException ? "startup-timeout" : "startup-verification-failed";
            update.Reject(state, pending, reason);
            return false;
        }
    }

    private static LauncherUpdateSlot? VerifiedActive(PortableLauncherUpdate update, LauncherConfig config, LauncherUpdateState state)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        foreach (var slot in new[] { state.Active, state.Previous }.OfType<LauncherUpdateSlot>())
        {
            try
            {
                update.VerifySlotAsync(config, slot, timeout.Token).GetAwaiter().GetResult();
                return slot;
            }
            catch (Exception error) when (Expected(error)) { }
        }
        return null;
    }

    private static async Task ProbeAsync(string executable, LauncherPayloadBuild build, CancellationToken token)
    {
        var (output, result) = await ReadBuildInfoAsync(executable, token);
        using var json = JsonDocument.Parse(output);
        var value = json.RootElement;
        var expected = LauncherBuildInfo.Edition == LauncherEdition.Developer ? build.Developer : build.General;
        if (result != 0 || value.GetProperty("version").GetString() != expected ||
            value.GetProperty("edition").GetString() != LauncherBuildInfo.Edition.ToString() ||
            value.GetProperty("platform").GetString() != LauncherBuildInfo.Platform)
            throw new InvalidDataException("Launcher build-info does not match the signed payload.");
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

    private static Process Start(string executable, string[] args, string mode, string? attempt = null, bool redirectOutput = false)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = redirectOutput
        };
        start.ArgumentList.Add(SlotArgument);
        start.ArgumentList.Add(mode);
        start.ArgumentList.Add(attempt ?? Guid.NewGuid().ToString("N"));
        foreach (var arg in args) start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException("The launcher slot could not start.");
    }

    private static bool IsManagedRoot(string root)
    {
        var managed = Path.TrimEndingDirectorySeparator(ManagedLauncherPathLayout.Current().InstallRoot);
        return SafePath.FileSystemComparer.Equals(Path.TrimEndingDirectorySeparator(root), managed);
    }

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

    private static bool Expected(Exception error) => error is IOException or UnauthorizedAccessException or
        ArgumentException or InvalidOperationException or OperationCanceledException or HttpRequestException or
        CryptographicException or JsonException or System.ComponentModel.Win32Exception or KeyNotFoundException;
}
