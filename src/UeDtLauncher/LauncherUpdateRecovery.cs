using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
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
        LauncherUpdateRecovery? Receipt = null, bool Restart = false, string? SupportId = null, bool Recheck = false,
        bool Unavailable = false, string? BaseBinding = null);

    [SupportedOSPlatform("windows")]
    internal static async Task<(int Exit, string Message)> RunLegacyRecoveryAsync(string[] args)
    {
        if (args is not (["undo" or "status"] or ["undo" or "status", "--config", { Length: > 0 }]) ||
            args.Length == 3 && args[2].StartsWith("--", StringComparison.Ordinal))
            return (2, "launcher-update status 또는 undo [--config 등록경로]를 사용하세요.");
        try
        {
            if (Environment.ProcessPath is not { } executable || LauncherSlotPaths.Find(executable) is not { } location ||
                IsManagedRoot(location.Bootstrap) || LauncherBuildInfo.Version.Split('+', 2)[0] != "1.2.4")
                return (2, "런처 폴더의 1.2.4 슬롯에서 실행해 주세요.");
            var update = new PortableLauncherUpdate(location.Bootstrap, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
            using var bootstrap = WindowsPortableStorage.OpenUpdateRegistration(Path.Combine(location.Bootstrap, update.ExecutableName));
            var configPath = LauncherStartupOptions.Discover(args, baseDirectory: location.Bootstrap).ConfigPath;
            using var registration = WindowsPortableStorage.OpenUpdateRegistration(configPath);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var config = await ReadRecoveryConfigAsync(configPath, timeout.Token).ConfigureAwait(false);
            using var paths = update.BindProtectedPaths(config, configPath);
            if (!update.TrySession(out var session)) return (1, RecoveryBusy);
            using var ownSession = session;
            if (!update.OtherProfile().TrySession(out var otherSession)) return (1, RecoveryBusy);
            using var secondarySession = otherSession;
            // A legacy GUI which lost the session-lock race can still own its activation receiver.
            using var general = LauncherGuiInstance.TryReserve(LauncherUiPreferences.DefaultPath, LauncherEdition.General);
            using var developer = LauncherGuiInstance.TryReserve(LauncherUiPreferences.DefaultPath, LauncherEdition.Developer);
            if (general is null || developer is null || !update.TryLock(out var lease)) return (1, RecoveryBusy);
            using var updateLease = lease;
            var state = update.ReadRecoveryState();
            if (state.Trial is not null || state.Pending is not null) return (1, RecoveryBusy);
            if (state.Recovery is not null || state.Active is { } active && Version.Parse(active.Version) >= RecoveryControllerMinimum)
                return (1, "실행 중인 정상 런처의 업데이트 확인에서 복구 상태를 확인해 주세요.");
            var failure = update.LatestRecoveryFailure(config, state, "1.2.3");
            if (failure is null)
                return state.Failures?.Any(item => item.Slot.Version == "1.2.4") == true
                    ? (1, RecoveryAdministrator) : (args[0] == "status" ? 0 : 1, "해제할 1.2.4 시작 실패가 없습니다.");
            if (failure.Slot.Version != "1.2.4" || !update.CanRollBackFailure(state, failure) ||
                !WindowsPathLease.SameLocalFile(executable, update.Executable(failure.Slot))) return (1, RecoveryAdministrator);
            if (state.Active is { } retained)
            {
                if (!update.ConfirmedSlots(state).Contains(retained)) return (1, RecoveryAdministrator);
                await update.VerifySlotAsync(config, retained, timeout.Token).ConfigureAwait(false);
            }
            var build = await VerifyRecoverySlotAsync(update, config, failure.Slot, timeout.Token).ConfigureAwait(false);
            if ((LauncherBuildInfo.Edition == LauncherEdition.Developer ? build.Developer : build.General) != LauncherBuildInfo.Version)
                return (1, RecoveryAdministrator);
            if (args[0] == "status") return (0, "1.2.4 시작 실패를 되돌릴 수 있습니다.");
            var backup = update.RollBackFailure(failure, configPath, timeout.Token, legacyFirstUpdate: true);
            return (0, $"1.2.4 시작 실패 해제 완료. 백업 {backup}");
        }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 or 231) { return (1, RecoveryBusy); }
        catch (Exception error) when (Expected(error)) { return (1, RecoveryAdministrator); }
    }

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
                var state = update.ReadRecoveryState();
                var running = LauncherBuildInfo.Version.Split('+', 2)[0];
                var failure = update.LatestRecoveryFailure(config, state, running);
                var receipt = state.Recovery is { } saved &&
                    saved.ConfigHash == PortableLauncherUpdate.RecoveryFor(saved.Slot, configPath).ConfigHash &&
                    (failure is null || Version.Parse(failure.Slot.Version) < Version.Parse(saved.Slot.Version)) ? saved : null;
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
                    if (state.Active is null && _root is { } root && WindowsFirstLaunch.IsBase(root, executable))
                    {
                        var baseStatus = await CheckBaseRecoveryAsync(update, config, state, root, executable, configPath,
                            registration, token, cancellationToken).ConfigureAwait(false);
                        if (action != RecoveryAction.Apply || baseStatus.Receipt is null) return baseStatus;
                        if (selected?.BaseBinding != baseStatus.BaseBinding)
                            return new("업데이트 상태나 등록이 바뀌었습니다. 다시 확인해 주세요.", SupportId: supportId, Recheck: true);
                        if (!CanRestartWithLocalRuntime(config))
                            return baseStatus with { Message = "실행 중인 3D 앱을 닫아 주세요." };
                        await StartRecoveryControllerAsync(executable, configPath, baseStatus.BaseBinding!, token).ConfigureAwait(false);
                        Volatile.Write(ref _restartScheduled, true);
                        return new("런처를 다시 시작합니다.", Restart: true);
                    }
                    if (state.Active is not { } active || Version.Parse(active.Version) < RecoveryControllerMinimum ||
                        active.Version != running || !SafePath.FileSystemComparer.Equals(update.Executable(active), executable))
                        return new("가이드 7장의 업데이트 복구 절차를 확인해 주세요.", SupportId: supportId);
                    await VerifyRecoveryControllerAsync(update, config, state, executable, token).ConfigureAwait(false);
                    if (receipt is not null)
                    {
                        if (!update.CanQueueRecovery(state, receipt, configPath)) return new(RecoveryAdministrator, SupportId: supportId);
                        var verification = await CheckRecoveryCandidateAsync(update, config, receipt.Slot, token,
                            cancellationToken).ConfigureAwait(false);
                        if (verification.Failure is not null || action != RecoveryAction.Apply)
                            return CheckedRecoveryStatus(active.Version, receipt, verification.Failure);
                        if (selected?.Receipt != receipt) return new("업데이트 상태가 바뀌었습니다. 다시 확인해 주세요.");
                        if (!CanRestartWithLocalRuntime(config)) return new("실행 중인 3D 앱을 닫아 주세요.", Receipt: receipt);
                        await StartRecoveryControllerAsync(executable, configPath, PortableLauncherUpdate.RecoveryBinding(receipt), token)
                            .ConfigureAwait(false);
                        Volatile.Write(ref _restartScheduled, true);
                        return new("런처를 다시 시작합니다.", Restart: true);
                    }
                    if (failure is null || !update.CanRollBackFailure(state, failure))
                        return new(failure is null ? RecoveryAdministrator : FailureWithHelp(failure), SupportId: supportId);
                    await VerifyRecoverySlotAsync(update, config, failure.Slot, token).ConfigureAwait(false);
                    if (action != RecoveryAction.RollBack)
                        return new(PortableLauncherUpdate.FailureNotice(failure) + "\n" +
                            $"런처 {active.Version} 상태로 정리합니다. 설치된 3D 앱은 그대로입니다.", failure, SupportId: supportId);
                    if (selected?.Failure != failure) return new("업데이트 상태가 바뀌었습니다. 다시 확인해 주세요.");
                    if (!OwnsRecoverySession || IsStaging) return new(RecoveryBusy, SupportId: supportId, Recheck: true);
                    update.RollBackFailure(failure, configPath, token);
                    Volatile.Write(ref _verifiedForAutoApply, null);
                    SetStageNotice(new StageNotice("업데이트 되돌림 · 다시 적용 가능"));
                    return new($"런처 {failure.Slot.Version} 되돌림을 완료했습니다.", Recheck: true);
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
            return new(RecoveryAdministrator, SupportId: supportId, Unavailable: true);
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task<RecoveryStatus> CheckBaseRecoveryAsync(PortableLauncherUpdate update, LauncherConfig config,
        LauncherUpdateState state, string root, string executable, string configPath, FileStream registration,
        CancellationToken token, CancellationToken lifetime)
    {
        await VerifyBaseRecoveryControllerAsync(update, config, state, root, executable, configPath, LauncherBuildInfo.Version, token)
            .ConfigureAwait(false);
        var running = LauncherBuildInfo.Version.Split('+', 2)[0];
        var candidate = SelectBaseRecovery(update, config, state, configPath, running, out var failure);
        var supportId = candidate?.FailedReapply ?? failure?.Attempt;
        if (candidate is null) return new(RecoveryAdministrator, SupportId: supportId, Recheck: true);
        var verification = await CheckRecoveryCandidateAsync(update, config, candidate.Slot, token, lifetime).ConfigureAwait(false);
        if (failure is null)
            return CheckedRecoveryStatus(running, candidate, verification.Failure) with { BaseBinding = BindBaseRecovery(state, registration) };
        var notice = PortableLauncherUpdate.FailureNotice(failure);
        if (verification.Failure is { } unavailable)
            return new(notice + "\n" + ReapplyFailureMessage(unavailable) + " 다시 확인해 주세요.", SupportId: supportId, Recheck: true);
        return new(notice + "\n[다시 적용]을 누르면 같은 버전을 한 번 다시 시도합니다. 런처가 한 번 꺼졌다가 켜집니다.",
            Receipt: candidate, SupportId: supportId, BaseBinding: BindBaseRecovery(state, registration));
    }

    internal static LauncherUpdateRecovery? SelectBaseRecovery(PortableLauncherUpdate update, LauncherConfig config,
        LauncherUpdateState state, string configPath, string running, out LauncherUpdateFailure? failure)
    {
        failure = update.LatestRecoveryFailure(config, state, running);
        if (state.Recovery is { } receipt)
        {
            if (PortableLauncherUpdate.RecoveryFor(receipt.Slot, configPath).ConfigHash != receipt.ConfigHash) return null;
            if (failure is null || Version.Parse(failure.Slot.Version) < Version.Parse(receipt.Slot.Version))
            {
                failure = null;
                return update.CanQueueRecovery(state, receipt, configPath) ? receipt : null;
            }
        }
        return failure is not null && update.CanRollBackFailure(state, failure)
            ? PortableLauncherUpdate.RecoveryFor(failure.Slot, configPath) : null;
    }

    private static string BindBaseRecovery(LauncherUpdateState state, FileStream registration)
    {
        var snapshot = JsonSerializer.SerializeToUtf8Bytes(state, JsonFiles.Options);
        return "base-" + Convert.ToHexString(SHA256.HashData(snapshot)) + Convert.ToHexString(SHA256.HashData(registration));
    }

    [SupportedOSPlatform("windows")]
    internal static async Task VerifyBaseRecoveryControllerAsync(PortableLauncherUpdate update, LauncherConfig config,
        LauncherUpdateState state, string root, string executable, string configPath, string version, CancellationToken token,
        HttpClient? client = null)
    {
        var build = version.Split('+', 2);
        WindowsFirstLaunch.ValidateBaseRecoveryLocation(root, executable);
        using var input = WindowsPortableStorage.OpenUpdateRegistration(executable);
        if (build.Length != 2 || !Program.ValidUpdateBuild(build[0], build[1]) ||
            Version.Parse(build[0]) < RecoveryControllerMinimum ||
            WindowsFirstLaunch.IsPending(configPath) ||
            !WindowsFirstLaunch.MatchesApproval(executable, configPath, build[0], build[1], version))
            throw new InvalidDataException("Launcher recovery requires the approved base executable.");
        update.ValidateFirstWindowsRecoveryState(config, state, Version.Parse(build[0]));
        var published = await update.ReadPublishedExecutableAsync(config, build[0], build[1], token, client).ConfigureAwait(false);
        if (input.Length != published.Size ||
            !string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false)),
                published.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException("The approved base executable does not match the signed launcher release.");
    }

    private static string FailureWithHelp(LauncherUpdateFailure failure) =>
        PortableLauncherUpdate.FailureNotice(failure) + "\n" + RecoveryAdministrator;

    internal static RecoveryStatus CheckedRecoveryStatus(string activeVersion, LauncherUpdateRecovery receipt,
        LauncherReapplyFailure? currentFailure = null)
    {
        var previous = receipt.FailedReapply is null ? "" :
            $"다시 적용하지 못해 이전 버전({activeVersion})을 계속 사용합니다.\n{ReapplyFailureMessage(receipt.FailedReapplyReason)}\n";
        return currentFailure is { } failure
            ? new(previous + (receipt.FailedReapplyReason == failure ? "다시 확인해 주세요." :
                $"런처 {receipt.Slot.Version} 재확인 · {ReapplyFailureMessage(failure)}"), SupportId: receipt.FailedReapply, Recheck: true)
            : new(previous + $"런처 {receipt.Slot.Version}를 다시 적용합니다. 런처가 한 번 꺼졌다가 켜집니다.",
                Receipt: receipt, SupportId: receipt.FailedReapply);
    }

    private static string ReapplyFailureMessage(LauncherReapplyFailure? failure) => failure switch
    {
        LauncherReapplyFailure.SlotVerification => "시작 전 파일이나 접근 권한을 확인하지 못했습니다.",
        LauncherReapplyFailure.RecommendationUnavailable => "Linux 패키징 배포 서버에서 권장 버전을 확인하지 못했습니다.",
        LauncherReapplyFailure.RecommendationChanged => "현재 권장 버전과 다릅니다.",
        _ => "시작 전 검증을 마치지 못했습니다."
    };

    [SupportedOSPlatform("windows")]
    internal static async Task<(LauncherReapplyFailure? Failure, Exception? Error)> CheckRecoveryCandidateAsync(PortableLauncherUpdate update,
        LauncherConfig config, LauncherUpdateSlot slot, CancellationToken token, CancellationToken lifetime = default, HttpClient? client = null)
    {
        var phase = LauncherReapplyFailure.SlotVerification;
        try
        {
            await VerifyRecoverySlotAsync(update, config, slot, token).ConfigureAwait(false);
            phase = LauncherReapplyFailure.RecommendationUnavailable;
            return await update.AuthorizeAsync(config, slot, token, client).ConfigureAwait(false)
                ? (null, null) : (LauncherReapplyFailure.RecommendationChanged, null);
        }
        catch (Exception error) when (Expected(error) && !lifetime.IsCancellationRequested)
        {
            return (phase, error);
        }
    }

    internal static async Task<LauncherConfig> ReadRecoveryConfigAsync(string configPath, CancellationToken token)
    {
        var config = await JsonFiles.ReadAsync<LauncherConfig>(configPath, token).ConfigureAwait(false);
        LauncherBuildInfo.RequireGuiRegistration(config);
        LauncherPaths.ResolveInPlace(config, configPath);
        LauncherConfigValidator.Validate(config);
        if (!PortableLauncherUpdate.Eligible(config) || config.TargetPlatform != LauncherBuildInfo.Platform)
            throw new InvalidDataException("Launcher recovery registration is ineligible.");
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
    private static async Task StartRecoveryControllerAsync(string executable, string configPath, string binding,
        CancellationToken token)
    {
        var attempt = Guid.NewGuid().ToString("N");
        using var channel = new NamedPipeServerStream(RecoveryRestartCommand + attempt, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in new[] { RecoveryRestartCommand, configPath, attempt, binding })
            start.ArgumentList.Add(argument);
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
        if (args.Length != 4 || !Path.IsPathFullyQualified(args[1]) || !Guid.TryParseExact(args[2], "N", out _) ||
            Environment.ProcessPath is not { } executable) return 2;
        var location = LauncherSlotPaths.Find(executable);
        var root = location?.Bootstrap ?? Path.GetDirectoryName(executable)!;
        var fromBase = location is null;
        if (IsManagedRoot(root) || fromBase != args[3].StartsWith("base-", StringComparison.Ordinal) ||
            fromBase && !WindowsFirstLaunch.IsBase(root, executable)) return 2;
        var configPath = args[1];
        var attempt = args[2];
        _root = root;
        var launchArgs = new[] { WindowsIntegration.ShortcutGuiCommand, "--config", configPath };
        var update = new PortableLauncherUpdate(root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
        TrialProcess? promoted = null;
        LauncherUpdateSlot? fallback = null;
        var restartBase = false;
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
                restartBase = fromBase;
            }

            var waiting = Stopwatch.StartNew();
            SingleInstanceLock? session;
            while (!update.TrySession(out session))
            {
                if (waiting.Elapsed >= TimeSpan.FromSeconds(15))
                {
                    if (fromBase) throw new IOException(RecoveryBusy);
                    return 1;
                }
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
                    if (!fromBase)
                        fallback = VerifyRecoveryControllerAsync(update, config, state, executable, timeout.Token).GetAwaiter().GetResult();
                    if (!update.OtherProfile().TrySession(out var otherSession)) throw new IOException(RecoveryBusy);
                    using (otherSession)
                    {
                        if (!update.TryLock(out var lease)) throw new IOException(RecoveryBusy);
                        using (lease)
                        {
                            state = update.ReadRecoveryState();
                            if (!CanRestartWithLocalRuntime(config))
                                throw new InvalidDataException("The launcher recovery is no longer available.");
                            var receipt = state.Recovery;
                            LauncherUpdateFailure? firstFailure = null;
                            if (fromBase)
                            {
                                if (BindBaseRecovery(state, registration) != args[3])
                                    throw new InvalidDataException("The base recovery state or registration changed.");
                                var build = LauncherBuildInfo.Version;
                                VerifyBaseRecoveryControllerAsync(update, config, state, root, executable, configPath, build, timeout.Token)
                                    .GetAwaiter().GetResult();
                                receipt = SelectBaseRecovery(update, config, state, configPath, build.Split('+', 2)[0], out firstFailure);
                            }
                            if (state.Active != fallback || receipt is null ||
                                !fromBase && (PortableLauncherUpdate.RecoveryBinding(receipt) != args[3] ||
                                    !update.CanQueueRecovery(state, receipt, configPath)))
                                throw new InvalidDataException("The launcher recovery is no longer available.");
                            if (firstFailure is not null)
                            {
                                update.RollBackFailure(firstFailure, configPath, timeout.Token);
                                state = update.ReadRecoveryState();
                            }
                            var verification = CheckRecoveryCandidateAsync(update, config, receipt.Slot, timeout.Token).GetAwaiter().GetResult();
                            if (verification.Failure is { } failure)
                            {
                                update.RecordFailedReapply(state, receipt, attempt, failure);
                                throw new InvalidDataException(ReapplyFailureMessage(failure), verification.Error);
                            }
                            var queued = update.QueueRecovery(receipt, configPath, attempt, timeout.Token);
                            promoted = TryCandidate(update, config, queued, receipt.Slot, launchArgs, gui: true, configPath,
                                configBoundShortcut: true, recoveryAttempt: attempt);
                            if (promoted is null && update.ReadState() is { } current &&
                                current.Pending == receipt.Slot && current.TrialAttempt == attempt)
                            {
                                update.RecordFailedReapply(current with { Pending = null, Trial = null, TrialAttempt = null,
                                    Failures = state.Failures }, receipt, attempt, LauncherReapplyFailure.SlotVerification);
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
        if (fallback is null && !restartBase) return 1;
        try
        {
            if (restartBase)
            {
                var start = new ProcessStartInfo(executable) { UseShellExecute = false };
                foreach (var argument in launchArgs) start.ArgumentList.Add(argument);
                using var process = Process.Start(start) ?? throw new IOException("The base launcher could not restart.");
            }
            else
            {
                using var process = Start(executable, launchArgs, "active");
            }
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
