using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace UeDtLauncher;

public sealed record RuntimeHostSession(LauncherConfig Config, RuntimeLaunchTicket Ticket, string? AgentEndpoint,
    ReleaseSelection? Selection = null, int? GraceSeconds = null);

internal sealed record RuntimeLaunchWarning(string AttemptId, string? LogPath)
{
    internal const string Title = "시작됨(확인 지연)";
    internal const string Message = "실행 확인이 늦어 시작 유예 동안의 생존 여부를 확인하지 못했습니다.";
}

internal sealed record RuntimeLaunchResult(Process Supervisor, RuntimeLaunchWarning? Warning = null);

public static class RuntimeLauncher
{
    internal static readonly AsyncLocal<Action<string>?> Boundary=new(); // Tests only; no product option activates it.
    private static readonly object WindowsHostStartGate = new();
    public static string HostExecutable()
    {
        var current = Environment.ProcessPath ?? throw new InvalidOperationException("Published launcher path is unavailable.");
        var hostName = OperatingSystem.IsWindows() ? "UeDtLauncher.exe" : "UeDtLauncher";
        var developerName = OperatingSystem.IsWindows() ? "UeDtLauncher.Developer.exe" : "UeDtLauncher.Developer";
        var host = Path.GetFileName(current) == developerName ? current : Path.Combine(Path.GetDirectoryName(current)!, hostName);
        if (!File.Exists(host)) throw new InvalidOperationException("A published launcher/runtime-host is required alongside the Agent.");
        return host;
    }

    internal static string ShortcutExecutable()
    {
        var host = HostExecutable();
        var entry = LauncherSlotPaths.BootstrapExecutable(host);
        return File.Exists(entry) ? entry : host;
    }

    public static async Task<Process> LaunchAsync(LauncherConfig config, CancellationToken cancellationToken = default) =>
        (await LaunchWithObservationAsync(config, cancellationToken)).Supervisor;

    internal static async Task<RuntimeLaunchResult> LaunchWithObservationAsync(LauncherConfig config, CancellationToken cancellationToken,
        DirectManifestLaunchIdentity? expectedDirectManifest = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RuntimeLaunchTicket ticket;
        if (config.IsManagedDeployment)
        {
            if (expectedDirectManifest is not null) throw new InvalidDataException("Direct manifest launch mode changed.");
            // Once sent, retain the ticket acknowledgement so cancellation can abort that exact unstarted attempt.
            var response = await new ManagedAgentClient().SendRuntimeAsync("launch-begin", config, cancellationToken: CancellationToken.None);
            if (!response.Success || response.RuntimeTicket is null) throw new RuntimeBlockedException(response.Runtime ?? new(RuntimeState.Unknown, response.Status, response.Message));
            ticket = response.RuntimeTicket;
            PinManagedSelection(config, response);
            response.ClientPresentation?.Validate(config.SelectedRelease,ticket.InstallationId);
            config.ManagedPresentation=response.ClientPresentation;
            var installedHost = Path.Combine(ManagedLauncherPathLayout.Current().InstallRoot, OperatingSystem.IsWindows() ? "UeDtLauncher.exe" : "UeDtLauncher");
            if (!SafePath.FileSystemComparer.Equals(ticket.HostExecutable, Path.GetFullPath(installedHost))) throw new InvalidDataException("Runtime host must use the installed launcher beside the Agent.");
        }
        else
        {
            await LaunchPolicy.VerifyOnlineAsync(config, cancellationToken, expectedDirectManifest);
            Boundary.Value?.Invoke("authorized");cancellationToken.ThrowIfCancellationRequested();
            ticket = RuntimeStore.Begin(config, RuntimeIdentities.Current(), HostExecutable());
        }
        try
        {
            var sessionConfig=config.IsManagedDeployment?ManagedClientContext.Create(config):config;
            sessionConfig.SelectedRelease=config.SelectedRelease;
            var process = await StartHostAsync(new RuntimeHostSession(sessionConfig, ticket,
                config.IsManagedDeployment ? ManagedAgentProtocol.ResolveEndpoint() : null, config.SelectedRelease,
                Math.Clamp(config.LaunchGraceSeconds, 1, 15)), cancellationToken);
            if(config.IsManagedDeployment)
            {
                if(config.ManagedPresentation is not { } presentation)config.ManagedIntegrationWarning="바로가기와 설치 폴더 정보를 확인하려면 업데이트 서비스를 갱신해 주세요.";
                else
                {
                    try{WindowsIntegration.ApplyManaged(presentation,ticket.HostExecutable);}
                    catch(Exception e)when(e is IOException or UnauthorizedAccessException or ArgumentException or System.Runtime.InteropServices.COMException or InvalidDataException)
                    {config.ManagedIntegrationWarning="프로그램은 실행됐습니다. 바로가기 생성 상태를 관리자에게 문의해 주세요.";}
                }
            }
            return process;
        }
        catch(OperationCanceledException)
        {
            if(config.IsManagedDeployment)(await new ManagedAgentClient().SendRuntimeAsync("launch-abort",config,ticket,cancellationToken:CancellationToken.None)).ThrowIfFailed();
            else RuntimeStore.AbortBeforeStart(config,ticket,RuntimeIdentities.Current());
            throw;
        }
    }

