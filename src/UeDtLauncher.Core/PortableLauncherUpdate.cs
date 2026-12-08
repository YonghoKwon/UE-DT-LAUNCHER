using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

internal sealed record LauncherPayloadBuild(string Version, string Commit, string General, string Developer);
internal sealed record LauncherUpdateSlot(string Version, string ManifestHash, string Origin);
internal sealed record LauncherUpdateFailure(LauncherUpdateSlot Slot, string Reason);
internal sealed record LauncherUpdateHealth(string Attempt, LauncherUpdateSlot Slot, int Pid);
internal enum LauncherUpdateReason
{
    Ineligible, Configuration, ProtectedPath, UpdateLock, UpdateBusy, StateRead, TrialInProgress,
    FailureHistoryFull, CatalogRequest, CatalogAuthentication, CatalogPolicy, CatalogFreshness,
    NoRecommendation, InvalidVersion, UpToDate, Fallback, CandidateRejected, ManifestUrl, ManifestRequest,
    ManifestVerification, StorageLock, StorageBusy, StorageInventory, StorageLimit, Download,
    PayloadVerification, SlotPublish, StateWrite, Ready, Cancelled, Timeout, DiskFull, SlotInventoryFallback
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
    string? StorageLimitedVersion = null, string? PreviousAcceptedAttempt = null);

internal sealed class PortableLauncherUpdate(string root, string platform, string profile)
{
    internal const string Project = "ue-dt-launcher";
    internal const string VersionsDirectory = "launcher-versions";
    internal const string ShortcutIncompatibleReason = "shortcut-activation-incompatible";
    internal const string ReadyNotice = "런처 업데이트 준비됨 — 완전 종료 후 다시 열면 적용";
    private const string BuildFile = "launcher-build.json";
    private const long MaxBinaryBytes = 512 * 1024 * 1024;
    internal const long MaxUpdateStoreBytes = 4L * 1024 * 1024 * 1024;
    private readonly string _owner = RuntimeIdentities.Current().Owner;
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
            var failure = state.Failures?.LastOrDefault(failure => state.Active is null ||
                Version.Parse(failure.Slot.Version) > Version.Parse(state.Active.Version));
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

    internal LauncherUpdateState ReadState() => ReadState(ReadBounded);

    private LauncherUpdateState ReadState(Func<string, long, string> read)
    {
        if (!File.Exists(StatePath)) return new();
        var state = JsonSerializer.Deserialize<LauncherUpdateState>(read(StatePath, 1024 * 1024), JsonFiles.Options);
        if (state is not { Schema: 1 } || state.Failures is { Length: > 1024 } ||
            state.Failures?.Any(failure => failure?.Slot is null || string.IsNullOrWhiteSpace(failure.Reason)) == true)
            throw new InvalidDataException("Launcher update state is invalid.");
        foreach (var slot in new[] { state.Active, state.Previous, state.Pending, state.Trial }
                     .Concat((state.Failures ?? []).Select(failure => failure.Slot)).OfType<LauncherUpdateSlot>())
            ValidateSlot(slot);
        if (state.Trial is not null && state.Trial != state.Pending ||
            state.AcceptedAttempt is not null && (state.Active is null || !Guid.TryParseExact(state.AcceptedAttempt, "N", out _)) ||
            state.PreviousAcceptedAttempt is not null && (state.Previous is null || !Guid.TryParseExact(state.PreviousAcceptedAttempt, "N", out _)))
            throw new InvalidDataException("Launcher trial does not match pending.");
        return state;
    }

    internal void Save(LauncherUpdateState state)
    {
        var path = StatePath;
        using var guard = BindWriteParent(path);
        RuntimeStatePersistence.WriteSnapshot(path, state);
    }

    internal LauncherUpdateState Reject(LauncherUpdateState state, LauncherUpdateSlot slot, string reason)
    {
        var failures = state.Failures ?? [];
        if (!failures.Any(failure => failure.Slot == slot))
            failures = failures.Append(new(slot, reason)).ToArray();
        var rejected = state with
        {
            Pending = state.Pending == slot ? null : state.Pending,
            Trial = state.Trial == slot ? null : state.Trial,
            Failures = failures
        };
        Save(rejected);
        return rejected;
    }

    internal bool TryLock(out SingleInstanceLock? lease)
    {
        using var guard = BindWriteParent(Path.Combine(StateDirectory, profile + ".lock"));
        Directory.CreateDirectory(StateDirectory);
        return SingleInstanceLock.TryAcquire(PathFor("launcher-update-state", profile + ".lock"), out lease,
            distinguishContention: true);
    }

