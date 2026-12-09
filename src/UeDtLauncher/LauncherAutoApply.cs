using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

internal static partial class LauncherUpdateStartup
{
    internal const string AutoApplyCommand = "--launcher-restart-after-exit";
    private static bool _restartScheduled;

    internal static bool CanAutoApply => OperatingSystem.IsWindows() && !_managed && _update is not null && _config is not null;
    internal static bool IsStaging => _staging?.IsCompleted == false;

    internal static async Task<LauncherUpdateSlot?> VerifyAutoApplyAsync(string configPath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() || !CanAutoApply || IsStaging || _restartScheduled ||
            Volatile.Read(ref _verifiedForAutoApply) is not { } verified ||
            !SafePath.FileSystemComparer.Equals(configPath, _diagnosticConfigPath)) return null;

        var update = _update!;
        var config = _config!;
        try
        {
            if (!update.TryLock(out var lease)) return null;
            using (lease)
            {
                var state = update.ReadState();
                if (update.AutoApplyPending(state) is not { } pending || pending != verified || !CanRestartWithLocalRuntime(config))
                    return null;
                using var paths = update.BindProtectedPaths(config, configPath);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                try
                {
                    if (await VerifyAutoApplyCandidateAsync(update, config, state, pending, timeout.Token).ConfigureAwait(false))
                        return pending;
                }
                catch (Exception error) when (PortableLauncherUpdate.IsSlotIntegrityFailure(error)) { }
                Volatile.Write(ref _verifiedForAutoApply, null);
                if (update.Notice is { } notice) SetStageNotice(new(notice));
                return null;
            }
        }
        catch (Exception error) when (Expected(error)) { return null; }
    }

    internal static async Task<bool> VerifyAutoApplyCandidateAsync(PortableLauncherUpdate update, LauncherConfig config,
        LauncherUpdateState state, LauncherUpdateSlot pending, CancellationToken token, Action? beforeShortcutCheck = null)
    {
        await update.VerifyStagedCandidateAsync(config, state, pending, token).ConfigureAwait(false);
        beforeShortcutCheck?.Invoke();
        if (WindowsIntegration.ReadConfigBoundShortcutSupport(update.Executable(pending))) return true;
        token.ThrowIfCancellationRequested();
        update.Reject(state, pending, PortableLauncherUpdate.ShortcutIncompatibleReason);
        return false;
    }

    [SupportedOSPlatform("windows")]
    internal static bool ScheduleAutoApply(string configPath, LauncherUpdateSlot pending)
    {
        if (!CanAutoApply || IsStaging || _restartScheduled || Environment.ProcessPath is not { } executable ||
            Volatile.Read(ref _verifiedForAutoApply) != pending ||
            !SafePath.FileSystemComparer.Equals(configPath, _diagnosticConfigPath)) return false;
        var update = _update!;
        var config = _config!;
        var bootstrap = Path.Combine(BaseDirectory, update.ExecutableName);
        try
        {
            using var paths = update.BindProtectedPaths(config, configPath);
            if (!update.TryLock(out var lease)) return false;
            using (lease)
            {
                if (update.AutoApplyPending(update.ReadState()) != pending || !CanRestartWithLocalRuntime(config)) return false;
                return WindowsIntegration.WithRegisteredLauncherShortcut(bootstrap, configPath, shortcut =>
                {
                    var current = RuntimeIdentities.Current();
                    update.RecordAutoApply(pending, new(configPath, shortcut, current.Pid, current.CreationId));
                    var start = new ProcessStartInfo(executable);
                    foreach (var argument in new[] { AutoApplyCommand, configPath,
                                 current.Pid.ToString(CultureInfo.InvariantCulture), current.CreationId })
                        start.ArgumentList.Add(argument);
                    using var process = Process.Start(start);
                    return _restartScheduled = process is not null;
                });
            }
        }
        catch (Exception error) when (Expected(error)) { return false; }
    }

    [SupportedOSPlatform("windows")]
    internal static int RestartAfterExit(string[] args)
    {
        try
        {
            if (args.Length != 4 || !Path.IsPathFullyQualified(args[1]) ||
                !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
                pid <= 0 || pid == Environment.ProcessId || Environment.ProcessPath is not { } executable) return 2;
            var bootstrap = LauncherSlotPaths.BootstrapExecutable(executable);
            var root = Path.GetDirectoryName(bootstrap)!;
            if (IsManagedRoot(root)) return 1;
            var configPath = Path.GetFullPath(args[1]);
            var config = JsonFiles.ReadAsync<LauncherConfig>(configPath).GetAwaiter().GetResult();
            LauncherBuildInfo.RequireGuiRegistration(config);
            LauncherPaths.ResolveInPlace(config, configPath);
            LauncherConfigValidator.Validate(config);
            if (!PortableLauncherUpdate.Eligible(config)) return 1;
            var update = new PortableLauncherUpdate(root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
            using var paths = update.BindProtectedPaths(config, configPath);
            if (update.ReadState().Pending is not { } pending ||
                update.ReadAutoApply(pending) is not { } receipt || receipt.Pid != pid || receipt.CreationId != args[3] ||
                !SafePath.FileSystemComparer.Equals(receipt.ConfigPath, configPath)) return 1;

            if (!WaitForRestartParent(pid, receipt.CreationId)) return 1;
            // A trial GUI can still have a bootstrap parent which owns the shared launcher session.
            var wait = Stopwatch.StartNew();
            SingleInstanceLock? session;
            while (!update.TrySession(out session))
            {
                if (wait.Elapsed >= TimeSpan.FromSeconds(15)) return 1;
                Thread.Sleep(100);
            }
            using (session)
            {
                if (!LauncherUiPreferences.Load().AutoApplyLauncherUpdate || !update.TryLock(out var lease)) return 1;
                using (lease)
                {
                    var state = update.ReadState();
                    if (state.Trial is not null || state.Pending != pending ||
                        state.Failures?.Any(failure => failure.Slot == pending) == true ||
                        !CanRestartWithLocalRuntime(config) || !update.TryDispatchAutoApply(pending, receipt))
                        return 1;
                }
            }
            return WindowsIntegration.WithRegisteredLauncherShortcut(bootstrap, configPath, shortcut =>
            {
                if (!SafePath.FileSystemComparer.Equals(shortcut, receipt.Shortcut)) return false;
                using var process = Process.Start(new ProcessStartInfo(shortcut) { UseShellExecute = true });
                return process is not null;
            }) ? 0 : 1;
        }
        catch (Exception error) when (Expected(error)) { return 1; }
    }

    private static bool WaitForRestartParent(int pid, string creationId)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited || process.StartTime.ToFileTimeUtc().ToString(CultureInfo.InvariantCulture) != creationId)
                return true;
            return process.WaitForExit(30_000);
        }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return true; }
    }

    internal static bool CanRestartWithLocalRuntime(LauncherConfig config)
    {
        static bool HasRuntimeFiles(string directory) =>
            File.Exists(Path.Combine(directory, "app.pid")) || File.Exists(Path.Combine(directory, "install-state.json")) ||
            File.Exists(Path.Combine(directory, "installed-manifest.json"));

        var legacy = Path.GetDirectoryName(config.InstallStatePath)!;
        if (HasRuntimeFiles(legacy) && RuntimeStore.Observe(config).State != RuntimeState.Quiescent) return false;
        var stateRoot = Path.GetFullPath(config.StateRootDir);
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(stateRoot)!, stateRoot);
        if (!Directory.Exists(stateRoot)) return true;
        var remaining = new Stack<(string Path, int Depth)>();
        remaining.Push((stateRoot, 0));
        var visited = 0;
        while (remaining.TryPop(out var item))
        {
            if (++visited > 8192 || SafePath.IsReparsePoint(item.Path)) return false;
            var record = SafePath.ResolveInsideChecked(item.Path, "runtime-state.json");
            if (RuntimeStore.ReadRecord(record) is { } runtime)
            {
                if (runtime.State != RuntimeState.Quiescent) return false;
            }
            else if (HasRuntimeFiles(item.Path)) return false;
            if (item.Depth >= 8) continue;
            foreach (var child in Directory.EnumerateDirectories(item.Path).Take(8193))
            {
                if (item.Depth >= 3 && Path.GetFileName(child) is "staging" or "backups" or "work" or "resume-cache")
                    continue;
                remaining.Push((child, item.Depth + 1));
                if (remaining.Count + visited > 8192) return false;
            }
        }
        return true;
    }
}
