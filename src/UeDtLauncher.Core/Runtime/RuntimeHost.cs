using System.Text.Json;

namespace UeDtLauncher;

public static class RuntimeHost
{
    public static async Task<int> RunSessionAsync()
    {
        try
        {
            var line = await Console.In.ReadLineAsync();
            if (line is null || line.Length > 128 * 1024) throw new InvalidDataException("Invalid runtime input.");
            var session = JsonSerializer.Deserialize<RuntimeHostSession>(line, JsonFiles.Options) ?? throw new InvalidDataException("Missing runtime session.");
            session.Config.SelectedRelease = session.Selection;
            if (session.AgentEndpoint is null && session.Selection is { } selected)
            {
                var simple = VersionedReleasePaths.SimpleLayoutFor(session.Config, selected);
                if (simple is not null && !SafePath.FileSystemComparer.Equals(session.Config.InstallDir, simple.Root))
                    throw new InvalidDataException("Runtime simple folder does not match the launch request.");
                if (PortableInstallLocations.NewInstallOverride(session.Config) is { } saved &&
                    !SafePath.FileSystemComparer.Equals(session.Config.InstallDir, saved.InstallDirectory))
                    throw new InvalidDataException("Runtime saved installation folder does not match the launch request.");
                session.Config.SimpleLayout = simple;
            }
            NativeProcessFamily.PrepareHost();
            var identity = RuntimeIdentities.Current();
            RuntimeHostRequest launch;
            async Task<ManagedAgentResponse> Send(string command, RuntimePayloadStart? payloadStart = null)
            {
                // Restart/busy is retried without abandoning supervision or killing payloads.
                while (true)
                {
                    try
                    {
                        var result = await new ManagedAgentClient(session.AgentEndpoint).SendRuntimeAsync(command, session.Config, session.Ticket, payloadStart: payloadStart);
                        if (result.Success) return result;
                        if (result.Status != "busy") throw new InvalidOperationException("Runtime registration/report was rejected.");
                    }
                    catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                    await Task.Delay(500);
                }
            }
            if (session.AgentEndpoint is not null)
                launch = (await Send("launch-attach")).RuntimeLaunch ?? throw new InvalidDataException("Missing authorized launch.");
            else launch = RuntimeStore.Attach(session.Config, session.Ticket, identity, Environment.ProcessPath!);
            launch = RuntimeDataPolicy.PrepareHost(launch, identity);
            // Legacy callers expect the first acknowledgement immediately after spawn.
            var grace = session.GraceSeconds;
            using var stderr = grace is null ? null : new RuntimeStderr();
            Task? startedReport = null;
            Task? observedReport = null;
            var familyEnded = 0;
            async Task ReportStartedAsync(RuntimePayloadStart payload)
            {
                if (session.AgentEndpoint is not null) await Send("launch-started", payload);
                else RuntimeStore.Report(session.Config, session.Ticket, identity, false, payload.Pid, payload.CreationId, payloadStartCaptured: true);
            }
            async Task PublishObservationAsync(int pid)
            {
                await startedReport!;
                if (Volatile.Read(ref familyEnded) == 0) Emit(new { state = "observed", pid });
            }
            RuntimeFamilyResult result;
            try
            {
                result = NativeProcessFamily.Run(launch, pid =>
                {
                    // Capture before the native wait loop can reap the root and release its PID.
                    var payload = RuntimeIdentities.CapturePayloadStart(pid);
                    if (grace is null)
                    {
                        ReportStartedAsync(payload).GetAwaiter().GetResult();
                        Emit(new { state = "started", pid });
                    }
                    // The Agent or runtime-state write can stall while the family stays alive.
                    // Begin native sampling without waiting for that acknowledgement.
                    else startedReport = Task.Run(() => ReportStartedAsync(payload));
                }, TimeSpan.FromSeconds(Math.Clamp(grace ?? 0, 0, 15)), grace is null ? null : pid =>
                {
                    observedReport = PublishObservationAsync(pid);
                }, stderr);
            }
            catch (RuntimeSpawnException error)
            {
                var nativeError = error.NativeError;
                var logPath = RuntimeAttemptLog.Write(session.Ticket.AttemptId, $"state=spawn-failed nativeError={nativeError}", "");
                try
                {
                    if (session.AgentEndpoint is not null) await Send("launch-spawn-failed");
                    else RuntimeStore.ReportSpawnFailure(session.Config, session.Ticket, identity);
                }
                finally { Emit(new { state = "spawn-failed", nativeError, logPath }); }
                return 1;
            }
            Volatile.Write(ref familyEnded, 1);
            if (startedReport is not null) await startedReport;
            if (observedReport is not null) await observedReport;
            // Completion carries the live sample's proof even if registration delayed publishing it.
            var outcome = result.GraceSurvived ? "completed" : result.ExitObservationLate ? "observation-missed" : "early-exit";
            var observationReason = outcome == "observation-missed" ? " reason=grace-sample-missed" : "";
            var log = stderr is null ? null : RuntimeAttemptLog.Write(session.Ticket.AttemptId,
                $"state={outcome}{observationReason} exit={result.RootExitCode} signal={result.RootSignal?.ToString() ?? "-"} " +
                $"rootPid={result.RootPid} reaped={result.ReapedProcesses}", stderr.Tail());
            if (session.AgentEndpoint is not null) await Send("launch-complete");
            else RuntimeStore.Report(session.Config, session.Ticket, identity, true);
            Emit(new { state = "completed", result, logPath = log });
            return 0;
        }
        catch (Exception ex)
        {
            Emit(new { state="unknown", error=ex.GetType().Name, code=LauncherFailure.Code(ex) }); return 1;
        }
    }
    private static void Emit(object value)
    {
        try { Console.WriteLine(JsonSerializer.Serialize(value)); }
        catch (IOException) { /* The GUI/terminal may have closed; supervision must continue. */ }
    }
    // Deliberately before GUI, self-update, crash reporters or managed Process initialization.
    public static int RunProbe()
    {
        try
        {
            var line = Console.ReadLine();
            if (line is null || line.Length > 64 * 1024) throw new InvalidDataException("Invalid host input.");
            var request = JsonSerializer.Deserialize<RuntimeHostRequest>(line, JsonFiles.Options) ?? throw new InvalidDataException("Missing host input.");
            var result = NativeProcessFamily.Run(request, pid => Emit(new { state="started", pid }));
            Emit(new { state="completed", result }); return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(JsonSerializer.Serialize(new { state="unknown", error=ex.GetType().Name, message=ex.Message })); return 1;
        }
    }
}
