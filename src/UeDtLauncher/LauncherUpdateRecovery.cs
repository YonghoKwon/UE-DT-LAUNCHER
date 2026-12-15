using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

internal static partial class LauncherUpdateStartup
{
    internal const string RecoveryRestartCommand = "--launcher-recover-after-exit";
    private const string RecoveryBusy = "다른 런처나 업데이트가 진행 중입니다.";
    private const string RecoveryAdministrator = "업데이트 파일이나 설정을 관리자에게 확인해 주세요.";
    private static readonly Version RecoveryControllerMinimum = new(1, 2, 4);
    internal enum RecoveryAction { Inspect, RollBack, Apply }
    internal sealed record RecoveryStatus(string Message, LauncherUpdateFailure? Failure = null,
        LauncherUpdateRecovery? Receipt = null, bool Restart = false, string? SupportId = null, bool Recheck = false);

    private static bool OwnsRecoverySession => _session is not null || _trialController?.IsConnected == true;

    private static string? RecoveryFailureNotice()
    {
        try
        {
            if (!OperatingSystem.IsWindows() || _update is not { } update || _config is not { } config) return null;
            var failure = update.LatestRecoveryFailure(config, update.ReadState(), LauncherBuildInfo.Version.Split('+', 2)[0]);
            return failure is null ? null : PortableLauncherUpdate.FailureNotice(failure);
        }
        catch (Exception error) when (Expected(error)) { return null; }
    }

