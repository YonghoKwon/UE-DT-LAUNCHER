using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

internal sealed class LauncherVersionNotListedException(string version)
    : IOException("The running launcher version is absent from its authorized track.")
{
    public string Version { get; } = version;
}

internal sealed record LauncherPayloadBuild(string Version, string Commit, string General, string Developer);
internal sealed record LauncherUpdateSlot(string Version, string ManifestHash, string Origin);
internal sealed class LauncherUninstallSlotReadException(string path, Exception cause) : IOException(path, cause)
{
    internal string Path { get; } = path;
}
internal sealed record LauncherUpdateFailure(LauncherUpdateSlot Slot, string Reason, string? Attempt = null);
internal sealed record LauncherUpdateHealth(string Attempt, LauncherUpdateSlot Slot, int Pid);
internal enum LauncherUpdateReason
{
    Ineligible, Configuration, ProtectedPath, UpdateLock, UpdateBusy, StateRead, TrialInProgress,
    FailureHistoryFull, CatalogRequest, CatalogAuthentication, CatalogPolicy, CatalogFreshness,
    NoRecommendation, InvalidVersion, UpToDate, Fallback, CandidateRejected, ManifestUrl, ManifestRequest,
    ManifestVerification, CandidateAuthentication, StorageLock, StorageBusy, StorageInventory, StorageLimit, Download,
    PayloadVerification, SlotPublish, StateWrite, Ready, Cancelled, Timeout, DiskFull, DiskSpaceUnknown, SlotInventoryFallback
}
internal sealed class LauncherUpdateSlotInventoryException() : IOException("Launcher slot inventory changed.");

internal sealed class LauncherUpdateStorageLimitException : IOException
{
    internal LauncherUpdateStorageLimitException() : base("Launcher update store limit reached.") { }
}
internal sealed class LauncherUpdatePathException(string item, string? path, Exception cause, string? updateDirectory = null)
    : IOException("Launcher update path could not be validated.", cause)
{
    internal string Item { get; } = item;
    internal string? Path { get; } = path;
    internal string? UpdateDirectory { get; } = updateDirectory;
    internal LauncherUpdateFolderFailure[]? UpdateFolders { get; init; }
}
internal sealed class LauncherUpdateDirectoryAccessException(LauncherUpdateDirectoryAccess detail, Exception cause,
    LauncherUpdateFolderFailure folder)
    : UnauthorizedAccessException("Launcher update directory access is unsafe or unavailable.", cause)
{
    internal LauncherUpdateDirectoryAccess Detail { get; } = detail;
    internal LauncherUpdateFolderFailure Folder { get; } = folder;
}

internal sealed record LauncherUpdateState(int Schema = 1, LauncherUpdateSlot? Active = null,
    LauncherUpdateSlot? Previous = null, LauncherUpdateSlot? Pending = null, LauncherUpdateSlot? Trial = null,
    LauncherUpdateFailure[]? Failures = null, string? AcceptedAttempt = null, bool StorageLimited = false,
    string? StorageLimitedVersion = null, string? PreviousAcceptedAttempt = null,
    string? TrialAttempt = null, LauncherUpdateRecovery? Recovery = null);

internal sealed partial class PortableLauncherUpdate(string root, string platform, string profile)
{
    internal const string Project = "ue-dt-launcher";
    internal const string VersionsDirectory = "launcher-versions";
    internal const string ShortcutIncompatibleReason = "shortcut-activation-incompatible";
    internal const string ReadyNotice = "런처 업데이트 준비됨 — 완전 종료 후 다시 열면 적용";
    private const string BuildFile = "launcher-build.json";
    private const long MaxBinaryBytes = 512 * 1024 * 1024;
    internal const long MaxUpdateStoreBytes = 4L * 1024 * 1024 * 1024;
    private readonly string _owner = RuntimeIdentities.Current().Owner;
    private readonly HashSet<(string Origin, string Version)> _authenticationFailedCandidates = [];
    private string StateDirectory => PathFor("launcher-update-state");
    private string StatePath => PathFor("launcher-update-state", profile + ".json");
    private string Staging => PathFor("staging", "launcher");
    private string General => platform == "windows-x64" ? "UeDtLauncher.exe" : "UeDtLauncher";
    private string Developer => platform == "windows-x64" ? "UeDtLauncher.Developer.exe" : "UeDtLauncher.Developer";
    internal string ExecutableName => profile == "developer" ? Developer : General;
    internal string? Notice
    {
        get
        {
            var state = ReadState();
            if (state.StorageLimited) return "런처 업데이트 저장 한도(4 GiB) 도달 — 관리자에게 이전 슬롯 정리 요청";
            if (state.Pending is not null) return ReadyNotice;
            var failure = state.Failures?.LastOrDefault(failure => failure.Reason != ManualRecoveryHold &&
                (state.Active is null || Version.Parse(failure.Slot.Version) > Version.Parse(state.Active.Version)));
            return failure is null ? null : FailureNotice(failure);
        }
    }

    internal static string FailureNotice(LauncherUpdateFailure failure)
    {
        if (failure.Reason == ShortcutIncompatibleReason)
            return $"런처 {failure.Slot.Version} 업데이트가 바로가기 시작과 호환되지 않습니다. 관리자에게 호환되는 새 버전 게시를 요청하세요.";

        var reason = failure.Reason switch
        {
            "candidate-exited" => "새 버전이 시작 중 종료됨",
            "startup-timeout" => "새 버전 시작 시간 초과",
            "interrupted-trial" => "새 버전 교체가 중단됨",
            "startup-acknowledgement-failed" => "새 버전의 세션 인수 확인 실패",
            _ => "새 버전 또는 시작 확인을 검증할 수 없음"
        };
        return $"런처 {failure.Slot.Version} 업데이트 실패 ({reason}) — 이전 정상 버전으로 실행";
    }

    internal static bool Eligible(LauncherConfig config) => config.DeploymentMode == "portable" &&
        config.SchemaVersion >= 2 && config.RequireSignedManifests && config.Security.EnforceCatalogFreshness &&
        config.Security.AuthenticationMode is "bearer" or "request-signature-v1" &&
        !string.IsNullOrWhiteSpace(config.Security.CredentialName) &&
        !string.IsNullOrWhiteSpace(config.DistributionServerUrl);

    internal LauncherUpdateState ReadState(Func<string, long, string>? uninstallReader = null)
    {
        var path = uninstallReader is null ? StatePath : Path.Combine(root, "launcher-update-state", profile + ".json");
        if (!File.Exists(path)) return new();
        var state = JsonSerializer.Deserialize<LauncherUpdateState>((uninstallReader ?? ReadBounded)(path, 1024 * 1024), JsonFiles.Options);
        if (state is not { Schema: 1 } || state.Failures is { Length: > 1024 } ||
            state.Failures?.Any(failure => failure?.Slot is null || string.IsNullOrWhiteSpace(failure.Reason) ||
                failure.Attempt is not null && !Guid.TryParseExact(failure.Attempt, "N", out _)) == true)
            throw new InvalidDataException("Launcher update state is invalid.");
        foreach (var slot in new[] { state.Active, state.Previous, state.Pending, state.Trial, state.Recovery?.Slot }
                     .Concat((state.Failures ?? []).Select(failure => failure.Slot)).OfType<LauncherUpdateSlot>())
            ValidateSlot(slot);
        if (state.Trial is not null && state.Trial != state.Pending ||
            state.TrialAttempt is not null && (state.Trial is null || !Guid.TryParseExact(state.TrialAttempt, "N", out _)) ||
            state.Recovery is { } recovery && (recovery.Slot is null || recovery.ConfigHash is null ||
                !Regex.IsMatch(recovery.ConfigHash, "\\A[a-f0-9]{64}\\z") ||
                recovery.FailedReapply is not null && !Guid.TryParseExact(recovery.FailedReapply, "N", out _) ||
                recovery.FailedReapplyReason is { } reason && (recovery.FailedReapply is null || !Enum.IsDefined(reason))) ||
            state.AcceptedAttempt is not null && (state.Active is null || !Guid.TryParseExact(state.AcceptedAttempt, "N", out _)) ||
            state.PreviousAcceptedAttempt is not null && (state.Previous is null || !Guid.TryParseExact(state.PreviousAcceptedAttempt, "N", out _)))
            throw new InvalidDataException("Launcher trial does not match pending.");
        return state;
    }