    internal static void PinManagedSelection(LauncherConfig config, ManagedAgentResponse response)
    {
        if (response.SelectedRelease is not { } selection)
        {
            if (config.SelectedRelease is not null || !string.IsNullOrWhiteSpace(config.DistributionServerUrl))
                throw new InvalidDataException("Runtime release selection is missing.");
            return; // Legacy direct-manifest mode.
        }
        selection.Validate();
        if (config.SelectedRelease is not null && config.SelectedRelease != selection) throw new InvalidDataException("Runtime release selection mismatch.");
        if (config.ProjectId != selection.ProjectId || config.Environment != selection.Environment ||
            config.Channel != selection.Channel || config.TargetPlatform != selection.Platform) throw new InvalidDataException("Runtime release track mismatch.");
        if(config.IsManagedDeployment)ManagedClientContext.Bind(config,selection);
        else VersionedReleasePaths.Bind(config, selection);
        config.VersionPolicy = "exact"; config.RequestedVersion = selection.Version;
    }

    internal static async Task<Process> LaunchServiceAsync(LauncherConfig config, CancellationToken cancellationToken)
    {
        await LaunchPolicy.VerifyOnlineAsync(config, cancellationToken);
        Boundary.Value?.Invoke("authorized");cancellationToken.ThrowIfCancellationRequested();
        RuntimeServiceState.RequireLaunch(config, true);
        var ticket = RuntimeStore.BeginUnderServiceLock(config, RuntimeIdentities.Current(), HostExecutable());
        try{return (await StartHostAsync(new(config, ticket, null, config.SelectedRelease, 0), cancellationToken)).Supervisor;}
        catch(OperationCanceledException){RuntimeStore.AbortBeforeStart(config,ticket,RuntimeIdentities.Current());throw;}
    }

    private static async Task<RuntimeLaunchResult> StartHostAsync(RuntimeHostSession input, CancellationToken cancellationToken)
    {
        var ticket = input.Ticket;
        Boundary.Value?.Invoke("ticket-created");
        var info = new ProcessStartInfo(ticket.HostExecutable) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        info.ArgumentList.Add("runtime-host");
        SanitizeEnvironment(info);
        Boundary.Value?.Invoke("before-host-start");cancellationToken.ThrowIfCancellationRequested();
        var process = StartHostProcess(info) ?? throw new InvalidOperationException("Runtime host did not start; launch state requires inspection.");
        try
        {
            // Ticket goes through a private inherited pipe, never the command line or logs.
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(input, JsonFiles.Options).Replace("\r", "").Replace("\n", ""));
            process.StandardInput.Close();
            // Cancellation cannot undo a committed spawn. The host continues supervising after this reader exits.
            var line = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30 + (input.GraceSeconds ?? 0)));
            while (line is not null)
            {
                using var document = JsonDocument.Parse(line);
                var response = document.RootElement;
                if (response.TryGetProperty("code", out var code) && code.GetString() == "runtime-data-unavailable")
                    throw new RuntimeDataException();
                var log = response.TryGetProperty("logPath", out var path) ? path.GetString() : null;
                switch (response.GetProperty("state").GetString())
                {
                    case "observed":
                        return new(process);
                    case "started":
                        // Older installed hosts acknowledge the spawn before observing the family.
                        var completion = process.StandardOutput.ReadLineAsync();
                        try { line = await completion.WaitAsync(TimeSpan.FromSeconds(input.GraceSeconds ?? 0)); }
                        catch (TimeoutException) when (!process.HasExited) { return new(process); }
                        continue;
                    case "spawn-failed":
                        throw new RuntimeLaunchFailedException("spawn", ticket.AttemptId, null, null, log,
                            response.GetProperty("nativeError").GetInt32());
                    case "completed":
                        var result = response.GetProperty("result").Deserialize<RuntimeFamilyResult>()!;
                        return new(process, ValidateCompletedLaunch(result, ticket.AttemptId, log));
                }
                break;
            }
            throw new InvalidOperationException("프로그램 실행 상태를 확인하지 못했습니다. 관리자에게 문의해 주세요.");
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    internal static RuntimeLaunchWarning? ValidateCompletedLaunch(RuntimeFamilyResult result, string attempt, string? log)
    {
        if (result.GraceSurvived) return null;
        if (result.ExitObservationLate) return new(attempt, log);
        throw new RuntimeLaunchFailedException("exited", attempt, result.RootExitCode, result.RootSignal, log);
    }

    private static Process? StartHostProcess(ProcessStartInfo info)
    {
        if (!OperatingSystem.IsWindows()) return Process.Start(info);
        const uint inherit = 1;
        lock (WindowsHostStartGate)
        {
            // The long-lived host receives its own protocol pipes. Inheriting the
            // caller's redirected handles as additional handles delays EOF for the caller.
            var changed = new List<IntPtr>(3);
            try
            {
                foreach (var handle in new[] { -10, -11, -12 }.Select(CliErrors.RedirectedStandardHandle).Distinct())
                {
                    if (handle == IntPtr.Zero) continue;
                    if (!GetHandleInformation(handle, out var flags))
                        throw new Win32Exception(Marshal.GetLastPInvokeError());
                    if ((flags & inherit) == 0) continue;
                    if (!SetHandleInformation(handle, inherit, 0))
                        throw new Win32Exception(Marshal.GetLastPInvokeError());
                    changed.Add(handle);
                }
                return Process.Start(info);
            }
            finally
            {
                foreach (var handle in changed) _ = SetHandleInformation(handle, inherit, inherit);
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetHandleInformation(IntPtr handle, out uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

    internal static void SanitizeEnvironment(ProcessStartInfo info)
    {
        foreach (var name in info.Environment.Keys.ToArray())
        {
            if (name.StartsWith("CORECLR_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("COR_", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("COMPlus_", StringComparison.OrdinalIgnoreCase) || name is "DOTNET_STARTUP_HOOKS" or "DOTNET_ADDITIONAL_DEPS" or "DOTNET_SHARED_STORE" or "LD_PRELOAD" or "LD_LIBRARY_PATH")
                info.Environment.Remove(name);
        }
        info.Environment["DOTNET_EnableDiagnostics"] = "0";
    }
}