    [SupportedOSPlatform("windows")]
    internal static async Task<RecoveryStatus> LauncherRecoveryAsync(string configPath, RecoveryAction action,
        RecoveryStatus? selected, CancellationToken cancellationToken)
    {
        if (!CanAutoApply || IsFirstLaunchPending || Environment.ProcessPath is not { } executable ||
            !SafePath.FileSystemComparer.Equals(configPath, _diagnosticConfigPath))
            return new("현재 등록에서는 복구할 수 없습니다.");
        if (IsStaging || Volatile.Read(ref _restartScheduled)) return new(RecoveryBusy, Recheck: true);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var update = _update!;
        string? supportId = null;
        try
        {
            using var registration = WindowsPortableStorage.OpenUpdateRegistration(configPath);
            var config = await ReadRecoveryConfigAsync(configPath, token).ConfigureAwait(false);
            using var paths = update.BindProtectedPaths(config, configPath);
            if (!update.TryLock(out var lease)) return new(RecoveryBusy, Recheck: true);
            using (lease)
            {
                var state = update.ReadState();
                var running = LauncherBuildInfo.Version.Split('+', 2)[0];
                var failure = update.LatestRecoveryFailure(config, state, running);
                var receipt = state.Recovery;
                supportId = receipt is not null ? receipt.FailedReapply : failure?.Attempt;
                if (failure is null && receipt is null) return new("복구할 업데이트 실패가 없습니다.");
                // A fallback GUI can win activation while a second bootstrap briefly owns this lease.
                // Reclaim it under the update lock after that bootstrap finishes.
                if (IsStaging || (!OwnsRecoverySession && !HoldSession(update)) ||
                    !update.OtherProfile().TrySession(out var otherSession))
                    return new(RecoveryBusy, SupportId: supportId, Recheck: true);
                using (otherSession)
                {
                    if (state.Pending is not null && state.Pending != failure?.Slot ||
                        state.Trial is not null && state.Trial != failure?.Slot)
                        return new(RecoveryBusy, SupportId: supportId, Recheck: true);
                    if (state.Active is not { } active || Version.Parse(active.Version) < RecoveryControllerMinimum ||
                        active.Version != running || !SafePath.FileSystemComparer.Equals(update.Executable(active), executable))
                        return new("가이드 7장의 업데이트 복구 절차를 확인해 주세요.", SupportId: supportId);
                    await VerifyRecoveryControllerAsync(update, config, state, executable, token).ConfigureAwait(false);
                    if (receipt is not null)
                    {
                        if (!update.CanQueueRecovery(state, receipt, configPath)) return new(RecoveryAdministrator, SupportId: supportId);
                        await VerifyRecoverySlotAsync(update, config, receipt.Slot, token).ConfigureAwait(false);
                        if (action != RecoveryAction.Apply)
                            return new(supportId is null ? "되돌렸습니다. 다시 적용할 수 있습니다." :
                                "다시 적용하지 못했습니다. 연결과 업데이트 파일을 확인해 주세요.", Receipt: receipt, SupportId: supportId);
                        if (selected?.Receipt != receipt) return new("업데이트 상태가 바뀌었습니다. 다시 확인해 주세요.");
                        if (!CanRestartWithLocalRuntime(config)) return new("실행 중인 3D 앱을 닫아 주세요.", Receipt: receipt);
                        await StartRecoveryControllerAsync(executable, configPath, token).ConfigureAwait(false);
                        Volatile.Write(ref _restartScheduled, true);
                        return new("런처를 다시 시작합니다.", Restart: true);
                    }
                    if (failure is null || !update.CanRollBackFailure(state, failure))
                        return new(failure is null ? RecoveryAdministrator : FailureWithHelp(failure), SupportId: supportId);
                    await VerifyRecoverySlotAsync(update, config, failure.Slot, token).ConfigureAwait(false);
                    if (action != RecoveryAction.RollBack)
                        return new(PortableLauncherUpdate.FailureNotice(failure), failure, SupportId: supportId);
                    if (selected?.Failure != failure) return new("업데이트 상태가 바뀌었습니다. 다시 확인해 주세요.");
                    if (!OwnsRecoverySession || IsStaging) return new(RecoveryBusy, SupportId: supportId, Recheck: true);
                    update.RollBackFailure(failure, configPath, token);
                    Volatile.Write(ref _verifiedForAutoApply, null);
                    SetStageNotice(new StageNotice("업데이트 되돌림 · 다시 적용 가능"));
                    return new("되돌렸습니다. 다시 적용할 수 있습니다.", Receipt: PortableLauncherUpdate.RecoveryFor(failure.Slot, configPath));
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
        {
            return new("업데이트 파일이 사용 중입니다. 닫은 뒤 다시 확인해 주세요.", SupportId: supportId, Recheck: true);
        }
        catch (Exception error) when (Expected(error))
        {
            return new(RecoveryAdministrator, SupportId: supportId);
        }
    }

    private static string FailureWithHelp(LauncherUpdateFailure failure) =>
        PortableLauncherUpdate.FailureNotice(failure) + "\n" + RecoveryAdministrator;

    private static async Task<LauncherConfig> ReadRecoveryConfigAsync(string configPath, CancellationToken token)
    {
        var config = await JsonFiles.ReadAsync<LauncherConfig>(configPath, token).ConfigureAwait(false);
        LauncherBuildInfo.RequireGuiRegistration(config);
        LauncherPaths.ResolveInPlace(config, configPath);
        LauncherConfigValidator.Validate(config);
        if (!PortableLauncherUpdate.Eligible(config)) throw new InvalidDataException("Launcher recovery registration is ineligible.");
        return config;
    }

    [SupportedOSPlatform("windows")]
    private static async Task<LauncherUpdateSlot> VerifyRecoveryControllerAsync(PortableLauncherUpdate update,
        LauncherConfig config, LauncherUpdateState state, string executable, CancellationToken token)
    {
        if (state.Active is not { } active || Version.Parse(active.Version) < RecoveryControllerMinimum ||
            !update.ConfirmedSlots(state).Contains(active) ||
            !WindowsPathLease.SameLocalFile(update.Executable(active), executable))
            throw new InvalidDataException("Launcher recovery requires the confirmed active slot.");
        var build = await VerifyRecoverySlotAsync(update, config, active, token).ConfigureAwait(false);
        var recordedBuild = LauncherBuildInfo.Edition == LauncherEdition.Developer ? build.Developer : build.General;
        if (!string.Equals(recordedBuild, LauncherBuildInfo.Version, StringComparison.Ordinal))
            throw new InvalidDataException("Launcher recovery controller does not match the running build.");
        return active;
    }

    [SupportedOSPlatform("windows")]
    internal static async Task<LauncherPayloadBuild> VerifyRecoverySlotAsync(PortableLauncherUpdate update, LauncherConfig config,
        LauncherUpdateSlot slot, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(update.Executable(slot))!;
        using var paths = new WindowsPathLease();
        paths.PinDirectory(directory);
        using var manifest = WindowsPortableStorage.OpenUpdateRegistration(Path.Combine(directory, "manifest.json"));
        using var signature = WindowsPortableStorage.OpenUpdateRegistration(Path.Combine(directory, "manifest.sig"));
        using var build = WindowsPortableStorage.OpenUpdateRegistration(Path.Combine(directory, "launcher-build.json"));
        using var general = WindowsPortableStorage.OpenUpdateRegistration(Path.Combine(directory, "UeDtLauncher.exe"));
        using var developer = WindowsPortableStorage.OpenUpdateRegistration(Path.Combine(directory, "UeDtLauncher.Developer.exe"));
        var payload = await update.VerifySlotAsync(config, slot, token).ConfigureAwait(false);
        if (!WindowsIntegration.ReadConfigBoundShortcutSupport(update.Executable(slot)))
            throw new InvalidDataException("Launcher recovery slot does not support its registered entry point.");
        return payload;
    }

    [SupportedOSPlatform("windows")]
    private static async Task StartRecoveryControllerAsync(string executable, string configPath, CancellationToken token)
    {
        var attempt = Guid.NewGuid().ToString("N");
        using var channel = new NamedPipeServerStream(RecoveryRestartCommand + attempt, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in new[] { RecoveryRestartCommand, configPath, attempt }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Launcher recovery controller did not start.");
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(token);
        connect.CancelAfter(TimeSpan.FromSeconds(10));
        await channel.WaitForConnectionAsync(connect.Token).ConfigureAwait(false);
        if (PeerPid(channel) != process.Id) throw new IOException("Launcher recovery controller peer changed.");
        await ReadPhaseAsync(channel, 1, connect.Token).ConfigureAwait(false);
        await WritePhaseAsync(channel, 2, connect.Token).ConfigureAwait(false);
    }

    [SupportedOSPlatform("windows")]
    internal static int RestartRecoveryAfterExit(string[] args)
    {
        if (args.Length != 3 || !Path.IsPathFullyQualified(args[1]) || !Guid.TryParseExact(args[2], "N", out _) ||
            Environment.ProcessPath is not { } executable || LauncherSlotPaths.Find(executable) is not { } location ||
            IsManagedRoot(location.Bootstrap)) return 2;
        var configPath = args[1];
        var attempt = args[2];
        _root = location.Bootstrap;
        var launchArgs = new[] { WindowsIntegration.ShortcutGuiCommand, "--config", configPath };
        var update = new PortableLauncherUpdate(location.Bootstrap, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
        TrialProcess? promoted = null;
        LauncherUpdateSlot? fallback = null;
        try
        {
            using (var pipe = new NamedPipeClientStream(".", RecoveryRestartCommand + attempt, PipeDirection.InOut,
                       PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                pipe.ConnectAsync(startup.Token).GetAwaiter().GetResult();
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) || pid <= 0 || pid == Environment.ProcessId) return 1;
                using var parent = Process.GetProcessById(pid);
                _ = parent.SafeHandle;
                if (parent.MainModule?.FileName is not { } image || !WindowsPathLease.SameLocalFile(executable, image)) return 1;
                WritePhaseAsync(pipe, 1, startup.Token).AsTask().GetAwaiter().GetResult();
                ReadPhaseAsync(pipe, 2, startup.Token).GetAwaiter().GetResult();
                if (!parent.WaitForExit(30_000)) return 1;
            }

            var waiting = Stopwatch.StartNew();
            SingleInstanceLock? session;
            while (!update.TrySession(out session))
            {
                if (waiting.Elapsed >= TimeSpan.FromSeconds(15)) return 1;
                Thread.Sleep(100);
            }
            using (session)
            {
                using (var registration = WindowsPortableStorage.OpenUpdateRegistration(configPath))
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    var config = ReadRecoveryConfigAsync(configPath, timeout.Token).GetAwaiter().GetResult();
                    using var paths = update.BindProtectedPaths(config, configPath);
                    var state = update.ReadState();
                    fallback = VerifyRecoveryControllerAsync(update, config, state, executable, timeout.Token).GetAwaiter().GetResult();
                    if (!update.OtherProfile().TrySession(out var otherSession)) throw new IOException(RecoveryBusy);
                    using (otherSession)
                    {
                        if (!update.TryLock(out var lease)) throw new IOException(RecoveryBusy);
                        using (lease)
                        {
                            state = update.ReadState();
                            if (state.Active != fallback || state.Recovery is not { } receipt ||
                                !update.CanQueueRecovery(state, receipt, configPath) || !CanRestartWithLocalRuntime(config))
                                throw new InvalidDataException("The launcher recovery is no longer available.");
                            try
                            {
                                VerifyRecoverySlotAsync(update, config, receipt.Slot, timeout.Token).GetAwaiter().GetResult();
                                if (!update.AuthorizeAsync(config, receipt.Slot, timeout.Token).GetAwaiter().GetResult())
                                    throw new InvalidDataException("The launcher recovery candidate is no longer recommended.");
                            }
                            catch (Exception error) when (Expected(error))
                            {
                                update.Save(state with { Recovery = receipt with { FailedReapply = attempt } });
                                throw;
                            }
                            var queued = update.QueueRecovery(receipt, configPath, attempt, timeout.Token);
                            promoted = TryCandidate(update, config, queued, receipt.Slot, launchArgs, gui: true, configPath,
                                configBoundShortcut: true, recoveryAttempt: attempt);
                            if (promoted is null && update.ReadState() is { } current &&
                                current.Pending == receipt.Slot && current.TrialAttempt == attempt)
                            {
                                update.Save(current with { Pending = null, Trial = null, TrialAttempt = null,
                                    Recovery = receipt with { FailedReapply = attempt } });
                                ReportRecoveryFailure(attempt, new IOException("The retry candidate could not be read."));
                            }
                            else if (promoted is null && update.ReadState().Failures?.LastOrDefault(failure =>
                                         failure.Attempt == attempt) is { } rejected &&
                                     rejected.Reason is "payload-verification" or PortableLauncherUpdate.ShortcutIncompatibleReason)
                                ReportRecoveryFailure(attempt, new InvalidDataException(rejected.Reason));
                        }
                    }
                }
                if (promoted is not null)
                {
                    using (promoted)
                    {
                        promoted.Process.WaitForExit();
                        return promoted.Process.ExitCode;
                    }
                }
            }
        }
        catch (Exception error) when (Expected(error)) { ReportRecoveryFailure(attempt, error); }
        if (fallback is null) return 1;
        try
        {
            using var process = Start(executable, launchArgs, "active");
        }
        catch (Exception error) when (Expected(error)) { ReportRecoveryFailure(attempt, error); }
        return 1;
    }

    private static void ReportRecoveryFailure(string attempt, Exception error) =>
        CrashReporter.Report(error, "launcher-update-recovery:" + attempt, CrashLogDirectory(BaseDirectory));

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int processId);
}