    internal bool HasNoSlotHistory() => !HasUpdateEntries(PathFor(VersionsDirectory)) && !HasUpdateEntries(Staging) &&
        !HasUpdateEntries(StateDirectory, path => !IsSlotIndependentEntry(Path.GetFileName(path))) &&
        !UpdatePathExists(StatePath);

    internal async Task<bool> VerifyFirstPendingSlotAsync(LauncherConfig config, LauncherUpdateState state,
        CancellationToken token)
    {
        if (state.Pending is not { } pending || state.Active is not null || state.Trial is not null ||
            state.Previous is not null || state.Recovery is not null || state.Failures is { Length: > 0 } ||
            HasUpdateEntries(StateDirectory, path => Path.GetExtension(path).Equals(".confirmed", StringComparison.OrdinalIgnoreCase)))
            return false;
        await VerifySlotAsync(config, pending, token).ConfigureAwait(false);
        return true;
    }

    internal async Task<bool> VerifyFirstFailedLinuxUpdateAsync(LauncherConfig config, LauncherUpdateState state,
        CancellationToken token)
    {
        if (platform != "linux-x64" || state.Active is not null || state.Previous is not null ||
            state.Pending is not null || state.Trial is not null || state.Recovery is not null ||
            state.Failures is not { Length: > 0 } failures ||
            failures.Any(failure => failure.Reason is not
                ("candidate-exited" or "startup-timeout" or "interrupted-trial" or "startup-verification-failed")) ||
            HasUpdateEntries(StateDirectory, path => Path.GetExtension(path).Equals(".confirmed", StringComparison.OrdinalIgnoreCase)))
            return false;

        var rejectedDirectories = failures.Select(failure => SlotName(failure.Slot)).ToHashSet(StringComparer.Ordinal);
        if (HasUpdateEntries(PathFor(VersionsDirectory), path => !rejectedDirectories.Contains(Path.GetFileName(path))))
            return false;
        foreach (var failure in failures)
            await VerifySlotAsync(config, failure.Slot, token).ConfigureAwait(false);
        return true;
    }