    internal bool TrySession(out SingleInstanceLock? lease)
    {
        using var guard = BindWriteParent(Path.Combine(StateDirectory, profile + ".session.lock"));
        Directory.CreateDirectory(StateDirectory);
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
        if (state.Trial != pending || state.Pending != pending || !HasHealth(attempt, pending, pid) ||
            (platform == "windows-x64" && !HasStartedWindow(attempt, pending, pid)))
            throw new InvalidDataException("Launcher candidate has no startup confirmation.");
        WriteHealthSnapshot(HealthPath(attempt, ".confirmed"), new LauncherUpdateHealth(attempt, pending, pid));
    }

    internal void Commit(LauncherUpdateSlot pending, string attempt)
    {
        var state = ReadState();
        if (state.Trial != pending || state.Pending != pending || !HasConfirmation(pending, attempt))
            throw new InvalidDataException("Launcher candidate has no confirmed trial to publish.");
        Save(state with
        {
            Active = pending,
            Previous = state.Active,
            PreviousAcceptedAttempt = state.AcceptedAttempt,
            Pending = null,
            Trial = null,
            AcceptedAttempt = attempt
        });
    }

    internal bool RejectCommitted(LauncherUpdateState previous, LauncherUpdateSlot candidate, string attempt, string reason)
    {
        var current = ReadState();
        if (current.Active != candidate || current.AcceptedAttempt != attempt) return false;
        Reject(current with { Active = previous.Active, Previous = previous.Previous, AcceptedAttempt = previous.AcceptedAttempt,
                PreviousAcceptedAttempt = previous.PreviousAcceptedAttempt },
            candidate, reason);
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

    private bool HasConfirmation(LauncherUpdateSlot? slot, string? attempt, Func<string, long, string>? read = null)
    {
        if (slot is null || attempt is null) return false;
        try
        {
            var path = HealthPath(attempt, ".confirmed");
            if (!File.Exists(path)) return false;
            var proof = JsonSerializer.Deserialize<LauncherUpdateHealth>((read ?? ReadBounded)(path, 4096), JsonFiles.Options);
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
        if (state.Trial is { } abandoned) state = Reject(state, abandoned, "interrupted-trial");
        if (state.Active is not { } active || HasConfirmation(active, state.AcceptedAttempt)) return state;
        var hasPrevious = HasConfirmation(state.Previous, state.PreviousAcceptedAttempt);
        return Reject(state with
        {
            Active = hasPrevious ? state.Previous : null,
            AcceptedAttempt = hasPrevious ? state.PreviousAcceptedAttempt : null,
            Previous = null,
            PreviousAcceptedAttempt = null
        }, active, "interrupted-trial");
    }

    private string HealthPath(string attempt, string suffix = ".health")
    {
        if (!Guid.TryParseExact(attempt, "N", out _)) throw new ArgumentException("Invalid launcher attempt.", nameof(attempt));
        return PathFor("launcher-update-state", attempt + suffix);
    }

    internal async Task<LauncherUpdateReason> StageAsync(LauncherConfig config, string runningVersion, CancellationToken token,
        HttpClient? testClient = null, Action<LauncherUpdateReason>? onPhase = null, Action<int>? onProgress = null,
        string? configPath = null, Action<string>? beforeDirectoryPublish = null)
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
            using var ownedClient = testClient is null ? SecureHttpClientFactory.Create(config) : null;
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
            if (state.Failures?.Any(failure => failure.Slot.Version == release.Version &&
                failure.Slot.Origin == Origin(config)) == true) return LauncherUpdateReason.CandidateRejected;
            var (json, signature, manifest) = await ReadReleaseAsync(config, client, release, token, onPhase);
            var slot = new LauncherUpdateSlot(release.Version, Digest(json), Origin(config));
            if (state.Pending == slot)
            {
                onPhase?.Invoke(LauncherUpdateReason.PayloadVerification);
                await VerifySlotAsync(config, slot, token);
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
                var bytes = manifest.Files.Sum(file => file.Size) + Encoding.UTF8.GetByteCount(json) + Encoding.UTF8.GetByteCount(signature);
                try { CheckStoreBudget(bytes); }
                catch (LauncherUpdateStorageLimitException)
                {
                    onPhase?.Invoke(LauncherUpdateReason.StateWrite);
                    if (!state.StorageLimited) Save(state with { StorageLimited = true, StorageLimitedVersion = slot.Version });
                    return LauncherUpdateReason.StorageLimit;
                }
                var attempt = PathFor("staging", "launcher", slot.Version, Guid.NewGuid().ToString("N"));
                paths?.PinDirectory(Path.GetDirectoryName(attempt)!, create: true);
                Directory.CreateDirectory(attempt);
                paths?.PinDirectory(attempt);
                var attemptIdentity = paths is null ? (WindowsPathLease.FileIdentity?)null : WindowsPathLease.ReadDirectoryIdentity(attempt);
                try
                {
                    onPhase?.Invoke(LauncherUpdateReason.Download);
                    onProgress?.Invoke(0);
                    var payloadBytes = manifest.Files.Sum(file => file.Size);
                    long received = 0;
                    var shown = 0;
                    void ReportBytes(int count)
                    {
                        received += count;
                        var percent = (int)(received * 100 / payloadBytes);
                        if (percent == shown) return;
                        shown = percent;
                        onProgress?.Invoke(percent);
                    }
                    foreach (var file in manifest.Files)
                    {
                        paths?.PinDirectory(attempt);
                        await DownloadAsync(config, client, manifest, file, attempt, token, onPhase,
                            onProgress is null ? null : ReportBytes);
                    }
                    onPhase?.Invoke(LauncherUpdateReason.SlotPublish);
                    paths?.PinDirectory(attempt);
                    await WriteTextAsync(Path.Combine(attempt, "manifest.json"), json, token);
                    await WriteTextAsync(Path.Combine(attempt, "manifest.sig"), signature, token);
                    onPhase?.Invoke(LauncherUpdateReason.PayloadVerification);
                    ReadBuild(attempt, slot);
                    token.ThrowIfCancellationRequested();
                    onPhase?.Invoke(LauncherUpdateReason.SlotPublish);
                    paths?.PinDirectory(Path.GetDirectoryName(published)!, create: true);
                    Directory.CreateDirectory(Path.GetDirectoryName(published)!);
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
                        RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(published)!);
                        RuntimeStatePersistence.FlushLinuxDirectory(root);
                    }
                }
                finally
                {
                    if (Directory.Exists(attempt))
                    {
                        paths?.PinDirectory(attempt);
                        if (attemptIdentity is { } expected && WindowsPathLease.ReadDirectoryIdentity(attempt) != expected)
                            throw new IOException("The interrupted launcher update directory was replaced.");
                        foreach (var file in manifest.Files.Select(file => file.Path).Append("manifest.json").Append("manifest.sig"))
                            File.Delete(PathFor("staging", "launcher", slot.Version, Path.GetFileName(attempt), file));
                        DeleteUpdateDirectory(paths, attempt, attemptIdentity);
                    }
                }
            }
            onPhase?.Invoke(LauncherUpdateReason.PayloadVerification);
            await VerifySlotAsync(config, slot, token);
            token.ThrowIfCancellationRequested();
            onPhase?.Invoke(LauncherUpdateReason.StateWrite);
            Save(state with { Pending = slot, StorageLimited = false, StorageLimitedVersion = null });
            return LauncherUpdateReason.Ready;
        }
    }

    internal async Task<bool> AuthorizeAsync(LauncherConfig config, LauncherUpdateSlot slot, CancellationToken token)
    {
        using var client = SecureHttpClientFactory.Create(config);
        var recommendation = await RecommendedAsync(config, client, token);
        if (recommendation?.Version != slot.Version || Origin(config) != slot.Origin) return false;
        var (json, _, _) = await ReadReleaseAsync(config, client, recommendation, token);
        return Digest(json) == slot.ManifestHash;
    }

    internal async Task<LauncherPayloadBuild> VerifySlotAsync(LauncherConfig config, LauncherUpdateSlot slot, CancellationToken token)
    {
        if (Origin(config) != slot.Origin) throw new InvalidDataException("Launcher slot origin changed.");
        var directory = SlotDirectory(slot);
        var json = ReadBounded(Path.Combine(directory, "manifest.json"), config.Security.MaxManifestBytes);
        var signature = ReadBounded(Path.Combine(directory, "manifest.sig"), config.Security.MaxSignatureBytes);
        if (Digest(json) != slot.ManifestHash || !await VerifyManifestSignatureAsync(config, json, signature, token))
            throw new CryptographicException("Launcher slot signature was not verified.");
        return await VerifySlotInventoryAsync(slot, directory, json, token);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    internal async Task<string> CopyVerifiedActiveAsync(LauncherConfig config, string version,
        string privateRoot, string commit, CancellationToken token)
    {
        var state = ReadState(ReadRegular);
        if (state.Active is not { } slot || slot.Version != version || state.Pending is not null ||
            state.Trial is not null || !HasConfirmation(slot, state.AcceptedAttempt, ReadRegular))
            throw new InvalidDataException("공유 경로의 승인 버전에 서명된 활성 슬롯이 필요합니다.");

        var snapshot = new PortableLauncherUpdate(privateRoot, platform, profile);
        var destination = snapshot.SlotDirectory(slot);
        Directory.CreateDirectory(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        await CopyFileAsync("manifest.json", config.Security.MaxManifestBytes, token);
        await CopyFileAsync("manifest.sig", config.Security.MaxSignatureBytes, token);
        var json = ReadBounded(Path.Combine(destination, "manifest.json"), config.Security.MaxManifestBytes);
        var signature = ReadBounded(Path.Combine(destination, "manifest.sig"), config.Security.MaxSignatureBytes);
        if (Origin(config) != slot.Origin || Digest(json) != slot.ManifestHash ||
            !await VerifyManifestSignatureAsync(config, json, signature, token))
            throw new CryptographicException("Launcher snapshot manifest signature was not verified.");
        foreach (var file in ParseManifest(json, slot.Version).Files)
            await CopyFileAsync(file.Path, file.Size, token);
        var build = await snapshot.VerifySlotInventoryAsync(slot, destination, json, token);
        if (build.Commit != commit) throw new InvalidDataException("Launcher snapshot commit differs from the approved build.");
        return SlotName(slot);

        static string ReadRegular(string path, long maximum)
        {
            using var input = LinuxFileAccess.OpenRegularRead(path);
            return ReadBounded(input, maximum);
        }

        async Task CopyFileAsync(string name, long maximum, CancellationToken cancellationToken)
        {
            var source = PathFor(VersionsDirectory, SlotName(slot), name);
            await using var input = LinuxFileAccess.OpenRegularRead(source);
            var length = input.Length;
            if (length <= 0 || length > maximum) throw new InvalidDataException("Launcher snapshot exceeds its signed size limit.");
            await using var output = new FileStream(Path.Combine(destination, name), new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    (name == General || name == Developer ? UnixFileMode.UserExecute : 0)
            });
            var buffer = new byte[64 * 1024];
            for (var remaining = length; remaining > 0;)
            {
                var count = (int)Math.Min(remaining, buffer.Length);
                await input.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken);
                await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken);
                remaining -= count;
            }
            if (input.ReadByte() != -1) throw new InvalidDataException("Launcher snapshot source grew while copying.");
        }
    }

    // The caller matched an already accepted record (or a verified parent dispatch).
    // Its manifest digest binds the signed inventory without requiring this CLI command to have a config.
    internal Task<LauncherPayloadBuild> VerifyRecordedInventoryAsync(LauncherUpdateSlot slot, CancellationToken token)
    {
        var directory = SlotDirectory(slot);
        var json = ReadBounded(Path.Combine(directory, "manifest.json"), LauncherSecurityConfig.MaximumManifestBytes);
        var signature = ReadBounded(Path.Combine(directory, "manifest.sig"), 64 * 1024);
        if (Digest(json) != slot.ManifestHash || string.IsNullOrWhiteSpace(signature))
            throw new CryptographicException("Launcher slot does not match the accepted manifest.");
        return VerifySlotInventoryAsync(slot, directory, json, token);
    }

    private async Task<LauncherPayloadBuild> VerifySlotInventoryAsync(LauncherUpdateSlot slot, string directory, string json, CancellationToken token)
    {
        var manifest = ParseManifest(json, slot.Version);
        var expected = manifest.Files.Select(file => file.Path).Append("manifest.json").Append("manifest.sig");
        if (!Directory.EnumerateFileSystemEntries(directory).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal).SetEquals(expected))
            throw new LauncherUpdateSlotInventoryException();
        foreach (var file in manifest.Files)
        {
            var source = PathFor(VersionsDirectory, SlotName(slot), file.Path);
            await using var input = File.OpenRead(source);
            if (!OperatingSystem.IsWindows() && file.Path != BuildFile &&
                (File.GetUnixFileMode(source) & UnixFileMode.UserExecute) == 0)
                throw new InvalidDataException("Launcher slot file is no longer executable.");
            if (input.Length != file.Size || !HashEquals(await SHA256.HashDataAsync(input, token), file.Sha256))
                throw new CryptographicException("Launcher slot file hash was not verified.");
        }
        return ReadBuild(directory, slot);
    }

    internal string Executable(LauncherUpdateSlot slot) => PathFor(VersionsDirectory, SlotName(slot), ExecutableName);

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
        return releases is null ? null : CatalogRecommendation.Find(catalog.SelectionPolicy,
            releases.Where(release => release.Environment == "prod" && release.Channel == "stable" && release.Platform == platform &&
                release.AllowedClientProfiles.Contains(profile, StringComparer.Ordinal)).OrderByDescending(release =>
                    Version.TryParse(release.Version, out var parsed) ? parsed : new Version()), release => release.IsLatest);
    }

    private async Task<(string Json, string Signature, LauncherManifest Manifest)> ReadReleaseAsync(
        LauncherConfig config, HttpClient client, DistributionRelease release, CancellationToken token,
        Action<LauncherUpdateReason>? onPhase = null)
    {
        onPhase?.Invoke(LauncherUpdateReason.ManifestUrl);
        if (!Version.TryParse(release.Version, out _)) throw new InvalidDataException("Launcher version is invalid.");
        var manifestUrl = CheckedReleaseUrl(config, release.ManifestUrl, release.Version, "manifest.json");
        var signatureUrl = CheckedReleaseUrl(config, release.ManifestSignatureUrl, release.Version, "manifest.json.sig");
        onPhase?.Invoke(LauncherUpdateReason.ManifestRequest);
        var json = await SecureHttpClientFactory.GetBoundedStringAsync(client, manifestUrl, config.Security.MaxManifestBytes, token);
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
        LauncherEngine.ValidateManifest(manifest);
        if (manifest.AppId != Project || manifest.Version != version || manifest.Channel != "stable" ||
            manifest.Platform != platform || manifest.EntryPoint != General || manifest.Files.Count != 3 ||
            !manifest.Files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal).SetEquals([General, Developer, BuildFile]) ||
            manifest.Files.Any(file => file.Size <= 0 || file.Size > (file.Path == BuildFile ? 4096 : MaxBinaryBytes)))
            throw new InvalidDataException("Launcher manifest does not match the launcher track or payload.");
        return manifest;
    }

    private async Task DownloadAsync(LauncherConfig config, HttpClient client, LauncherManifest manifest,
        ManifestFile file, string directory, CancellationToken token, Action<LauncherUpdateReason>? onPhase, Action<int>? onBytes)
    {
        onPhase?.Invoke(LauncherUpdateReason.Download);
        var url = CheckedReleaseUrl(config, LauncherEngine.ResolveDownloadUri(config, manifest, file).AbsoluteUri,
            manifest.Version, "files/" + file.Path);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        HttpFailures.EnsureSuccess(response);
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timeout = SecureHttpClientFactory.RequestTimeout(config);
        try
        {
            idle.CancelAfter(timeout);
            await using var input = await response.Content.ReadAsStreamAsync(idle.Token);
            idle.CancelAfter(Timeout.InfiniteTimeSpan);
            var target = Path.Combine(directory, file.Path);
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            var remaining = file.Size;
            while (true)
            {
                // Bound each read, not the size or duration of a progressing payload transfer.
                idle.CancelAfter(timeout);
                var read = await input.ReadAsync(buffer, idle.Token);
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if (read == 0) break;
                remaining -= read;
                if (remaining < 0)
                {
                    onPhase?.Invoke(LauncherUpdateReason.PayloadVerification);
                    throw new InvalidDataException("Launcher file is larger than its manifest.");
                }
                digest.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), token);
                onBytes?.Invoke(read);
            }
            if (remaining != 0 || !HashEquals(digest.GetHashAndReset(), file.Sha256))
            {
                onPhase?.Invoke(LauncherUpdateReason.PayloadVerification);
                throw new CryptographicException("Launcher file hash was not verified.");
            }
            if (!OperatingSystem.IsWindows() && file.Path != BuildFile)
                File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            output.Flush(true);
        }
        catch (OperationCanceledException error) when (idle.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new TimeoutException("런처 업데이트 파일을 받는 중 서버 응답 시간이 초과됐습니다.", error);
        }
    }

    private static LauncherPayloadBuild ReadBuild(string directory, LauncherUpdateSlot slot)
    {
        var build = JsonSerializer.Deserialize<LauncherPayloadBuild>(ReadBounded(Path.Combine(directory, BuildFile), 4096), JsonFiles.Options);
        if (build is null || build.Version != slot.Version || build.Commit is null ||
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
        return ReadBounded(input, maximum);
    }

    private static string ReadBounded(Stream input, long maximum)
    {
        var length = input.Length;
        if (length < 0 || length > maximum) throw new InvalidDataException("Launcher update document is too large.");
        var bytes = new byte[checked((int)length)];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Launcher update document changed during reading.");
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private static async Task WriteTextAsync(string path, string text, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await output.WriteAsync(Encoding.UTF8.GetBytes(text), token);
        output.Flush(true);
    }

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static bool HashEquals(byte[] hash, string expected) =>
        Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
}
