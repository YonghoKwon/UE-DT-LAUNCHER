using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace UeDtLauncher.Gui;

// GUI activation is local to the user, desktop session and launcher edition.
// The pipe accepts a connection as an activation request and returns a visibility acknowledgement.
internal sealed class LauncherGuiInstance : IDisposable
{
    private readonly SingleInstanceLock _lease;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<Func<CancellationToken, Task<bool>>> _activation =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _listener;

    private LauncherGuiInstance(string pipeName, SingleInstanceLock lease, string? configPath)
    {
        _lease = lease;
        // Publish a receiver before Avalonia starts loading fonts, assets and the window.
        var server = CreateReceiver(pipeName);
        if (configPath is null)
        {
            _listener = ListenAsync(pipeName, server, _stop.Token);
            return;
        }
        var configPipe = ConfigPipe(pipeName, configPath);
        NamedPipeServerStream configReceiver;
        try { configReceiver = CreateReceiver(configPipe); }
        catch { server.Dispose(); _stop.Dispose(); throw; }
        _listener = Task.WhenAll(ListenAsync(pipeName, server, _stop.Token),
            ListenAsync(configPipe, configReceiver, _stop.Token));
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
        if (!SingleInstanceLock.TryAcquire(lockPath, out var lease, distinguishWindowsContention: OperatingSystem.IsWindows()))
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
        var activationPipe = explicitConfig ? ConfigPipe(pipe, configPath!) : pipe;
        using var timeout = new CancellationTokenSource(wait ?? TimeSpan.FromSeconds(activateOnly ? 2 : 30));
        var token = timeout.Token;
        var acknowledgement = new byte[1];
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!activateOnly && SingleInstanceLock.TryAcquire(lockPath, out var lease,
                        distinguishWindowsContention: OperatingSystem.IsWindows()))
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

    private static NamedPipeServerStream CreateReceiver(string name) => new(name, PipeDirection.InOut, 1,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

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
        _stop.Cancel();
        try { _listener.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        finally
        {
            _stop.Dispose();
            _lease.Dispose();
        }
    }
}

internal sealed class LauncherConfigActivationException : Exception;
