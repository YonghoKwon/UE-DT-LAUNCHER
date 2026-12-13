using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace UeDtLauncher.Gui;

// GUI activation is local to the user, desktop session and launcher edition.
// The pipe accepts a connection as an activation request and returns a visibility acknowledgement.
internal sealed class LauncherGuiInstance : IDisposable
{
    private readonly SingleInstanceLock _lease;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<Func<CancellationToken, Task<bool>>> _activation =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<Action> _uninstallClose = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _listener;
    private readonly object _configGate = new();
    private ConfigListener? _configListener;
    private Task _retiredConfigListeners = Task.CompletedTask;

    private sealed record ConfigListener(string Name, CancellationTokenSource Stop, Task Listen)
    {
        internal async Task RetireAsync()
        {
            Stop.Cancel();
            try { await Listen.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            finally { Stop.Dispose(); }
        }
    }

    private LauncherGuiInstance(string pipeName, SingleInstanceLock lease, string? configPath)
    {
        _lease = lease;
        _pipeName = pipeName;
        // Publish a receiver before Avalonia starts loading fonts, assets and the window.
        var server = CreateReceiver(pipeName);
        try { if (configPath is not null) BindConfigPath(configPath); }
        catch { server.Dispose(); _stop.Dispose(); throw; }
        _listener = ListenAsync(pipeName, server, _stop.Token);
    }

    internal static LauncherGuiInstance? AcquireOrActivate(string preferencesPath, LauncherEdition edition,
        string? configPath = null, bool explicitConfig = false) =>
        AcquireOrActivateAsync(preferencesPath, edition, activateOnly: false, configPath, explicitConfig).GetAwaiter().GetResult().Instance;

    internal static bool ActivateExisting(string preferencesPath, LauncherEdition edition, string? configPath = null,
        TimeSpan? wait = null) =>
        AcquireOrActivateAsync(preferencesPath, edition, activateOnly: true, configPath, configPath is not null, wait)
            .GetAwaiter().GetResult().Activated;

    internal static LauncherGuiInstance? TryReserve(string preferencesPath, LauncherEdition edition, string? attempt = null,
        string? configPath = null)
    {
        var (pipe, lockPath) = Endpoint(preferencesPath, edition, attempt);
        if (!SingleInstanceLock.TryAcquire(lockPath, out var lease, distinguishContention: OperatingSystem.IsWindows()))
            return null;
        try { return new(pipe, lease!, configPath); }
        catch { lease!.Dispose(); throw; }
    }

