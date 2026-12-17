using System.Runtime.Versioning;
using System.Text.Json;

namespace UeDtLauncher;

internal enum LauncherReapplyFailure { SlotVerification, RecommendationUnavailable, RecommendationChanged }

internal sealed record LauncherUpdateRecovery(LauncherUpdateSlot Slot, string ConfigHash, string? FailedReapply = null,
    LauncherReapplyFailure? FailedReapplyReason = null);

internal sealed partial class PortableLauncherUpdate
{
    internal const string ManualRecoveryHold = "manual-recovery-hold";
    internal PortableLauncherUpdate OtherProfile() => new(root, platform, profile == "general" ? "developer" : "general");

    internal static bool SameRelease(LauncherUpdateSlot left, LauncherUpdateSlot right) =>
        left.Origin == right.Origin && left.Version == right.Version;

    internal LauncherUpdateFailure? LatestRecoveryFailure(LauncherConfig config, LauncherUpdateState state,
        string runningVersion) => Version.TryParse(runningVersion, out var running)
        ? state.Failures?.Where(failure => failure.Reason != ManualRecoveryHold && failure.Slot.Origin == Origin(config) &&
            Version.Parse(failure.Slot.Version) > running).OrderBy(failure => Version.Parse(failure.Slot.Version)).LastOrDefault()
        : null;

    internal bool CanRollBackFailure(LauncherUpdateState state, LauncherUpdateFailure failure) =>
        (state.Recovery is not { } receipt || !SameRelease(receipt.Slot, failure.Slot)) &&
        (state.Pending is null || state.Pending == failure.Slot) &&
        (state.Trial is null || state.Trial == failure.Slot && state.TrialAttempt == failure.Attempt) &&
        IsStartupFailure(failure) &&
        IsUnconfirmedCandidate(state, failure.Slot) &&
        (state.Failures ?? []).Where(item => SameRelease(item.Slot, failure.Slot)).SequenceEqual([failure]);

    private static bool IsStartupFailure(LauncherUpdateFailure failure) =>
        failure.Reason is "startup-timeout" or "candidate-exited" or "interrupted-trial" or "startup-verification-failed";

    internal void ValidateFirstWindowsRecoveryState(LauncherConfig config, LauncherUpdateState state, Version running)
    {
        if (platform != "windows-x64" || profile != "general" || state.Active is not null || state.Previous is not null ||
            state.Pending is not null || state.Trial is not null || state.Failures is not { Length: > 0 } failures)
            throw new InvalidDataException("The base launcher requires a completed first-update failure.");

        var origin = Origin(config);
        if (failures.Any(failure => failure.Slot.Origin != origin || Version.Parse(failure.Slot.Version) <= running ||
                !(IsStartupFailure(failure) || failure.Reason == ManualRecoveryHold && failure.Attempt is null)) ||
            failures.Select(failure => failure.Slot.Version).Distinct(StringComparer.Ordinal).Count() != failures.Length ||
            state.Recovery is { } receipt &&
                !failures.Any(failure => failure is { Reason: ManualRecoveryHold } && failure.Slot == receipt.Slot))
            throw new InvalidDataException("The first-update failure history is inconsistent.");

        var rejectedDirectories = failures.Select(failure => SlotName(failure.Slot)).ToHashSet(StringComparer.Ordinal);
        var knownProofs = failures.Where(failure => failure.Attempt is { } attempt && HasConfirmation(failure.Slot, attempt))
            .Select(failure => failure.Attempt + ".confirmed").ToHashSet(StringComparer.Ordinal);
        // Publishing leaves the transfer-cache directory even when its candidate has moved into a slot.
        if (HasUpdateEntries(Staging, path => Path.GetFileName(path) != "transfer-windows-x64-general" ||
                !Directory.Exists(path) || HasUpdateEntries(path)) ||
            HasUpdateEntries(PathFor(VersionsDirectory), path => !rejectedDirectories.Contains(Path.GetFileName(path))) ||
            HasUpdateEntries(StateDirectory, path => Path.GetExtension(path).Equals(".confirmed", StringComparison.OrdinalIgnoreCase) &&
                !knownProofs.Contains(Path.GetFileName(path))))
            throw new InvalidDataException("The first-update failure has unrelated slot or preparation files.");
    }

    private static bool IsUnconfirmedCandidate(LauncherUpdateState state, LauncherUpdateSlot slot) =>
        (state.Active is null || !SameRelease(state.Active, slot) && Version.Parse(state.Active.Version) < Version.Parse(slot.Version)) &&
        (state.Previous is null || !SameRelease(state.Previous, slot));

    internal static LauncherUpdateRecovery RecoveryFor(LauncherUpdateSlot slot, string configPath) =>
        new(slot, Digest(OperatingSystem.IsWindows() ? Path.GetFullPath(configPath).ToUpperInvariant() : Path.GetFullPath(configPath)));

    internal static string RecoveryBinding(LauncherUpdateRecovery receipt) => Digest(JsonSerializer.Serialize(receipt, JsonFiles.Options));

