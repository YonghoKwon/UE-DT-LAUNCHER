using System.Runtime.Versioning;
using System.Text.Json;

namespace UeDtLauncher;

internal sealed record LauncherUpdateRecovery(LauncherUpdateSlot Slot, string ConfigHash, string? FailedReapply = null);

internal sealed partial class PortableLauncherUpdate
{
    internal PortableLauncherUpdate OtherProfile() => new(root, platform, profile == "general" ? "developer" : "general");

    internal static bool SameRelease(LauncherUpdateSlot left, LauncherUpdateSlot right) =>
        left.Origin == right.Origin && left.Version == right.Version;

    internal LauncherUpdateFailure? LatestRecoveryFailure(LauncherConfig config, LauncherUpdateState state,
        string runningVersion) => Version.TryParse(runningVersion, out var running)
        ? state.Failures?.LastOrDefault(failure => failure.Slot.Origin == Origin(config) &&
            Version.Parse(failure.Slot.Version) > running)
        : null;

    internal bool CanRollBackFailure(LauncherUpdateState state, LauncherUpdateFailure failure) =>
        state.Recovery is null && (state.Pending is null || state.Pending == failure.Slot) &&
        (state.Trial is null || state.Trial == failure.Slot && state.TrialAttempt == failure.Attempt) &&
        failure.Reason is "startup-timeout" or "candidate-exited" or "interrupted-trial" or "startup-verification-failed" &&
        IsUnconfirmedCandidate(state, failure.Slot) &&
        (state.Failures ?? []).Where(item => SameRelease(item.Slot, failure.Slot)).SequenceEqual([failure]);

    private static bool IsUnconfirmedCandidate(LauncherUpdateState state, LauncherUpdateSlot slot) =>
        (state.Active is null || !SameRelease(state.Active, slot) && Version.Parse(state.Active.Version) < Version.Parse(slot.Version)) &&
        (state.Previous is null || !SameRelease(state.Previous, slot));

    internal static LauncherUpdateRecovery RecoveryFor(LauncherUpdateSlot slot, string configPath) =>
        new(slot, Digest(OperatingSystem.IsWindows() ? Path.GetFullPath(configPath).ToUpperInvariant() : Path.GetFullPath(configPath)));

    // The caller holds the profile update and session leases. Leave the slot on disk for an explicit re-apply.
    internal void RollBackFailure(LauncherUpdateFailure failure, string configPath, CancellationToken token)
    {
        var state = ReadState();
        if (!CanRollBackFailure(state, failure)) throw new InvalidDataException("The launcher failure changed.");
        token.ThrowIfCancellationRequested();
        Save(state with
        {
            Pending = null, Trial = null, TrialAttempt = null,
            Failures = (state.Failures ?? []).Where(item => item != failure).ToArray(),
            Recovery = RecoveryFor(failure.Slot, configPath)
        });
        if (OperatingSystem.IsWindows()) RemoveFailureProofs(state, failure);
    }

    internal bool CanQueueRecovery(LauncherUpdateState state, LauncherUpdateRecovery receipt, string configPath) =>
        state.Recovery == receipt && receipt.ConfigHash == RecoveryFor(receipt.Slot, configPath).ConfigHash &&
        state.Pending is null && state.Trial is null && IsUnconfirmedCandidate(state, receipt.Slot) &&
        state.Failures?.Any(failure => SameRelease(failure.Slot, receipt.Slot)) != true;

    // The controller queues the candidate only once the previous process has exited and the leases are acquired.
    internal LauncherUpdateState QueueRecovery(LauncherUpdateRecovery receipt, string configPath, string attempt, CancellationToken token)
    {
        var state = ReadState();
        if (!CanQueueRecovery(state, receipt, configPath) || !Guid.TryParseExact(attempt, "N", out _))
            throw new InvalidDataException("The launcher recovery changed.");
        token.ThrowIfCancellationRequested();
        // Even a legacy bootstrap rejects an interrupted trial instead of applying it on the next launch.
        var queued = state with { Pending = receipt.Slot, Trial = receipt.Slot, TrialAttempt = attempt, Recovery = null };
        Save(queued);
        return queued;
    }

    [SupportedOSPlatform("windows")]
    private void RemoveFailureProofs(LauncherUpdateState before, LauncherUpdateFailure failure)
    {
        if (failure.Attempt is not { } attempt || ReferencesAttempt(before, attempt) ||
            before.Failures?.Count(item => item.Attempt == attempt) != 1) return;
        try
        {
            var other = OtherProfile();
            if (!other.TryLock(out var otherLease)) return;
            using (otherLease)
            {
                var otherState = other.ReadState();
                if (ReferencesAttempt(otherState, attempt) || otherState.TrialAttempt == attempt ||
                    otherState.Failures?.Any(item => item.Attempt == attempt) == true) return;
                foreach (var suffix in new[] { ".health", ".window", ".confirmed" })
                {
                    try
                    {
                        var path = HealthPath(attempt, suffix);
                        using var paths = BindWriteParent(path);
                        using var file = WindowsPathLease.OpenBoundFile(path, delete: true);
                        if (file.Length <= 4096 && JsonSerializer.Deserialize<LauncherUpdateHealth>(file, JsonFiles.Options) is
                            { Pid: > 0 } proof && proof.Attempt == attempt && proof.Slot == failure.Slot)
                            WindowsPathLease.DeleteVerifiedFile(file);
                    }
                    catch (Exception error) when (IsPathFailure(error) || error is JsonException) { }
                }
            }
        }
        catch (Exception error) when (IsPathFailure(error) || error is JsonException) { }
    }

    private static bool ReferencesAttempt(LauncherUpdateState state, string attempt) =>
        string.Equals(state.AcceptedAttempt, attempt, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(state.PreviousAcceptedAttempt, attempt, StringComparison.OrdinalIgnoreCase);
}