    internal static (string Pipe, string LockPath) Endpoint(string preferencesPath, LauncherEdition edition, string? attempt = null)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(preferencesPath))!;
        using var process = Process.GetCurrentProcess();
        var session = OperatingSystem.IsWindows()
            ? process.SessionId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : Environment.GetEnvironmentVariable("XDG_SESSION_ID") ??
                Environment.GetEnvironmentVariable("DISPLAY") ?? Environment.GetEnvironmentVariable("WAYLAND_DISPLAY");
        var scope = OperatingSystem.IsWindows() ? directory.ToUpperInvariant() : directory;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{scope}\n{edition}\n{session}")));
        if (attempt is not null && !Guid.TryParseExact(attempt, "N", out _))
            throw new ArgumentException("Invalid launcher trial attempt.", nameof(attempt));
        var pipe = "ue-dt-gui-" + hash[..32] + (attempt is null ? "" : "-" + attempt);
        return (pipe, Path.Combine(directory, pipe + ".lock"));
    }

    internal static async Task<bool> ActivateTrialAsync(string preferencesPath, LauncherEdition edition, string attempt,
        CancellationToken token)
    {
        var (pipe, _) = Endpoint(preferencesPath, edition, attempt);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        try
        {
            await client.ConnectAsync(timeout.Token).ConfigureAwait(false);
            var acknowledgement = new byte[1];
            return await client.ReadAsync(acknowledgement, timeout.Token).ConfigureAwait(false) == 1 && acknowledgement[0] == 1;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException)
        { return false; }
    }

    private static async Task<(LauncherGuiInstance? Instance, bool Activated)> AcquireOrActivateAsync(
        string preferencesPath, LauncherEdition edition, bool activateOnly, string? configPath, bool explicitConfig,
        TimeSpan? wait = null)
    {
        var (pipe, lockPath) = Endpoint(preferencesPath, edition);
        var activationPipe = explicitConfig ? ConfigPipe(pipe, Path.GetFullPath(configPath!)) : pipe;
        using var timeout = new CancellationTokenSource(wait ?? TimeSpan.FromSeconds(activateOnly ? 2 : 30));
        var token = timeout.Token;
        var acknowledgement = new byte[1];
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!activateOnly && SingleInstanceLock.TryAcquire(lockPath, out var lease,
                        distinguishContention: OperatingSystem.IsWindows()))
                {
                    try { return (new(pipe, lease!, configPath), false); }
                    catch { lease!.Dispose(); throw; }
                }
                using var client = new NamedPipeClientStream(".", activationPipe, PipeDirection.InOut,
                    PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
                try
                {
                    await client.ConnectAsync(250, token).ConfigureAwait(false);
                    if (await client.ReadAsync(acknowledgement, token).ConfigureAwait(false) == 1 &&
                        acknowledgement[0] == 1) return (null, true);
                }
                catch (Exception error) when (error is TimeoutException or IOException) { }
                // A closing owner may have dropped the pipe before releasing the lease.
                await Task.Delay(50, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        if (activateOnly) return (null, false);
        if (explicitConfig) throw new LauncherConfigActivationException();
        throw new IOException("기존 런처 창을 열 수 없습니다.");
    }

    private static string ConfigPipe(string pipe, string path) =>
        pipe + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())))[..32];

    internal void SetActivationHandler(Func<CancellationToken, Task<bool>> activate) => _activation.SetResult(activate);

    internal void SetUninstallCloseHandler(Action close) => _uninstallClose.SetResult(close);

    internal static string UninstallEndpoint(string preferences, LauncherEdition edition, string configuration, string? attempt = null) =>
        ConfigPipe(Endpoint(preferences, edition, attempt).Pipe, configuration) + "-remove";

    [SupportedOSPlatform("windows")]
    internal static bool RequestUninstallClose(string configuration, string bootstrap, CancellationToken token)
    {
        var preferences = LauncherUiPreferences.DefaultPath;
        var edition = LauncherBuildInfo.Edition;
        var update = new PortableLauncherUpdate(Path.GetDirectoryName(bootstrap)!, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
        var state = update.ReadState();
        // The original bootstrap may predate the removal protocol. An accepted
        // trial still owns its attempt receiver for the lifetime of its window.
        if (state.AcceptedAttempt is { } attempt &&
            TryRequestClose(UninstallEndpoint(preferences, edition, configuration, attempt), bootstrap, token))
            return true;
        return TryRequestClose(UninstallEndpoint(preferences, edition, configuration), bootstrap, token);
    }

    [SupportedOSPlatform("windows")]
    private static bool TryRequestClose(string endpoint, string bootstrap, CancellationToken token)
    {
        using var client = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        try { client.Connect(250); }
        catch (TimeoutException) { return false; }
        if (!GetNamedPipeServerProcessId(client.SafePipeHandle, out var server))
            throw new IOException("등록 런처를 확인할 수 없습니다. 런처를 종료한 뒤 다시 시도하세요.");
        using var process = Process.GetProcessById((int)server);
        var executable = process.MainModule?.FileName;
        if (executable is null ||
            !SafePath.FileSystemComparer.Equals(bootstrap, LauncherSlotPaths.BootstrapExecutable(executable)))
            throw new IOException("다른 설치의 런처가 같은 설정을 사용합니다. 해당 런처를 종료한 뒤 다시 시도하세요.");
        client.WriteByte(1);
        client.Flush();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try { process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new IOException("등록 런처가 종료되지 않았습니다. 트레이에서 완전 종료한 뒤 다시 시도하세요."); }
        return true;
    }

    internal void BindConfigPath(string configPath)
    {
        var name = ConfigPipe(_pipeName, Path.GetFullPath(configPath));
        lock (_configGate)
        {
            _stop.Token.ThrowIfCancellationRequested();
            if (_configListener?.Name == name) return;
            var receiver = CreateReceiver(name);
            var stop = new CancellationTokenSource();
            var previous = _configListener;
            var listener = ListenAsync(name, receiver, stop.Token);
            if (OperatingSystem.IsWindows())
                listener = Task.WhenAll(listener, ListenForUninstallAsync(name + "-remove", stop.Token));
            _configListener = new(name, stop, listener);
            if (previous is not null)
                _retiredConfigListeners = Task.WhenAll(_retiredConfigListeners, previous.RetireAsync());
        }
    }

    private static NamedPipeServerStream CreateReceiver(string name) => new(name, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task ListenForUninstallAsync(string name, CancellationToken token)
    {
        var input = new byte[1];
        while (true)
        {
            using var receiver = CreateReceiver(name);
            await receiver.WaitForConnectionAsync(token).ConfigureAwait(false);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                if (await receiver.ReadAsync(input, deadline.Token).ConfigureAwait(false) == 1 && input[0] == 1)
                    (await _uninstallClose.Task.WaitAsync(deadline.Token).ConfigureAwait(false))();
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch (IOException) { }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint process);

    private async Task ListenAsync(string pipeName, NamedPipeServerStream receiver, CancellationToken token)
    {
        var displayed = new byte[] { 1 };
        var receipt = new byte[1];
        while (true)
        {
            using (receiver)
            {
                try
                {
                    await receiver.WaitForConnectionAsync(token).ConfigureAwait(false);
                    var activate = await _activation.Task.WaitAsync(token).ConfigureAwait(false);
                    if (await activate(token).ConfigureAwait(false) && !token.IsCancellationRequested)
                    {
                        await receiver.WriteAsync(displayed, token).ConfigureAwait(false);
                        // Do not tear down a Windows pipe before the contender can read the response.
                        // The contender closes it immediately after consuming the acknowledgement.
                        using var drain = CancellationTokenSource.CreateLinkedTokenSource(token);
                        drain.CancelAfter(TimeSpan.FromSeconds(2));
                        try { await receiver.ReadAsync(receipt, drain.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                    }
                }
                catch (IOException) { /* The contender exited before receiving its acknowledgement. */ }
            }
            token.ThrowIfCancellationRequested();
            receiver = CreateReceiver(pipeName);
        }
    }

    public void Dispose()
    {
        Task retired;
        lock (_configGate)
        {
            _stop.Cancel();
            retired = _configListener is { } current
                ? Task.WhenAll(_retiredConfigListeners, current.RetireAsync()) : _retiredConfigListeners;
        }
        try { Task.WhenAll(_listener, retired).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        finally
        {
            _stop.Dispose();
            _lease.Dispose();
        }
    }
}

internal sealed class LauncherConfigActivationException : Exception;