    // The controller holds the update lease and has chosen to fall back to the confirmed active slot.
    internal void RecordFailedReapply(LauncherUpdateState state, LauncherUpdateRecovery receipt, string attempt,
        LauncherReapplyFailure reason) => Save(state with { Recovery = receipt with { FailedReapply = attempt, FailedReapplyReason = reason } });

    internal LauncherUpdateState ReadRecoveryState() => ReadRecoveryState(out _);

    private LauncherUpdateState ReadRecoveryState(out string? original)
    {
        string? snapshot = null;
        var state = ReadState((_, maximum) =>
        {
            snapshot = ReadBounded(StatePath, maximum);
            using var document = JsonDocument.Parse(snapshot);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.Number ||
                !schema.TryGetInt32(out var version) || version != 1)
                throw new InvalidDataException("Launcher recovery state has no supported schema.");
            RejectDuplicateRecoveryProperties(document.RootElement);
            return snapshot;
        });
        original = snapshot;
        return state;
    }

    private static void RejectDuplicateRecoveryProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray()) RejectDuplicateRecoveryProperties(item);
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in element.EnumerateObject())
            {
                if (!fields.Add(field.Name)) throw new InvalidDataException("Launcher recovery state has duplicate fields.");
                RejectDuplicateRecoveryProperties(field.Value);
            }
        }
    }

    // The caller holds the profile update and session leases. Leave the slot on disk for an explicit re-apply.
    internal string RollBackFailure(LauncherUpdateFailure failure, string configPath, CancellationToken token,
        bool legacyFirstUpdate = false)
    {
        var state = ReadRecoveryState(out var original);
        if (!CanRollBackFailure(state, failure)) throw new InvalidDataException("The launcher failure changed.");
        if (legacyFirstUpdate && (state.Pending is not null || state.Trial is not null || state.Recovery is not null ||
            state.Active is { } active && Version.Parse(active.Version) >= new Version(1, 2, 4) ||
            failure.Slot.Version != "1.2.4"))
            throw new InvalidDataException("The launcher state is not a first update from a legacy version.");
        var failures = (state.Failures ?? []).Where(item => item != failure).ToList();
        // Legacy bootstraps keep failure entries when they publish a new snapshot.
        // Keep an automatic-retry hold in that compatible field even if the receipt is lost.
        if (!legacyFirstUpdate)
        {
            if (state.Recovery is { } previous && !failures.Any(item => SameRelease(item.Slot, previous.Slot)))
                failures.Add(new(previous.Slot, ManualRecoveryHold));
            failures.Add(new(failure.Slot, ManualRecoveryHold));
        }
        if (failures.Count > 1024 || original is null) throw new InvalidDataException("The launcher recovery history is full.");
        token.ThrowIfCancellationRequested();
        var backupName = profile + "." + Guid.NewGuid().ToString("N") + ".undo.bak";
        var backup = PathFor("launcher-update-state", backupName);
        using (var guard = BindWriteParent(backup))
        using (var output = CreateUpdateFile(backup))
        {
            output.Write(System.Text.Encoding.UTF8.GetBytes(original));
            output.Flush(flushToDisk: true);
        }
        token.ThrowIfCancellationRequested();
        Save(state with
        {
            Pending = null, Trial = null, TrialAttempt = null,
            Failures = failures.ToArray(),
            Recovery = legacyFirstUpdate ? null : RecoveryFor(failure.Slot, configPath)
        });
        if (OperatingSystem.IsWindows()) RemoveFailureProofs(state, failure);
        return backupName;
    }

    internal bool CanQueueRecovery(LauncherUpdateState state, LauncherUpdateRecovery receipt, string configPath) =>
        state.Recovery == receipt && receipt.ConfigHash == RecoveryFor(receipt.Slot, configPath).ConfigHash &&
        state.Pending is null && state.Trial is null && IsUnconfirmedCandidate(state, receipt.Slot) &&
        state.Failures?.Any(failure => (failure.Reason != ManualRecoveryHold && failure.Slot.Origin == receipt.Slot.Origin &&
            Version.Parse(failure.Slot.Version) >= Version.Parse(receipt.Slot.Version)) ||
            (failure.Reason == ManualRecoveryHold && SameRelease(failure.Slot, receipt.Slot) && failure.Slot != receipt.Slot)) != true;

    // The controller queues the candidate only once the previous process has exited and the leases are acquired.
    internal LauncherUpdateState QueueRecovery(LauncherUpdateRecovery receipt, string configPath, string attempt, CancellationToken token)
    {
        var state = ReadRecoveryState();
        if (!CanQueueRecovery(state, receipt, configPath) || !Guid.TryParseExact(attempt, "N", out _))
            throw new InvalidDataException("The launcher recovery changed.");
        token.ThrowIfCancellationRequested();
        // Even a legacy bootstrap rejects an interrupted trial instead of applying it on the next launch.
        var queued = state with { Pending = receipt.Slot, Trial = receipt.Slot, TrialAttempt = attempt, Recovery = null,
            Failures = state.Failures?.Where(failure => failure.Slot != receipt.Slot || failure.Reason != ManualRecoveryHold).ToArray() };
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