    private bool IsSlotIndependentEntry(string name)
    {
        if (name is "general.lock" or "general.session.lock" or "developer.lock" or "developer.session.lock" or "storage.lock")
            return !Directory.Exists(PathFor("launcher-update-state", name));
        if (name is not ("general" or "developer")) return false;
        var directory = PathFor("launcher-update-state", name);
        return Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).All(path =>
            (Path.GetFileName(path) is "catalog-trust.json" or "catalog-trust.lock") &&
            !Directory.Exists(PathFor("launcher-update-state", name, Path.GetFileName(path))));
    }

    private static bool HasUpdateEntries(string path, Func<string, bool>? relevant = null)
    {
        if (!UpdatePathExists(path)) return false;
        return Directory.EnumerateFileSystemEntries(path).Any(relevant ?? (_ => true));
    }

    private static bool UpdatePathExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal void Save(LauncherUpdateState state)
    {
        var path = StatePath;
        using var guard = BindWriteParent(path);
        RuntimeStatePersistence.WriteSnapshot(path, state);
    }

    internal LauncherUpdateState Reject(LauncherUpdateState state, LauncherUpdateSlot slot, string reason, string? attempt = null)
    {
        var failures = state.Failures ?? [];
        if (!failures.Any(failure => failure.Slot == slot))
            failures = failures.Append(new(slot, reason, attempt)).ToArray();
        var rejected = state with
        {
            Pending = state.Pending == slot ? null : state.Pending,
            Trial = state.Trial == slot ? null : state.Trial,
            TrialAttempt = state.Trial == slot ? null : state.TrialAttempt,
            Failures = failures
        };
        Save(rejected);
        return rejected;
    }

    internal sealed record AutoApplyReceipt(string ConfigPath, string Shortcut, int Pid, string CreationId,
        bool Dispatched = false, string? RestartId = null, bool OpenWindow = false, RuntimePayloadStart? Dispatcher = null);

    internal LauncherUpdateSlot? AutoApplyPending(LauncherUpdateState state, string? manualConfigPath = null)
    {
        if (state.Trial is not null || state.Pending is not { } pending ||
            state.Failures?.Any(failure => failure.Slot == pending) == true)
            return null;
        if (!File.Exists(AutoApplyPath(pending))) return pending;
        return manualConfigPath is not null && CanRetryDispatched(pending, manualConfigPath) ? pending : null;
    }

    // Reservation and dispatch are performed under the update lock. Keep a
    // durable receipt throughout replacement so automatic apply stays blocked.
    internal void RecordAutoApply(LauncherUpdateSlot slot, AutoApplyReceipt receipt)
    {
        var path = AutoApplyPath(slot);
        using var guard = BindWriteParent(path);
        if (File.Exists(path))
        {
            if (!receipt.OpenWindow || !CanRetryDispatched(slot, receipt.ConfigPath))
                throw new IOException("A launcher restart has already been requested.");
            RuntimeStatePersistence.WriteSnapshot(path, receipt);
            return;
        }
        if (Directory.EnumerateFiles(StateDirectory, profile + "-*.auto-apply.json").Take(1024).Count() >= 1024)
            throw new IOException("Launcher automatic update attempt history is full.");
        RuntimeStatePersistence.Write(path, receipt, overwrite: false);
    }

    private bool CanRetryDispatched(LauncherUpdateSlot slot, string configPath) =>
        ReadAutoApply(slot) is { Dispatched: true, Dispatcher: { } dispatcher } receipt &&
        SafePath.FileSystemComparer.Equals(configPath, receipt.ConfigPath) &&
        RestartProcessHasExited(receipt.Pid, receipt.CreationId) &&
        RestartProcessHasExited(dispatcher.Pid, dispatcher.CreationId);

    private static bool RestartProcessHasExited(int pid, string? creationId)
    {
        if (pid <= 0 || string.IsNullOrEmpty(creationId)) return false;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return process.HasExited ||
                RuntimeIdentities.CapturePayloadStart(pid).CreationId is { } current && current != creationId;
        }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    internal AutoApplyReceipt? ReadAutoApply(LauncherUpdateSlot slot)
    {
        var path = AutoApplyPath(slot);
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<AutoApplyReceipt>(ReadBounded(path, 8192), JsonFiles.Options);
    }

    internal bool TryDispatchAutoApply(LauncherUpdateSlot slot, AutoApplyReceipt receipt, RuntimePayloadStart? dispatcher = null)
    {
        if (receipt.Dispatched || ReadAutoApply(slot) != receipt) return false;
        var path = AutoApplyPath(slot);
        using var guard = BindWriteParent(path);
        RuntimeStatePersistence.WriteSnapshot(path, receipt with { Dispatched = true, Dispatcher = dispatcher });
        return true;
    }

    private string AutoApplyPath(LauncherUpdateSlot slot) =>
        PathFor("launcher-update-state", profile + "-" + Digest(slot.Origin + "\0" + slot.ManifestHash) + ".auto-apply.json");

    internal bool TryLock(out SingleInstanceLock? lease)
    {
        using var guard = BindWriteParent(Path.Combine(StateDirectory, profile + ".lock"));
        CreateUpdateDirectory(StateDirectory);
        return SingleInstanceLock.TryAcquire(PathFor("launcher-update-state", profile + ".lock"), out lease,
            distinguishContention: true);
    }

    internal bool TrySession(out SingleInstanceLock? lease)
    {
        using var guard = BindWriteParent(Path.Combine(StateDirectory, profile + ".session.lock"));
        CreateUpdateDirectory(StateDirectory);
        return SingleInstanceLock.TryAcquire(PathFor("launcher-update-state", profile + ".session.lock"), out lease,
            distinguishContention: true);
    }

    internal void WriteHealth(string attempt, LauncherUpdateSlot slot)
    {
        WriteHealthSnapshot(HealthPath(attempt), new LauncherUpdateHealth(attempt, slot, Environment.ProcessId));
    }

    internal bool HasHealth(string attempt, LauncherUpdateSlot slot, int pid) =>
        JsonSerializer.Deserialize<LauncherUpdateHealth>(ReadBounded(HealthPath(attempt), 4096), JsonFiles.Options) ==
        new LauncherUpdateHealth(attempt, slot, pid);

    internal bool IsCommitted(string attempt, LauncherUpdateSlot slot)
    {
        var state = ReadState();
        return state.Active == slot && state.AcceptedAttempt == attempt && HasConfirmation(slot, attempt);
    }

    internal void ConfirmCandidate(LauncherUpdateSlot pending, string attempt, int pid)
    {
        var state = ReadState();
        if (state.Trial != pending || state.Pending != pending || state.TrialAttempt is { } recorded && recorded != attempt ||
            !HasHealth(attempt, pending, pid) ||
            (platform == "windows-x64" && !HasStartedWindow(attempt, pending, pid)))
            throw new InvalidDataException("Launcher candidate has no startup confirmation.");
        WriteHealthSnapshot(HealthPath(attempt, ".confirmed"), new LauncherUpdateHealth(attempt, pending, pid));
    }

    internal void Commit(LauncherUpdateSlot pending, string attempt)
    {
        var state = ReadState();
        if (state.Trial != pending || state.Pending != pending || state.TrialAttempt is { } recorded && recorded != attempt ||
            !HasConfirmation(pending, attempt))
            throw new InvalidDataException("Launcher candidate has no confirmed trial to publish.");
        Save(state with
        {
            Active = pending,
            Previous = state.Active,
            PreviousAcceptedAttempt = state.AcceptedAttempt,
            Pending = null,
            Trial = null,
            TrialAttempt = null,
            AcceptedAttempt = attempt,
            Recovery = state.Recovery is { Slot: var rolledBack } && rolledBack.Origin == pending.Origin &&
                Version.Parse(rolledBack.Version) <= Version.Parse(pending.Version) ? null : state.Recovery
        });
    }

    internal bool RejectCommitted(LauncherUpdateState previous, LauncherUpdateSlot candidate, string attempt, string reason)
    {
        var current = ReadState();
        if (current.Active != candidate || current.AcceptedAttempt != attempt) return false;
        Reject(current with { Active = previous.Active, Previous = previous.Previous, AcceptedAttempt = previous.AcceptedAttempt,
                PreviousAcceptedAttempt = previous.PreviousAcceptedAttempt, Recovery = previous.Recovery },
            candidate, reason, attempt);
        return true;
    }

    internal void WriteWindowStarted(string attempt, LauncherUpdateSlot slot) =>
        WriteHealthSnapshot(HealthPath(attempt, ".window"), new LauncherUpdateHealth(attempt, slot, Environment.ProcessId));

    private void WriteHealthSnapshot(string path, LauncherUpdateHealth value)
    {
        using var guard = BindWriteParent(path);
        RuntimeStatePersistence.WriteSnapshot(path, value);
    }

    internal bool HasStartedWindow(string attempt, LauncherUpdateSlot slot, int pid)
    {
        var path = HealthPath(attempt, ".window");
        return File.Exists(path) &&
            JsonSerializer.Deserialize<LauncherUpdateHealth>(ReadBounded(path, 4096), JsonFiles.Options) ==
            new LauncherUpdateHealth(attempt, slot, pid);
    }

    private bool HasConfirmation(LauncherUpdateSlot? slot, string? attempt)
    {
        if (slot is null || attempt is null) return false;
        try
        {
            var path = HealthPath(attempt, ".confirmed");
            if (!File.Exists(path)) return false;
            var proof = JsonSerializer.Deserialize<LauncherUpdateHealth>(ReadBounded(path, 4096), JsonFiles.Options);
            return proof is { Pid: > 0 } && proof.Attempt == attempt && proof.Slot == slot;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException)
        { return false; }
    }

    internal IEnumerable<LauncherUpdateSlot> ConfirmedSlots(LauncherUpdateState state)
    {
        if (state.Active is { } active && HasConfirmation(active, state.AcceptedAttempt)) yield return active;
        if (state.Previous is { } previous && HasConfirmation(previous, state.PreviousAcceptedAttempt)) yield return previous;
    }

    // The caller owns the same update lease that was released by the interrupted process.
    internal LauncherUpdateState RecoverStartupState()
    {
        var state = ReadState();
        if (state.Trial is { } abandoned) state = Reject(state, abandoned, "interrupted-trial", state.TrialAttempt);
        if (state.Active is not { } active || HasConfirmation(active, state.AcceptedAttempt)) return state;
        var hasPrevious = HasConfirmation(state.Previous, state.PreviousAcceptedAttempt);
        return Reject(state with
        {
            Active = hasPrevious ? state.Previous : null,
            AcceptedAttempt = hasPrevious ? state.PreviousAcceptedAttempt : null,
            Previous = null,
            PreviousAcceptedAttempt = null
        }, active, "interrupted-trial", state.AcceptedAttempt);
    }

    private string HealthPath(string attempt, string suffix = ".health")
    {
        if (!Guid.TryParseExact(attempt, "N", out _)) throw new ArgumentException("Invalid launcher attempt.", nameof(attempt));
        return PathFor("launcher-update-state", attempt + suffix);
    }

    internal async Task<LauncherUpdateReason> StageAsync(LauncherConfig config, string runningVersion, CancellationToken token,
        HttpClient? testClient = null, Action<LauncherUpdateReason>? onPhase = null, Action<int>? onProgress = null,
        string? configPath = null, Action<string>? beforeDirectoryPublish = null, Func<string, long?>? availableBytes = null,
        Action<LauncherUpdateSlot>? onReady = null, bool retryAuthentication = false)
    {
        token.ThrowIfCancellationRequested();
        if (!Eligible(config)) return LauncherUpdateReason.Ineligible;
        onPhase?.Invoke(LauncherUpdateReason.ProtectedPath);
        using var paths = BindProtectedPaths(config, configPath);
        onPhase?.Invoke(LauncherUpdateReason.UpdateLock);
        paths?.PinDirectory(StateDirectory, create: true);
        if (!TryLock(out var lease)) return LauncherUpdateReason.UpdateBusy;
        using (lease)
        {
            onPhase?.Invoke(LauncherUpdateReason.StateRead);
            var state = ReadState();
            if (state.Trial is not null) return LauncherUpdateReason.TrialInProgress;
            if (state.Failures is { Length: >= 1024 }) return LauncherUpdateReason.FailureHistoryFull;
            onPhase?.Invoke(LauncherUpdateReason.CatalogAuthentication);
            var retry = new DistributionReadRetry();
            using var ownedClient = testClient is null ? SecureHttpClientFactory.Create(config, retry) : null;
            var client = testClient ?? ownedClient!;
            var release = await RecommendedAsync(config, client, token, onPhase);
            if (state.StorageLimited && !string.Equals(release?.Version, state.StorageLimitedVersion, StringComparison.Ordinal))
            {
                onPhase?.Invoke(LauncherUpdateReason.StateWrite);
                state = state with { StorageLimited = false, StorageLimitedVersion = null };
                Save(state);
            }
            if (release is null) return LauncherUpdateReason.NoRecommendation;
            if (!Version.TryParse(release.Version, out var version) ||
                !Version.TryParse(runningVersion.Split('+', 2)[0], out var running)) return LauncherUpdateReason.InvalidVersion;
            if (version <= running || state.Active is not null && version <= Version.Parse(state.Active.Version))
            {
                var retainedOlderVersion = (state.Active is { } active && Version.Parse(active.Version) > running) ||
                    state.Failures?.Any(failure => failure.Slot.Origin == Origin(config) &&
                        Version.Parse(failure.Slot.Version) > running) == true;
                return retainedOlderVersion ? LauncherUpdateReason.Fallback : LauncherUpdateReason.UpToDate;
            }
            var origin = Origin(config);
            // A user rolled this candidate back. Only the explicit restart may queue it again.
            if (state.Recovery is { Slot: var rolledBack } && rolledBack.Origin == origin &&
                rolledBack.Version == release.Version) return LauncherUpdateReason.CandidateRejected;
            if (state.Failures?.Any(failure => failure.Slot.Version == release.Version &&
                failure.Slot.Origin == origin) == true) return LauncherUpdateReason.CandidateRejected;
            var candidate = (origin, release.Version);
            if (!retryAuthentication && _authenticationFailedCandidates.Contains(candidate))
                return LauncherUpdateReason.CandidateAuthentication;
            LauncherUpdateSlot? manifestSlot = null;
            string json;
            string signature;
            LauncherManifest manifest;
            try
            {
                (json, signature, manifest) = await ReadReleaseAsync(config, client, release, token, onPhase,
                    read => manifestSlot = new(release.Version, Digest(read), origin));
            }
            catch (Exception error) when (IsTransferAuthenticationFailure(error))
            {
                _authenticationFailedCandidates.Add(candidate);
                throw;
            }
            catch (Exception error) when (manifestSlot is not null && IsManifestIntegrityFailure(error))
            {
                token.ThrowIfCancellationRequested();
                Reject(state, manifestSlot, "manifest-verification");
                throw;
            }
            var slot = manifestSlot!;
            if (state.Pending == slot)
            {
                onPhase?.Invoke(LauncherUpdateReason.PayloadVerification);
                await VerifyStagedCandidateAsync(config, state, slot, token);
                _authenticationFailedCandidates.Remove(candidate);
                onReady?.Invoke(slot);
                return LauncherUpdateReason.Ready;
            }

            onPhase?.Invoke(LauncherUpdateReason.StorageLock);
            using var storage = SingleInstanceLock.TryAcquire(PathFor("launcher-update-state", "storage.lock"), out var storageLease,
                distinguishContention: true)
                ? storageLease : null;
            if (storage is null) return LauncherUpdateReason.StorageBusy;
            onPhase?.Invoke(LauncherUpdateReason.StorageInventory);
            var published = SlotDirectory(slot);
            if (!Directory.Exists(published))
            {
                RecoverInterruptedDownloads();
                var cacheName = "transfer-" + platform + "-" + profile;
                var attemptName = ResumeCache.Digest(slot.Origin + "\0" + slot.ManifestHash);
                var cache = PathFor("staging", "launcher", cacheName);
                var attempt = PathFor("staging", "launcher", cacheName, attemptName);
                paths?.PinDirectory(cache, create: true);
                CreateUpdateDirectory(cache);
                PruneTransferCache(paths, cacheName, attemptName);
                paths?.PinDirectory(attempt, create: true);
                CreateUpdateDirectory(attempt);
                var attemptIdentity = paths is null ? (WindowsPathLease.FileIdentity?)null : WindowsPathLease.ReadDirectoryIdentity(attempt);
                var slotParent = Path.GetDirectoryName(published)!;
                CheckTransferVolume(attempt, attemptIdentity, Directory.Exists(slotParent) ? slotParent : root);
                string FilePath(string name) => PathFor("staging", "launcher", cacheName, attemptName, name);
                // A previous process may have stopped between writing the metadata and publishing.
                File.Delete(FilePath("manifest.json"));
                File.Delete(FilePath("manifest.sig"));
                var bytes = manifest.Files.Sum(file => file.Size - CachedLength(FilePath(file.Path), file.Size)) +
                    Encoding.UTF8.GetByteCount(json) + Encoding.UTF8.GetByteCount(signature);
                try { CheckStoreBudget(bytes); }
                catch (LauncherUpdateStorageLimitException)
                {
                    onPhase?.Invoke(LauncherUpdateReason.StateWrite);
                    if (!state.StorageLimited) Save(state with { StorageLimited = true, StorageLimitedVersion = slot.Version });
                    return LauncherUpdateReason.StorageLimit;
                }
                if (TransferSpaceFailure(attempt, bytes, availableBytes) is { } spaceFailure) return spaceFailure;
                try
                {
                    onPhase?.Invoke(LauncherUpdateReason.Download);
                    onProgress?.Invoke(0);
                    var payloadBytes = manifest.Files.Sum(file => file.Size);
                    long received = 0;
                    var shown = 0;
                    void ReportBytes(long count)
                    {
                        var percent = (int)((received + count) * 100 / payloadBytes);
                        if (percent <= shown) return;
                        shown = percent;
                        onProgress?.Invoke(percent);
                    }
                    foreach (var file in manifest.Files)
                    {
                        paths?.PinDirectory(attempt);
                        await DownloadAsync(config, client, testClient is null ? null : retry, manifest, file,
                            FilePath(file.Path), FilePath(file.Path + ValidatorSuffix), token, onPhase,
                            onProgress is null ? null : ReportBytes, availableBytes);
                        received += file.Size;
                        retry.FileCompleted();
                    }
                    foreach (var file in manifest.Files) File.Delete(FilePath(file.Path + ValidatorSuffix));
                    onPhase?.Invoke(LauncherUpdateReason.SlotPublish);
                    paths?.PinDirectory(attempt);
                    await WriteTextAsync(Path.Combine(attempt, "manifest.json"), json, token);
                    await WriteTextAsync(Path.Combine(attempt, "manifest.sig"), signature, token);
                    onPhase?.Invoke(LauncherUpdateReason.PayloadVerification);
                    VerifySlotFiles(attempt);
                    ReadBuild(attempt, slot);
                    token.ThrowIfCancellationRequested();
                    onPhase?.Invoke(LauncherUpdateReason.SlotPublish);
                    paths?.PinDirectory(slotParent, create: true);
                    CreateUpdateDirectory(slotParent);
                    CheckTransferVolume(attempt, attemptIdentity, slotParent);
                    if (OperatingSystem.IsLinux()) RuntimeStatePersistence.FlushLinuxDirectory(attempt);
                    // Bind the staged directory before publication so a substituted path is
                    // rejected independently of whether the destination already exists.
                    using var source = paths?.OpenDirectoryForMutation(attempt, attemptIdentity!.Value,
                        () => beforeDirectoryPublish?.Invoke(attempt));
                    try
                    {
                        if (source is null) Directory.Move(attempt, published);
                        else paths!.RenameIntoPinnedDirectory(source, published);
                    }
                    catch (IOException) when (Directory.Exists(published)) { }
                    if (OperatingSystem.IsLinux())
                    {
                        RuntimeStatePersistence.FlushLinuxDirectory(slotParent);
                        RuntimeStatePersistence.FlushLinuxDirectory(root);
                    }
                }
                catch (Exception error) when (IsTransferAuthenticationFailure(error))
                {
                    _authenticationFailedCandidates.Add(candidate);
                    throw;
                }
                catch (Exception error) when (IsManifestIntegrityFailure(error) || error is LauncherUpdateSlotInventoryException)
                {
                    token.ThrowIfCancellationRequested();
                    Reject(state, slot, "payload-verification");
                    try { DeleteTransfer(paths, cacheName, attemptName, attemptIdentity); }
                    catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
                    throw;
                }
            }
            onPhase?.Invoke(LauncherUpdateReason.PayloadVerification);
            await VerifyStagedCandidateAsync(config, state, slot, token);
            token.ThrowIfCancellationRequested();
            onPhase?.Invoke(LauncherUpdateReason.StateWrite);
            Save(state with { Pending = slot, StorageLimited = false, StorageLimitedVersion = null });
            _authenticationFailedCandidates.Remove(candidate);
            onReady?.Invoke(slot);
            return LauncherUpdateReason.Ready;
        }
    }

    internal async Task<bool> AuthorizeAsync(LauncherConfig config, LauncherUpdateSlot slot, CancellationToken token,
        HttpClient? testClient = null)
    {
        using var ownedClient = testClient is null ? SecureHttpClientFactory.Create(config) : null;
        var client = testClient ?? ownedClient!;
        var recommendation = await RecommendedAsync(config, client, token);
        if (recommendation?.Version != slot.Version || Origin(config) != slot.Origin) return false;
        var (json, _, _) = await ReadReleaseAsync(config, client, recommendation, token);
        return Digest(json) == slot.ManifestHash;
    }

    internal async Task<LauncherPayloadBuild> VerifySlotAsync(LauncherConfig config, LauncherUpdateSlot slot, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Origin(config) != slot.Origin) throw new InvalidDataException("Launcher slot origin changed.");
        var directory = SlotDirectory(slot);
        VerifySlotFiles(directory);
        var json = ReadBounded(Path.Combine(directory, "manifest.json"), config.Security.MaxManifestBytes);
        var signature = ReadBounded(Path.Combine(directory, "manifest.sig"), config.Security.MaxSignatureBytes);
        if (Digest(json) != slot.ManifestHash || !await VerifyManifestSignatureAsync(config, json, signature, token).ConfigureAwait(false))
            throw new CryptographicException("Launcher slot signature was not verified.");
        return await VerifySlotInventoryAsync(slot, directory, json, token).ConfigureAwait(false);
    }

    // Removal can resume after a verified payload file has already been unlinked.
    // The signed inventory remains until removal of the payload is complete.
    internal async Task<(LauncherManifest Manifest, string SignatureSha256)> ReadUninstallSlotManifestAsync(LauncherConfig config, LauncherUpdateSlot slot,
        CancellationToken token, Func<string, long, string>? uninstallReader = null)
    {
        if (Origin(config) != slot.Origin) throw new InvalidDataException("Launcher slot origin changed.");
        var manifest = ReadRemovalDocument("manifest.json", config.Security.MaxManifestBytes);
        var signature = ReadRemovalDocument("manifest.sig", config.Security.MaxSignatureBytes);
        if (Digest(manifest) != slot.ManifestHash || !await VerifyManifestSignatureAsync(config, manifest, signature, token).ConfigureAwait(false))
            throw new CryptographicException("Launcher slot signature was not verified.");
        return (ParseManifest(manifest, slot.Version), Digest(signature));

        string ReadRemovalDocument(string name, long limit)
        {
            var path = uninstallReader is null ? PathFor(VersionsDirectory, SlotName(slot), name) :
                Path.Combine(root, VersionsDirectory, SlotName(slot), name);
            try { return (uninstallReader ?? ReadBounded)(path, limit); }
            catch (Exception error) when ((error is IOException or UnauthorizedAccessException) &&
                (error is not IOException io || !DeviceAuthenticationDiagnostics.IsMissing(io)))
            { throw new LauncherUninstallSlotReadException(path, error); }
        }
    }

    // Callers hold the profile update lock. Only a definitive integrity failure rejects the slot.
    internal async Task<LauncherPayloadBuild> VerifyStagedCandidateAsync(LauncherConfig config, LauncherUpdateState state,
        LauncherUpdateSlot slot, CancellationToken token)
    {
        try { return await VerifySlotAsync(config, slot, token).ConfigureAwait(false); }
        catch (Exception error) when (IsSlotIntegrityFailure(error))
        {
            token.ThrowIfCancellationRequested();
            Reject(state, slot, "payload-verification", state.Trial == slot ? state.TrialAttempt : null);
            throw;
        }
    }

    // The caller matched an already accepted record (or a verified parent dispatch).
    // Its manifest digest binds the signed inventory without requiring this CLI command to have a config.
    internal Task<LauncherPayloadBuild> VerifyRecordedInventoryAsync(LauncherUpdateSlot slot, CancellationToken token)
    {
        var directory = SlotDirectory(slot);
        VerifySlotFiles(directory);
        var json = ReadBounded(Path.Combine(directory, "manifest.json"), LauncherSecurityConfig.MaximumManifestBytes);
        var signature = ReadBounded(Path.Combine(directory, "manifest.sig"), 64 * 1024);
        if (Digest(json) != slot.ManifestHash || string.IsNullOrWhiteSpace(signature))
            throw new CryptographicException("Launcher slot does not match the accepted manifest.");
        return VerifySlotInventoryAsync(slot, directory, json, token);
    }

    private async Task<LauncherPayloadBuild> VerifySlotInventoryAsync(LauncherUpdateSlot slot, string directory, string json, CancellationToken token)
    {
        var manifest = ParseManifest(json, slot.Version);
        foreach (var file in manifest.Files)
        {
            var source = PathFor(VersionsDirectory, SlotName(slot), file.Path);
            using var input = File.OpenRead(source);
            if (!OperatingSystem.IsWindows() && file.Path != BuildFile &&
                (File.GetUnixFileMode(source) & UnixFileMode.UserExecute) == 0)
                throw new InvalidDataException("Launcher slot file is no longer executable.");
            if (input.Length != file.Size || !HashEquals(await SHA256.HashDataAsync(input, token).ConfigureAwait(false), file.Sha256))
                throw new CryptographicException("Launcher slot file hash was not verified.");
        }
        return ReadBuild(directory, slot);
    }

    private void VerifySlotFiles(string directory)
    {
        try
        {
            var expected = new HashSet<string>([General, Developer, BuildFile, "manifest.json", "manifest.sig"], StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFileSystemEntries(directory))
            {
                if (!expected.Remove(Path.GetFileName(file)) ||
                    (File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw new LauncherUpdateSlotInventoryException();
            }
            if (expected.Count != 0)
                throw new LauncherUpdateSlotInventoryException();
        }
        catch (IOException error) when (DeviceAuthenticationDiagnostics.IsMissing(error))
        { throw new LauncherUpdateSlotInventoryException(); }
    }

    internal string Executable(LauncherUpdateSlot slot) => PathFor(VersionsDirectory, SlotName(slot), ExecutableName);

    internal string UninstallSlotExecutable(LauncherUpdateSlot slot) => Path.Combine(root, VersionsDirectory, SlotName(slot), ExecutableName);

    // Caller owns the shared storage lease. A staged transfer cannot race another edition here.
    internal void RecoverInterruptedDownloads()
    {
        using var paths = OperatingSystem.IsWindows() ? new WindowsPathLease() : null;
        if (!Directory.Exists(Staging)) return;
        paths?.PinDirectory(Staging);
        foreach (var versionPath in Directory.EnumerateDirectories(Staging).Take(1024))
        {
            var version = Path.GetFileName(versionPath);
            if (!Version.TryParse(version, out _)) continue;
            var checkedVersion = PathFor("staging", "launcher", version);
            using var entries = OperatingSystem.IsWindows() ? new WindowsPathLease() : null;
            entries?.PinDirectory(checkedVersion);
            var versionIdentity = entries is null ? (WindowsPathLease.FileIdentity?)null : WindowsPathLease.ReadDirectoryIdentity(checkedVersion);
            foreach (var candidate in Directory.EnumerateDirectories(checkedVersion).Take(1024))
            {
                var attempt = Path.GetFileName(candidate);
                if (!Guid.TryParseExact(attempt, "N", out _)) continue;
                var checkedAttempt = PathFor("staging", "launcher", version, attempt);
                try
                {
                    entries?.PinDirectory(checkedAttempt);
                    var identity = entries is null ? (WindowsPathLease.FileIdentity?)null : WindowsPathLease.ReadDirectoryIdentity(checkedAttempt);
                    foreach (var name in new[] { General, Developer, BuildFile, "manifest.json", "manifest.sig" })
                        File.Delete(PathFor("staging", "launcher", version, attempt, name));
                    if (!Directory.EnumerateFileSystemEntries(checkedAttempt).Any())
                    {
                        DeleteUpdateDirectory(entries, checkedAttempt, identity);
                    }
                }
                catch (IOException) { /* Preserve a busy or linked record and account for it. */ }
                catch (UnauthorizedAccessException) { }
                finally { entries?.ReleaseDirectory(checkedAttempt); }
            }
            if (!Directory.EnumerateFileSystemEntries(checkedVersion).Any())
            {
                DeleteUpdateDirectory(entries, checkedVersion, versionIdentity);
            }
        }
    }

    internal void CheckStoreBudget(long requestedBytes)
    {
        var remaining = MaxUpdateStoreBytes - requestedBytes;
        var directories = new Queue<(string Path, int Depth)>();
        foreach (var path in new[] { Staging, PathFor(VersionsDirectory) })
            if (Directory.Exists(path)) directories.Enqueue((path, 0));
        var records = 0;
        while (directories.TryDequeue(out var directory))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory.Path))
            {
                var attributes = File.GetAttributes(path);
                if (++records > 8192 || directory.Depth > 3 || (attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Launcher update store inventory is invalid.");
                if ((attributes & FileAttributes.Directory) != 0) directories.Enqueue((path, directory.Depth + 1));
                else remaining -= new FileInfo(path).Length;
                if (remaining < 0) throw new LauncherUpdateStorageLimitException();
            }
        }
    }

    private async Task<DistributionRelease?> RecommendedAsync(LauncherConfig config, HttpClient client, CancellationToken token,
        Action<LauncherUpdateReason>? onPhase = null)
    {
        var releases = await ReadLauncherReleasesAsync(config, client, token, onPhase);
        return CatalogRecommendation.Find(CatalogRecommendation.ExplicitPolicy,
            releases.OrderByDescending(release => Version.TryParse(release.Version, out var parsed) ? parsed : new Version()),
            release => release.IsLatest);
    }

    private async Task<IEnumerable<DistributionRelease>> ReadLauncherReleasesAsync(LauncherConfig config, HttpClient client,
        CancellationToken token, Action<LauncherUpdateReason>? onPhase = null)
    {
        // Use updater-owned freshness state. Catalog checks for DT installations can run concurrently.
        config.InstallStatePath = PathFor("launcher-update-state", profile, "install-state.json");
        onPhase?.Invoke(LauncherUpdateReason.CatalogRequest);
        var catalog = await CatalogResolver.DownloadCatalogAsync(config, client, cancellationToken: token,
            onPhase: phase => onPhase?.Invoke(phase switch
            {
                CatalogReadPhase.Authenticate => LauncherUpdateReason.CatalogAuthentication,
                CatalogReadPhase.SelectionPolicy => LauncherUpdateReason.CatalogPolicy,
                _ => LauncherUpdateReason.CatalogFreshness
            }));
        if (!config.CatalogAuthenticated)
        {
            onPhase?.Invoke(LauncherUpdateReason.CatalogAuthentication);
            throw new CryptographicException("Launcher catalog did not authenticate an explicit promotion.");
        }
        onPhase?.Invoke(LauncherUpdateReason.CatalogPolicy);
        if (catalog.SelectionPolicy != CatalogRecommendation.ExplicitPolicy)
            throw new CryptographicException("Launcher catalog did not authenticate an explicit promotion.");
        var releases = catalog.Projects.SingleOrDefault(project => project.ProjectId == Project)?.Releases;
        return releases?.Where(release => release.Environment == "prod" && release.Channel == "stable" && release.Platform == platform &&
            release.AllowedClientProfiles.Contains(profile, StringComparer.Ordinal)) ?? [];
    }

    internal async Task<ManifestFile> ReadPublishedExecutableAsync(LauncherConfig config, string version, string commit,
        CancellationToken token, HttpClient? testClient = null)
    {
        using var ownedClient = testClient is null ? SecureHttpClientFactory.Create(config) : null;
        var client = testClient ?? ownedClient!;
        var releases = await ReadLauncherReleasesAsync(config, client, token);
        var matches = releases.Where(release => release.Version == version).Take(2).ToArray();
        // A signed catalog can omit specific versions under version-scoped grants.
        if (matches.Length == 0 && releases.Any())
            throw new LauncherVersionNotListedException(version);
        if (matches.Length != 1)
            throw new InvalidDataException("The running launcher version has no unique published release on its authorized track.");

        var (_, _, manifest) = await ReadReleaseAsync(config, client, matches[0], token);
        var descriptor = manifest.Files.Single(file => file.Path == BuildFile);
        var url = CheckedReleaseUrl(config, LauncherEngine.ResolveDownloadUri(config, manifest, descriptor).AbsoluteUri,
            version, "files/" + BuildFile);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        HttpFailures.EnsureSuccess(response);
        var bytes = await SecureHttpClientFactory.ReadBoundedBytesAsync(response, checked((int)descriptor.Size), token);
        if (bytes.Length != descriptor.Size || !HashEquals(SHA256.HashData(bytes.Span), descriptor.Sha256))
            throw new CryptographicException("The published launcher build descriptor hash was not verified.");
        var build = ValidateBuild(JsonSerializer.Deserialize<LauncherPayloadBuild>(bytes.Span, JsonFiles.Options), version);
        if (build.Commit != commit)
            throw new CryptographicException("The running launcher commit does not match the published release.");
        return manifest.Files.Single(file => file.Path == ExecutableName);
    }

    private async Task<(string Json, string Signature, LauncherManifest Manifest)> ReadReleaseAsync(
        LauncherConfig config, HttpClient client, DistributionRelease release, CancellationToken token,
        Action<LauncherUpdateReason>? onPhase = null, Action<string>? onManifestRead = null)
    {
        onPhase?.Invoke(LauncherUpdateReason.ManifestUrl);
        if (!Version.TryParse(release.Version, out _)) throw new InvalidDataException("Launcher version is invalid.");
        var manifestUrl = CheckedReleaseUrl(config, release.ManifestUrl, release.Version, "manifest.json");
        var signatureUrl = CheckedReleaseUrl(config, release.ManifestSignatureUrl, release.Version, "manifest.json.sig");
        onPhase?.Invoke(LauncherUpdateReason.ManifestRequest);
        var json = await SecureHttpClientFactory.GetBoundedStringAsync(client, manifestUrl, config.Security.MaxManifestBytes, token);
        onManifestRead?.Invoke(json);
        var signature = (await SecureHttpClientFactory.GetBoundedStringAsync(client, signatureUrl, config.Security.MaxSignatureBytes, token)).Trim();
        onPhase?.Invoke(LauncherUpdateReason.ManifestVerification);
        if (!await VerifyManifestSignatureAsync(config, json, signature, token))
            throw new CryptographicException("Launcher manifest was not signed.");
        return (json, signature, ParseManifest(json, release.Version));
    }

    internal static Task<bool> VerifyManifestSignatureAsync(LauncherConfig config, string json, string signature, CancellationToken token)
    {
        signature = signature.Trim();
        if (signature.StartsWith('{'))
        {
            using var document = JsonDocument.Parse(signature);
            var envelope = ReadSignatureFields(document.RootElement);
            if (!envelope.TryGetValue("schemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number ||
                !schema.TryGetInt32(out var version) || version != 2)
                throw new InvalidDataException("Launcher signature envelope schema was not recognized.");
            RequireSignatureFields(envelope, requireDigest: false);
            if (envelope.TryGetValue("acceptedSignatures", out var accepted))
            {
                if (accepted.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Launcher signature set was invalid.");
                foreach (var entry in accepted.EnumerateArray())
                    RequireSignatureFields(ReadSignatureFields(entry), requireDigest: true);
            }
        }
        return DetachedSignatureVerifier.VerifyDocumentAsync(json, signature,
            config.SchemaVersion >= 3 ? null : config.ManifestPublicKeyPath, config, token);
    }

    private static Dictionary<string, JsonElement> ReadSignatureFields(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Launcher signature entry was invalid.");
        var fields = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in element.EnumerateObject())
            if (!fields.TryAdd(property.Name, property.Value)) throw new InvalidDataException("Launcher signature has duplicate fields.");
        return fields;
    }

    private static void RequireSignatureFields(Dictionary<string, JsonElement> fields, bool requireDigest)
    {
        foreach (var required in new[] { "keyId", "algorithm", "signature" })
            if (!fields.TryGetValue(required, out var field) || field.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(field.GetString()))
                throw new InvalidDataException("Launcher signature is missing a required value.");
        if (fields.TryGetValue("payloadSha256", out var digest) && digest.ValueKind != JsonValueKind.Null || requireDigest)
        {
            if (digest.ValueKind != JsonValueKind.String || digest.GetString() is not { Length: 64 } hash || !hash.All(Uri.IsHexDigit))
                throw new InvalidDataException("Launcher signature payload digest was invalid.");
        }
    }

    private LauncherManifest ParseManifest(string json, string version)
    {
        var manifest = JsonSerializer.Deserialize<LauncherManifest>(json, JsonFiles.Options)
            ?? throw new InvalidDataException("Launcher manifest was empty.");
        if (manifest.Files is null || manifest.Files.Any(file => file is null))
            throw new InvalidDataException("Launcher manifest file inventory is missing.");
        try { LauncherEngine.ValidateManifest(manifest); }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        { throw new InvalidDataException("Launcher manifest file metadata is invalid.", error); }
        if (manifest.AppId != Project || manifest.Version != version || manifest.Channel != "stable" ||
            manifest.Platform != platform || manifest.EntryPoint != General || manifest.Files.Count != 3 ||
            !manifest.Files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal).SetEquals([General, Developer, BuildFile]) ||
            manifest.Files.Any(file => file.Size <= 0 || file.Size > (file.Path == BuildFile ? 4096 : MaxBinaryBytes)))
            throw new InvalidDataException("Launcher manifest does not match the launcher track or payload.");
        return manifest;
    }

    private static LauncherPayloadBuild ReadBuild(string directory, LauncherUpdateSlot slot)
        => ValidateBuild(JsonSerializer.Deserialize<LauncherPayloadBuild>(
            ReadBounded(Path.Combine(directory, BuildFile), 4096), JsonFiles.Options), slot.Version);

    private static LauncherPayloadBuild ValidateBuild(LauncherPayloadBuild? build, string version)
    {
        if (build is null || build.Version != version || build.Commit is null ||
            !Regex.IsMatch(build.Commit, "\\A[a-f0-9]{40}\\z") ||
            build.General != build.Version + "+" + build.Commit || build.Developer != build.General)
            throw new InvalidDataException("Launcher build descriptor is invalid.");
        return build;
    }

    private static void ValidateSlot(LauncherUpdateSlot slot)
    {
        if (!Version.TryParse(slot.Version, out _) || slot.ManifestHash is null ||
            !Regex.IsMatch(slot.ManifestHash, "\\A[a-f0-9]{64}\\z") || !Uri.TryCreate(slot.Origin, UriKind.Absolute, out _))
            throw new InvalidDataException("Launcher slot reference is invalid.");
    }

    private string SlotDirectory(LauncherUpdateSlot slot) => PathFor(VersionsDirectory, SlotName(slot));
    private static string SlotName(LauncherUpdateSlot slot)
    {
        ValidateSlot(slot);
        return slot.Version + "-" + slot.ManifestHash;
    }

    private static string Origin(LauncherConfig config) => new Uri(config.DistributionServerUrl!).GetLeftPart(UriPartial.Authority);

    private string CheckedReleaseUrl(LauncherConfig config, string? url, string version, string name)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.GetLeftPart(UriPartial.Authority) != Origin(config) ||
            uri.AbsolutePath != $"/releases/{Project}/prod/stable/{version}/{platform}/{name}" ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException("Launcher release URL is outside the distribution endpoint.");
        LauncherConfigValidator.ValidateUrl(config, uri, "launcher update");
        return uri.AbsoluteUri;
    }

    internal void CheckProtectedPaths(LauncherConfig config, string? configPath = null, bool reportFileCollisions = false)
    {
        if (OperatingSystem.IsWindows()) CheckWindowsUpdateFolders(reportFileCollisions);
        CheckPathSeparation(config, configPath, new[]
        {
            ("launcher-update-state", CheckUpdateDirectory("launcher-update-state")),
            ("staging/launcher", CheckUpdateDirectory("staging", "launcher")),
            (VersionsDirectory, CheckUpdateDirectory(VersionsDirectory))
        });
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal LauncherUpdateFolderFailure[] InspectWindowsUpdateFolders()
    {
        try { CheckWindowsUpdateFolders(reportFileCollisions: true); }
        catch (LauncherUpdatePathException error) when (error.UpdateFolders is not null) { return error.UpdateFolders; }
        return [];
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void CheckWindowsUpdateFolders(bool reportFileCollisions = false)
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var failures = new List<LauncherUpdateFolderFailure>();
        LauncherUpdatePathException? first = null;
        if (Inspect(root, null))
        {
            InspectTree(Path.Combine(root, "launcher-update-state"), "launcher-update-state");
            InspectTree(Path.Combine(root, VersionsDirectory), VersionsDirectory);
            if (Inspect(Path.Combine(root, "staging"), "staging/launcher"))
                InspectTree(Path.Combine(root, "staging", "launcher"), "staging/launcher");
        }
        if (first is not null)
            throw new LauncherUpdatePathException(first.Item, first.Path, first.InnerException!, first.UpdateDirectory)
            { UpdateFolders = failures.ToArray() };

        bool Inspect(string path, string? area)
        {
            try
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Expected a regular launcher update directory.");
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    // Keep the update operation's phase for a file collision.
                    if (area is null || reportFileCollisions)
                        Report(path, area, new IOException("Expected a launcher update directory, found a file."),
                            "폴더가 있어야 할 위치에 파일이 있습니다.");
                    return false;
                }
            }
            catch (FileNotFoundException) when (area is not null) { return false; }
            catch (DirectoryNotFoundException) when (area is not null) { return false; }
            catch (Exception error) when (IsPathFailure(error))
            {
                Report(path, area, error);
                return false;
            }
            try { WindowsPortableStorage.ValidateUpdateDirectory(path, _owner); }
            catch (LauncherUpdateDirectoryAccessException error) { Report(path, area, error); }
            return true;
        }

        void InspectTree(string start, string area)
        {
            var remaining = new Stack<string>();
            remaining.Push(start);
            while (remaining.TryPop(out var path))
            {
                if (!Inspect(path, area)) continue;
                try
                {
                    foreach (var child in Directory.EnumerateDirectories(path)) remaining.Push(child);
                }
                catch (Exception error) when (IsPathFailure(error)) { Report(path, area, error); }
            }
        }

        void Report(string path, string? area, Exception error, string problem = "폴더에 접근할 수 없거나 링크가 있습니다.")
        {
            first ??= new("updateDirectory", path, error, area);
            failures.Add(error is LauncherUpdateDirectoryAccessException access ? access.Folder :
                new(path, "확인할 수 없음", identity.Name, problem, []));
        }
    }

    internal WindowsPathLease? BindProtectedPaths(LauncherConfig config, string? configPath = null)
    {
        var lease = OperatingSystem.IsWindows() ? new WindowsPathLease() : null;
        try
        {
            if (lease is not null)
            {
                foreach (var directory in new[] { "launcher-update-state", "staging/launcher", VersionsDirectory })
                {
                    var path = Path.Combine(root, directory.Replace('/', Path.DirectorySeparatorChar));
                    try { lease.PinExisting(path); }
                    catch (Exception error) when (IsPathFailure(error))
                    {
                        if (OperatingSystem.IsWindows()) CheckWindowsUpdateFolders();
                        throw new LauncherUpdatePathException("updateDirectory", path, error, directory);
                    }
                }
            }
            CheckProtectedPaths(config, configPath);
            return lease;
        }
        catch
        {
            lease?.Dispose();
            throw;
        }
    }

    private WindowsPathLease? BindWriteParent(string path)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var parent = Path.GetDirectoryName(path)!;
        var lease = new WindowsPathLease();
        try
        {
            lease.PinDirectory(parent, create: true);
            WindowsPortableStorage.ValidateUpdateDirectory(parent, _owner);
            if (SafePath.IsReparsePoint(path)) throw new IOException("The update file contains a link.");
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    private static void DeleteUpdateDirectory(WindowsPathLease? paths, string path, WindowsPathLease.FileIdentity? expected)
    {
        if (paths is null)
        {
            Directory.Delete(path);
            return;
        }
        using var directory = paths.OpenDirectoryForMutation(path, expected!.Value);
        WindowsPathLease.DeleteVerifiedPath(directory);
    }

    internal static void CheckPathSeparation(LauncherConfig config, string? configPath,
        (string Directory, string Path)[] updatePaths)
    {
        var protectedPaths = new (string Item, string? Path)[]
        {
            ("installDir", config.InstallDir), ("stateRootDir", config.StateRootDir), ("logDir", config.LogDir),
            ("config", configPath), ("customCaCertificatePath", Optional(config.Security.CustomCaCertificatePath)),
            ("catalogPublicKeyPath", Optional(config.CatalogPublicKeyPath)),
            ("manifestPublicKeyPath", Optional(config.ManifestPublicKeyPath)),
            ("selfUpdate.installDir", config.SelfUpdate?.InstallDir),
            ("portableCredentials", CredentialPath("portableCredentials", () => DeviceCredentials.StorageLayout(config)?.CredentialRoot)),
            ("managedCredentials", CredentialPath("managedCredentials", () => ManagedLauncherPathLayout.Current().CredentialRoot))
        };
        foreach (var (item, configuredPath) in protectedPaths.Concat(config.Security.TrustedSigningKeys
                     .Select(key => ("trustedSigningKeys.publicKeyPath", (string?)key.PublicKeyPath))))
        {
            if (configuredPath is null) continue;
            string path;
            try { path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredPath)); }
            catch (Exception error) when (IsPathFailure(error))
            {
                throw new LauncherUpdatePathException(item, configuredPath, error);
            }
            foreach (var (directory, update) in updatePaths)
            {
                if (SafePath.IsInside(path, update, SafePath.FileSystemComparison) ||
                    SafePath.IsInside(update, path, SafePath.FileSystemComparison))
                    throw new LauncherUpdatePathException(item, path,
                        new InvalidDataException("Launcher update path overlaps project data."), directory);
            }
        }
    }

    private static string? Optional(string? path) => string.IsNullOrWhiteSpace(path) ? null : path;

    private string CheckUpdateDirectory(params string[] segments)
    {
        var directory = string.Join("/", segments);
        try { return PathFor(segments); }
        catch (Exception error) when (IsPathFailure(error))
        {
            throw new LauncherUpdatePathException("updateDirectory", Path.Combine(root, Path.Combine(segments)), error, directory);
        }
    }

    private static string? CredentialPath(string item, Func<string?> resolve)
    {
        try { return resolve(); }
        catch (Exception error) when (IsPathFailure(error))
        {
            throw new LauncherUpdatePathException(item, null, error);
        }
    }

    private static bool IsPathFailure(Exception error) => error is IOException or UnauthorizedAccessException or
        ArgumentException or NotSupportedException or InvalidOperationException or System.Security.SecurityException;

    private string PathFor(params string[] segments)
    {
        var path = root;
        for (var index = -1; index < segments.Length; index++)
        {
            if (index >= 0) path = Path.Combine(path, segments[index]);
            try
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Launcher update path contains a link.");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (OperatingSystem.IsWindows()) WindowsPortableStorage.ValidateUpdateDirectory(path, _owner);
                    else RuntimeDataPolicy.ValidateDirectory(path, _owner);
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
        return path;
    }

    private static string ReadBounded(string path, long maximum)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var length = input.Length;
        if (length < 0 || length > maximum) throw new InvalidDataException("Launcher update document is too large.");
        var bytes = new byte[checked((int)length)];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Launcher update document changed during reading.");
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private static async Task WriteTextAsync(string path, string text, CancellationToken token)
    {
        await using var output = CreateUpdateFile(path);
        await output.WriteAsync(Encoding.UTF8.GetBytes(text), token);
        output.Flush(true);
    }

    private static FileStream CreateUpdateFile(string path, int bufferSize = 4096)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, BufferSize = bufferSize
        };
        if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private static void CreateUpdateDirectory(string path)
    {
        if (OperatingSystem.IsLinux())
            LinuxFileAccess.CreatePrivateDirectory(path);
        else Directory.CreateDirectory(path);
    }

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static bool HashEquals(byte[] hash, string expected) =>
        Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
}
