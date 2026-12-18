using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UeDtLauncher;

internal sealed record UninstallOptions(bool RemoveApps, bool RemoveSupportLogs);
internal sealed record UninstallEntry(string Path, string Reason, long? Bytes, bool Remove)
{
    public string Kind { get; init; } = "file";
    [JsonIgnore] internal UninstallFile? File { get; init; }
    [JsonIgnore] internal int Order { get; init; }
    [JsonIgnore] internal bool NeedsLauncherFileReview { get; init; }
    [JsonIgnore] internal bool OptionalAppFile { get; init; }
    [JsonIgnore] internal bool AcceptLogAppend { get; init; }
}

internal sealed record UninstallPlan(string Configuration, string Executable, string PcName, UninstallOptions Options,
    UninstallEntry[] Entries, string[] Blocks, string Confirmation)
{
    [JsonIgnore] internal string[] LockPaths { get; init; } = [];
    [JsonIgnore] internal Dictionary<string, LegacyManifestCheck> LegacyChecks { get; init; } = new(SafePath.FileSystemComparer);
    [JsonIgnore] internal Dictionary<string, UninstallFile> ApprovedLogs { get; init; } = new(SafePath.FileSystemComparer);
    public string ServerRegistration => "서버 등록은 남습니다. 등록 PC 이름을 운영 관리자에게 전달하세요.";
    public string? AppNotice => Options.RemoveApps
        ? "다른 위치에 따로 보관한 설정이나 다른 계정이 이 폴더를 쓰는지는 확인할 수 없습니다. 함께 쓰는 폴더라면 선택하지 마세요."
        : null;
}

internal sealed record LegacyManifestCheck(string ManifestSha256, string ExpectedSha256, string? Refusal = null);

internal sealed record LegacyRecheck(Dictionary<string, LegacyManifestCheck> Checks, bool ReuseVerified = false);

internal sealed partial class PortableUninstall(string configuration, string executable, UninstallOptions options,
    WindowsUninstallAccount? windowsAccount = null, bool planLegacyModes = true)
{
    private static StringComparer Paths => SafePath.FileSystemComparer;
    private const string Unverified = "파일 소유 또는 참조 경로를 확인할 수 없습니다.";
    private const string ModifiedFileReason = "제품 기록과 내용이 달라 보존합니다.";
    private const string AppRecordMismatch = "설치 목록과 상태 기록이 일치하지 않아 파일을 남깁니다. 설치 기록을 점검해 주세요.";
    private const string LegacyConnectionFailed = "이전 배포를 확인하지 못해 파일을 남깁니다. 서버 연결을 확인한 뒤 다시 시도하세요.";
    private const string LegacyReleaseUnavailable = "이전 배포가 없거나 읽을 권한을 확인하지 못해 파일을 남깁니다. 관리자에게 해당 버전을 확인해 주세요.";
    private static readonly TimeSpan LegacyVerificationBudget = TimeSpan.FromSeconds(120);
    private readonly string root = Path.GetDirectoryName(executable)!;
    private readonly Dictionary<string, UninstallEntry> entries = new(Paths);
    private readonly SortedSet<string> blocks = new(Paths);
    private readonly HashSet<string> lockPaths = new(Paths);
    private readonly HashSet<string> removableLocks = new(Paths);
    private readonly HashSet<string> transientWindowsAppLocks = new(Paths);
    private readonly Dictionary<string, bool> cleanupDirectories = new(Paths);
    private readonly Dictionary<string, (string Identity, string? MountRoot, string? AppRoot)> cleanupIdentities = new(Paths);
    private readonly Dictionary<string, string> appCleanupRoots = new(Paths);
    private UninstallRegistrations registrations = new(configuration, Path.GetDirectoryName(executable)!, windowsAccount);
    private LauncherConfig config = null!;
    private LauncherManifest? projectRemovalManifest;
    private LegacyLinuxUpdate? legacyUpdate;
    private readonly Dictionary<string, LegacyManifestCheck> legacyChecks = new(Paths);

    internal UninstallPlan Read(CancellationToken token, LegacyRecheck? legacyRecheck = null,
        IReadOnlyDictionary<string, UninstallFile>? approvedLogs = null)
    {
        using (var input = UninstallRegistrations.Open(configuration))
            config = UninstallRegistrations.ReadConfiguration(input);
        if (config.IsManagedDeployment || LauncherUpdateStartup.IsManagedRoot(root) ||
            !string.Equals(config.DeploymentMode, "portable", StringComparison.OrdinalIgnoreCase) ||
            config.TargetPlatform != LauncherBuildInfo.Platform || config.ClientProfile != (windowsAccount?.Profile ?? LauncherBuildInfo.Profile))
            throw new InvalidOperationException("이 설치의 portable 런처와 등록 설정을 사용하세요.");
        if (OperatingSystem.IsLinux() && LinuxFileAccess.EffectiveUserId == 0)
            throw new InvalidOperationException("설치한 일반 계정에서 다시 실행하세요.");
        var launcherName = OperatingSystem.IsLinux() ? "UeDtLauncher" :
            config.ClientProfile == "developer" ? "UeDtLauncher.Developer.exe" : "UeDtLauncher.exe";
        if (!Paths.Equals(Path.GetFileName(executable), launcherName) || LauncherSlotPaths.Find(root) is not null)
            throw new InvalidOperationException("선택한 등록의 기본 런처 경로를 확인하세요.");

        var settings = LogFileCleanup.ReadUninstallFile(configuration);
        if (OperatingSystem.IsLinux())
            LogFileCleanup.CheckLinuxReceiptDirectory(LinuxFileAccess.AccountHome(), AccountReceiptRoot(windowsAccount));
        var binary = PortableUninstallFiles.Attributes(executable).HasValue
            ? LogFileCleanup.ReadUninstallFile(executable, mountRoot: OperatingSystem.IsLinux() ? root : null) : null;
        registrations.Discover();
        var installationBound = ReadRegistrationFiles(binary);
        if (registrations.ReferencesExecutable(executable))
            Block(executable, "다른 등록의 바로가기가 이 런처를 사용합니다.");

        ReadApplications(token, legacyRecheck);
        ReadUpdateFiles();
        var legacySlot = !installationBound && OperatingSystem.IsLinux() &&
            PortableUninstallFiles.Attributes(Path.Combine(root, ".linux-enrollment.json")) is null &&
            entries.Values.Any(entry => entry.File?.VerifiedSlot == true && Paths.Equals(Path.GetFileName(entry.Path), launcherName)) &&
            (Paths.Equals(configuration, Path.Combine(root, "launcher.config.json")) ||
             LauncherUpdateDiagnostics.HasReadyPortableRecord(root, configuration));
        if (!installationBound && !legacySlot)
            Block(executable, "런처와 등록의 연결을 확인하지 못했습니다. 설치에 사용한 실행 파일과 설정을 확인하세요.");
        ReadLogs();
        foreach (var path in lockPaths)
        {
            var removeExisting = removableLocks.Contains(path);
            try
            {
                var exists = PortableUninstallFiles.Attributes(path).HasValue;
                if (OperatingSystem.IsLinux() && legacyUpdate is not null && removeExisting && exists &&
                    legacyUpdate.Directories.Contains(Path.GetDirectoryName(path)!))
                    legacyUpdate.RecordFile(path, requireEmpty: true);
                if (removeExisting || !exists)
                    entries[path] = new(path, "제거가 끝난 뒤 정리할 전용 잠금 파일", 0, true) { Kind = "lock" };
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
            { Block(path, "제거 잠금 파일의 소유자, 링크 또는 접근 권한을 확인하세요."); }
        }
        foreach (var link in registrations.Shortcuts)
        {
            if (link.ProductLink && Paths.Equals(configuration, link.Configuration) && Paths.Equals(executable, link.Executable))
                FileEntry(link.Path, "선택한 등록의 바로가기");
            else Keep(link.Path, "다른 등록 또는 소유를 확인할 수 없는 바로가기");
        }
        foreach (var (path, launcherFiles) in cleanupDirectories)
        {
            try
            {
                var mountRoot = MountRootFor(path);
                string identity;
                if (OperatingSystem.IsLinux() && legacyUpdate?.Directories.Contains(path) == true)
                {
                    using var handle = legacyUpdate.Open(path, directory: true);
                    identity = LinuxFileAccess.Inspect(handle).ToString();
                }
                else identity = PortableUninstallFiles.DirectoryIdentity(path, mountRoot, appCleanupRoots.GetValueOrDefault(path));
                cleanupIdentities.Add(path, (identity, mountRoot, appCleanupRoots.GetValueOrDefault(path)));
                entries[path] = new(path, "정리한 뒤 비어 있으면 폴더 제거", null, true) { Kind = "empty-directory" };
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
            { Keep(path, Unverified, needsLauncherFileReview: launcherFiles); }
        }
        if (config.Security.CredentialName is { Length: > 0 } credential)
        {
            var key = DeviceCredentials.PathFor(credential,
                windowsAccount?.CredentialLayout ?? DeviceCredentials.StorageLayout(config));
            if (credentialDataHomeMismatch) Keep(key, CredentialDataHomeNotice);
            else if (registrations.Unknown.Count == 0 && !registrations.SharesCredential(credential))
                FileEntry(key, "이 등록만 쓰는 장치 키", order: 80);
            else Keep(key, "공유 키이거나 공유 여부를 확인할 수 없습니다.");
        }
        foreach (var path in registrations.Unknown) Keep(path, "다른 등록 여부를 확인할 수 없습니다.");
        if (installationBound || legacySlot)
        {
            entries[configuration] = Entry(settings, "선택한 등록 설정", 100);
            if (binary is not null)
            {
                if (installationBound) entries[executable] = Entry(binary, "선택한 설치의 기본 런처", 90);
                else Keep(executable, "이전 기본 파일의 배치 해시 기록을 확인할 수 없어 남깁니다.", binary.Bytes,
                    needsLauncherFileReview: true);
            }
            Enumerate(root, 0, path =>
            {
                if (!entries.ContainsKey(path)) Keep(path, "이 설치의 소유를 확인할 수 없는 파일 또는 폴더");
            });
        }
        var sorted = entries.Values.OrderBy(entry => entry.Order).ThenBy(entry => entry.Path, Paths).ToArray();
        var logProofs = new Dictionary<string, UninstallFile>(Paths);
        foreach (var entry in sorted)
        {
            if (!entry.AcceptLogAppend || entry.File is not { AppendIdentity: not null } log) continue;
            logProofs[entry.Path] = approvedLogs is not null && approvedLogs.TryGetValue(entry.Path, out var prior) &&
                LogFileCleanup.IsUninstallLogAppend(prior, log) ? prior : log;
        }
        var recorded = new
        {
            Configuration = configuration, Executable = executable, Options = options,
            Files = sorted.Where(entry => entry.Kind != "lock").Select(entry =>
            {
                // Bind approval to the original log prefix, keeping the fresh proof for preflight and deletion.
                var logProof = logProofs.GetValueOrDefault(entry.Path);
                return new { entry.Path, entry.Kind, entry.Reason, Bytes = logProof?.Bytes ?? entry.Bytes,
                    entry.Remove, File = logProof ?? entry.File, entry.Order };
            }),
            Blocks = blocks.ToArray(), Locks = lockPaths.Order(Paths),
            LegacyModes = OperatingSystem.IsLinux() ? legacyUpdate?.ConfirmationEvidence() : null,
            Directories = cleanupIdentities.OrderBy(pair => pair.Key, Paths)
                .Select(pair => new { Path = pair.Key, pair.Value.Identity, pair.Value.MountRoot, pair.Value.AppRoot })
        };
        var confirmation = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(recorded, JsonFiles.Options)));
        return new(configuration, executable, pcName ?? config.Security.CredentialName ?? Environment.MachineName,
            options, sorted, blocks.ToArray(), confirmation)
        { LockPaths = lockPaths.Order(Paths).ToArray(), LegacyChecks = new(legacyChecks, Paths), ApprovedLogs = logProofs };
    }

    private void ReadApplications(CancellationToken token, LegacyRecheck? legacyRecheck)
    {
        legacyChecks.Clear();
        using var verification = new CancellationTokenSource(LegacyVerificationBudget);
        var resumeLocations = new List<InstalledAppInventory.ResumeLocation>();
        var inventory = InstalledAppInventory.Read(configuration, token, resumeLocations);
        foreach (var blocked in inventory.BlockedPaths)
            Block(blocked, "앱 설치 또는 실행 상태를 읽을 수 없습니다. 경로와 접근 권한을 확인하세요.");
        var currentJournals = inventory.Folders
            .Where(app => !app.Previous && app.Status != InstalledAppStatus.FolderMissing)
            .Select(app => app.SwapJournal).OfType<string>().ToHashSet(Paths);
        var checkedOrphanJournals = new HashSet<string>(Paths);
        foreach (var app in inventory.Folders)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var ownsJournal = !app.Previous && app.Status != InstalledAppStatus.FolderMissing;
                if (OperatingSystem.IsWindows() && options.RemoveApps)
                {
                    var host = RemovalLockOwner(app, inventory);
                    RequireNoVersionedReinstall(host, resumeLocations);
                    if (ReadRemovalSwap(host.SwapJournal) is { } committed)
                        throw Recovery(host.SwapJournal!, "완료된 설치 교체 정리", committed.Attempt,
                            "3D 앱 삭제 화면에서 설치 교체 기록을 먼저 정리해 주세요.");
                }
                if (app.SwapJournal is { } swap && !currentJournals.Contains(swap) && checkedOrphanJournals.Add(swap))
                {
                    ownsJournal = true;
                    var transaction = Path.Combine(Path.GetDirectoryName(swap)!, "transaction.json");
                    if (PortableUninstallFiles.Attributes(transaction).HasValue)
                    {
                        using var input = UninstallRegistrations.Open(transaction);
                        var record = JsonSerializer.Deserialize<UpdateTransactionJournal>(input, JsonFiles.Options);
                        if (record?.Status is not (UpdateTransactionStatus.Committed or UpdateTransactionStatus.RolledBack))
                            Block(transaction, "끝나지 않았거나 확인할 수 없는 설치 작업이 있습니다.");
                    }
                }
                ReadApplication(app, inventory, ownsJournal, token, verification.Token, legacyRecheck: legacyRecheck);
            }
            catch (Refused error) { Block(app.Path, error.Message); }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
            {
                Block(app.Path, "앱의 설치·실행 상태를 확인할 수 없습니다.");
            }
        }
        ReadAppResumeCaches(inventory, resumeLocations, token);
    }

    private void ReadApplication(InstalledAppFolder app, InstalledAppInventory inventory, bool ownsJournal, CancellationToken token,
        CancellationToken verification, bool projectRemoval = false, LegacyRecheck? legacyRecheck = null)
    {
        if (app.RemovalPending && !projectRemoval)
            throw new Refused("3D 앱 삭제를 먼저 완료해 주세요. " + app.Path);
        var metadata = app.Metadata ?? throw new InvalidDataException();
        if (app.BlockedPaths.Any(path => Path.GetFileName(path) == "transaction.json" ||
                ownsJournal && Paths.Equals(path, app.SwapJournal)))
            Block(app.Path, "끝나지 않았거나 확인할 수 없는 설치 작업이 있습니다.");
        if (app.Status != InstalledAppStatus.FolderMissing)
        {
            var stateDirectory = app.SwapJournal is null ? metadata : Path.GetDirectoryName(app.SwapJournal)!;
            if (RequireAppStopped(app, metadata, stateDirectory, scanAppExecutables: OperatingSystem.IsWindows() && options.RemoveApps))
            {
                Keep(app.Path, "사용자 파일 또는 설치 기록을 확인할 수 없는 폴더", app.Bytes);
                return;
            }
            if (!app.Previous)
            {
                if (PortableUninstallFiles.Attributes(stateDirectory) is null)
                    throw new IOException("앱 상태 폴더가 없습니다.");
                lockPaths.Add(app.Simple ? SingleInstanceLock.LockPathFor(app.Path) : Path.Combine(metadata, "update.lock"));
            }
        }
        var shared = AppIsShared(app, inventory, protectRegistrationFiles: OperatingSystem.IsWindows() && options.RemoveApps);
        if (!options.RemoveApps || shared || (!projectRemoval && app.Status != InstalledAppStatus.Confirmed) ||
            (projectRemoval && !app.RecordConfirmed) ||
            Paths.Equals(root, app.Path) || SafePath.IsInside(app.Path, root, SafePath.FileSystemComparison) ||
            OverlapsRuntimeData(app.Path))
        {
            Keep(app.Path, shared ? "다른 등록과 함께 쓰거나 공유 여부를 확인할 수 없습니다." :
                "3D 앱과 재사용에 필요한 설치 기록을 남깁니다.", app.Bytes);
            Keep(metadata, "3D 앱 설치·실행 기록");
            return;
        }
        try { _ = PortableUninstallFiles.DirectoryIdentity(app.Path, appDataRoot: AppRemovalRoot(app, app.Path)); }
        catch (Exception error) when (!projectRemoval && PortableUninstallFiles.IsBoundaryError(error))
        {
            Keep(app.Path, "다른 계정이 쓰거나 앱 폴더 소유를 확인할 수 없습니다.", app.Bytes);
            return;
        }

        Dictionary<string, UninstallFile> recordProofs = new(Paths);
        LauncherManifest? manifest;
        try
        {
            manifest = ReadAppManifest(app, projectRemoval, recordProofs, token, verification, legacyRecheck);
            if (manifest is not null && OperatingSystem.IsWindows() && app.Previous && !app.Simple)
                _ = BackupManager.ReadReleaseBackupInfoAsync(app.Path, token).GetAwaiter().GetResult();
        }
        catch (Exception error) when (OperatingSystem.IsWindows() && !projectRemoval && PortableUninstallFiles.IsBoundaryError(error))
        {
            Keep(app.Path, error is Refused refusal ? refusal.Message :
                "설치 목록이나 이전 보관 기록을 확인할 수 없어 앱과 기록을 남깁니다.", app.Bytes);
            Keep(metadata, "3D 앱 설치·실행 기록");
            return;
        }
        if (projectRemoval) projectRemovalManifest = manifest;
        if (manifest is null) return;
        if (OperatingSystem.IsWindows() && app.Simple && !app.Previous)
            transientWindowsAppLocks.Add(SingleInstanceLock.LockPathFor(app.Path));
        var sharedRecords = recordProofs.Values.Where(file => file.SharedWrite).ToArray();
        foreach (var managed in manifest.Files)
        {
            var path = SafePath.ResolveInside(app.Path, managed.Path);
            if ((!LogFileCleanup.HasProtectedComponent(path) || projectRemoval) && !OverlapsRuntimeData(path))
                FileEntry(path, "3D 앱의 manifest 관리 파일", digest: managed.Sha256, cleanupRoot: app.Path,
                    launcherFiles: false, appDataRoot: AppRemovalRoot(app, path), sharedRecords: sharedRecords,
                    expectedBytes: managed.Size);
        }
        foreach (var path in AppRecordPaths(app))
            FileEntry(path, AppRecordReason(app, path), order: 40, cleanupRoot: Path.GetDirectoryName(path), launcherFiles: false,
                appDataRoot: AppRemovalRoot(app, path), expectedFile: recordProofs.GetValueOrDefault(path));
        if (!projectRemoval) RecordUnmanagedAppFiles(app.Path);
    }

    private static string? AppRemovalRoot(InstalledAppFolder app, string path) => OperatingSystem.IsWindows() &&
        (Paths.Equals(app.Path, path) || SafePath.IsInside(app.Path, path, SafePath.FileSystemComparison)) ? app.Path : null;

    private bool AppIsShared(InstalledAppFolder app, InstalledAppInventory inventory, bool protectRegistrationFiles)
    {
        bool Shared(string path) => registrations.Shares(path, projectRemoval: protectRegistrationFiles);
        return registrations.Unknown.Count != 0 || Shared(app.Path) || Shared(app.Metadata!) ||
            protectRegistrationFiles && app.Previous && Shared(RemovalHostPath(app, inventory)) ||
            registrations.Shares(Resolve(config.StateRootDir)) || registrations.Shares(Resolve(config.InstallDir));
    }

    private static string AppRecordReason(InstalledAppFolder app, string path) => Paths.Equals(path, app.SwapJournal)
        ? "완료된 설치 교체 기록"
        : Paths.Equals(Path.GetDirectoryName(path), app.Metadata) && Path.GetFileName(path) is
            "installed-manifest.json" or "install-state.json" or "identity.json"
            ? "선택한 3D 앱의 설치 기록" : "선택한 3D 앱의 설치·실행 기록";

    private static IEnumerable<string> AppRecordPaths(InstalledAppFolder app)
    {
        var metadata = app.Metadata!;
        foreach (var name in new[] { "installed-manifest.json", "install-state.json", "identity.json" })
            yield return Path.Combine(metadata, name);
        if (OperatingSystem.IsWindows() && app.Previous && !app.Simple)
        {
            yield return Path.Combine(metadata, "backup-info.json");
            yield return Path.Combine(metadata, BackupManager.InventoryDigestFileName);
        }
        if (app.Previous) yield break;
        var stateDirectory = app.SwapJournal is null ? metadata : Path.GetDirectoryName(app.SwapJournal)!;
        foreach (var name in new[] { "transaction.json", "runtime-state.json", "app.pid" })
            yield return Path.Combine(stateDirectory, name);
        if (app.SwapJournal is { } swap) yield return swap;
    }

    private LauncherManifest? ReadAppManifest(InstalledAppFolder app, bool projectRemoval, Dictionary<string, UninstallFile> recordProofs,
        CancellationToken token, CancellationToken verification, LegacyRecheck? legacyRecheck)
    {
        var metadata = app.Metadata!;
        var manifestPath = Path.Combine(metadata, "installed-manifest.json");
        var statePath = Path.Combine(metadata, "install-state.json");
        if (OperatingSystem.IsWindows())
        {
            var (windowsManifest, manifestFile) = LogFileCleanup.ReadAppRemovalDocument<LauncherManifest>(manifestPath,
                LauncherSecurityConfig.MaximumManifestBytes, AppRemovalRoot(app, manifestPath));
            var (windowsState, stateFile) = LogFileCleanup.ReadAppRemovalDocument<InstallState>(statePath, 64 * 1024,
                AppRemovalRoot(app, statePath));
            recordProofs.Add(manifestPath, manifestFile);
            recordProofs.Add(statePath, stateFile);
            if (windowsState.ManifestSha256 is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit))
                throw new Refused("설치 목록과 상태 기록이 일치하지 않습니다. 먼저 설치 상태를 확인해 주세요.");
            if (app.Simple)
            {
                var markerPath = Path.Combine(metadata, "identity.json");
                var (marker, markerFile) = LogFileCleanup.ReadAppRemovalDocument<SimpleInstallLayout.Installation>(markerPath, 8192,
                    AppRemovalRoot(app, markerPath));
                if (!string.Equals(marker.ManifestSha256, manifestFile.Sha256, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(marker.StateSha256, stateFile.Sha256, StringComparison.OrdinalIgnoreCase) ||
                    marker.Release != new ReleaseSelection(app.Project, windowsState.Environment!, windowsState.Channel!, windowsState.Platform!, windowsState.Version))
                    throw new Refused("단순 폴더의 설치 기록이 서로 일치하지 않습니다. 먼저 설치 상태를 확인해 주세요.");
                recordProofs.Add(markerPath, markerFile);
            }
            foreach (var file in windowsManifest.Files ?? [])
                if (file?.Path is not { } path || Path.IsPathRooted(path) || path.Contains(':') || path.Split('/', '\\').Contains(".."))
                    throw new Refused("설치 목록에 허용되지 않는 경로가 있습니다. 먼저 설치 상태를 확인해 주세요.");
            var checkedManifest = CheckAppManifest(app, windowsManifest, windowsState);
            if (checkedManifest is not null && !string.Equals(digest, manifestFile.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                if (app.Simple) throw new Refused(AppRecordMismatch);
                if (projectRemoval)
                    VerifyLegacyManifestAsync(app, checkedManifest, digest, token, verification).GetAwaiter().GetResult();
                else
                    CheckLegacyManifest(app, checkedManifest, manifestFile.Sha256, digest, token, verification, legacyRecheck);
            }
            return checkedManifest;
        }
        UninstallFile manifestEvidence;
        UninstallFile? stateEvidence = null;
        try
        {
            manifestEvidence = LogFileCleanup.ReadUninstallFile(manifestPath);
            if (app.Simple) stateEvidence = LogFileCleanup.ReadUninstallFile(statePath);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsLinux())
        {
            Keep(app.Path, "설치 목록 또는 상태 파일의 소유자나 권한을 확인할 수 없어 앱을 남깁니다. " + metadata, app.Bytes);
            Keep(metadata, "3D 앱 설치·실행 기록");
            return null;
        }
        using var stateInput = UninstallRegistrations.Open(statePath);
        var state = JsonSerializer.Deserialize<InstallState>(stateInput, JsonFiles.Options);
        if (state?.ManifestSha256 is not { Length: 64 } hash || !hash.All(Uri.IsHexDigit))
            throw new InvalidDataException("설치 기록의 파일 목록이 일치하지 않습니다.");
        if (projectRemoval && !string.Equals(hash, manifestEvidence.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new Refused("설치 목록의 SHA-256이 설치 기록과 일치하지 않습니다.");
        if (app.Simple)
        {
            using var markerInput = UninstallRegistrations.Open(Path.Combine(metadata, "identity.json"));
            var marker = JsonSerializer.Deserialize<SimpleInstallLayout.Installation>(markerInput, JsonFiles.Options);
            if (!string.Equals(marker?.ManifestSha256, manifestEvidence.Sha256, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(marker?.StateSha256, stateEvidence!.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("단순 설치 기록의 파일 목록이 일치하지 않습니다.");
        }
        using var manifestInput = UninstallRegistrations.Open(manifestPath);
        var manifest = JsonSerializer.Deserialize<LauncherManifest>(manifestInput, JsonFiles.Options) ?? throw new InvalidDataException();
        return CheckAppManifest(app, manifest, state);
    }

    private void CheckLegacyManifest(InstalledAppFolder app, LauncherManifest manifest, string manifestSha256, string expected,
        CancellationToken token, CancellationToken verification, LegacyRecheck? recheck)
    {
        var check = new LegacyManifestCheck(manifestSha256, expected);
        try
        {
            if (recheck is not null)
            {
                var previous = recheck.Checks.GetValueOrDefault(app.Path);
                if (previous?.Refusal is { } reason) throw new Refused(reason);
                if (previous != check) throw new Refused(AppRecordMismatch);
                // Later reads verify local evidence again. Only the first approval read contacts the server.
                if (recheck.ReuseVerified) return;
            }
            VerifyLegacyManifestAsync(app, manifest, expected, token, verification).GetAwaiter().GetResult();
        }
        catch (Refused refusal)
        {
            check = check with { Refusal = refusal.Message };
            throw;
        }
        finally { legacyChecks[app.Path] = check; }
    }

    private async Task VerifyLegacyManifestAsync(InstalledAppFolder app, LauncherManifest installed, string expected,
        CancellationToken token, CancellationToken verification)
    {
        if (!config.RequireSignedManifests || app.Environment is null || app.Channel is null || app.Version is null)
            throw new Refused(AppRecordMismatch);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token, verification);
        deadline.CancelAfter(SecureHttpClientFactory.RequestTimeout(config));
        try
        {
            var authority = await LauncherPaths.LoadResolvedAsync(configuration, deadline.Token, readOnly: true);
            authority.ProjectId = app.Project;
            authority.TargetPlatform = config.TargetPlatform;
            authority.Environment = app.Environment;
            authority.Channel = app.Channel;
            authority.VersionPolicy = "exact";
            authority.RequestedVersion = app.Version;
            var installPath = string.IsNullOrWhiteSpace(authority.DistributionServerUrl)
                ? authority.Projects.FirstOrDefault(project => Paths.Equals(project.ProjectId, app.Project))?.InstallPath : null;
            LauncherPaths.ResolveInPlace(authority, configuration, installPath);
            using var http = SecureHttpClientFactory.Create(authority);
            if (!string.IsNullOrWhiteSpace(authority.CatalogUrl))
            {
                var catalog = await CatalogResolver.DownloadCatalogAsync(authority, http, cancellationToken: deadline.Token, recordTrust: false);
                if (!authority.CatalogAuthenticated) throw new Refused(AppRecordMismatch);
                DistributionRelease release;
                try { release = CatalogResolver.SelectRelease(catalog, authority); }
                catch (InvalidOperationException) { throw new Refused(LegacyReleaseUnavailable); }
                authority.ManifestUrl = release.ManifestUrl;
                authority.ManifestSignatureUrl = release.ManifestSignatureUrl;
            }
            var signed = await ManifestDownloader.DownloadAsync(authority, http, cancellationToken: deadline.Token);
            // Older versioned installs stored the original hash alongside a reserialized document.
            if (!signed.SignatureVerified || !string.Equals(expected, ResumeCache.Digest(signed.Json), StringComparison.OrdinalIgnoreCase) ||
                JsonSerializer.Serialize(installed, JsonFiles.Options) != JsonSerializer.Serialize(signed.Manifest, JsonFiles.Options))
                throw new Refused(AppRecordMismatch);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new Refused(LegacyConnectionFailed); }
        catch (HttpRequestException error) when (error.StatusCode is System.Net.HttpStatusCode.Unauthorized or
            System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone)
        { throw new Refused(LegacyReleaseUnavailable); }
        catch (Exception error) when (error is HttpRequestException or TimeoutException) { throw new Refused(LegacyConnectionFailed); }
        catch (Exception error) when (error is not Refused && (PortableUninstallFiles.IsBoundaryError(error) ||
            error is CryptographicException or FormatException)) { throw new Refused(AppRecordMismatch); }
    }

    private LauncherManifest? CheckAppManifest(InstalledAppFolder app, LauncherManifest manifest, InstallState state)
    {
        LauncherEngine.ValidateManifest(manifest);
        if (!Paths.Equals(manifest.AppId, app.Project))
        {
            Keep(app.Path, "설치 목록의 프로젝트가 일치하지 않아 앱과 기록을 남깁니다.", app.Bytes);
            Keep(app.Metadata!, "3D 앱 설치·실행 기록");
            return null;
        }
        if (manifest.Version != state.Version || manifest.Channel != state.Channel || manifest.Platform != state.Platform)
            throw new InvalidDataException("설치 버전과 관리 파일 목록이 일치하지 않습니다.");
        return manifest;
    }

    private static bool RequireAppStopped(InstalledAppFolder app, string metadata, string stateDirectory,
        bool recordsRetiring = false, bool scanAppExecutables = false)
    {
        var manifest = Path.Combine(metadata, "installed-manifest.json");
        var userFilesOnly = PortableUninstallFiles.Attributes(manifest) is null;
        if (userFilesOnly)
        {
            string?[] residualRecords = [Path.Combine(metadata, "install-state.json"), Path.Combine(metadata, "identity.json")];
            if (!app.Previous)
                residualRecords = [.. residualRecords, Path.Combine(stateDirectory, "transaction.json"),
                    Path.Combine(stateDirectory, "runtime-state.json"), Path.Combine(stateDirectory, "app.pid"), app.SwapJournal];
            if (!recordsRetiring && residualRecords.OfType<string>().Any(path => PortableUninstallFiles.Attributes(path).HasValue))
                throw new Refused("앱 설치 기록이 일부만 남아 있거나 작업이 끝나지 않았습니다. " + app.Path);
        }
        else if (!recordsRetiring && !app.Previous && PortableUninstallFiles.Attributes(Path.Combine(metadata, "install-state.json")) is null)
            throw new Refused("앱 설치 기록이 일부만 남아 있습니다. " + app.Path);
        if (!app.Previous)
        {
            var runtimePath = Path.Combine(stateDirectory, "runtime-state.json");
            if (PortableUninstallFiles.Attributes(runtimePath).HasValue)
            {
                var runtime = RuntimeStore.ReadRecord(runtimePath);
                if (runtime is null || runtime.InstallationId != RuntimeStore.InstallationId(new LauncherConfig { InstallDir = app.Path }))
                    throw new Refused("앱이 꺼졌는지 확인할 수 없습니다. " + app.Path);
                if (runtime.State != RuntimeState.Quiescent)
                    throw new Refused("3D 앱을 종료하고 실행 확인이 끝난 뒤 다시 실행하세요. " + app.Path);
            }
        }
        // Older imports and apps that have never been started may have no runtime record.
        // A direct process check covers those installs as well as out-of-band starts.
        if (OperatingSystem.IsLinux()) LinuxAdoptionPath.RequireNoRunningApp(app.Path, [], requireProcessView: true);
        if (OperatingSystem.IsWindows()) RequireNoWindowsAppProcess(app.Path, userFilesOnly || scanAppExecutables ? null : manifest);
        return userFilesOnly;
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void RequireNoWindowsAppProcess(string app, string? manifestPath)
    {
        IEnumerable<string> files;
        if (manifestPath is null)
        {
            _ = PortableUninstallFiles.Attributes(app);
            files = Directory.EnumerateFiles(app, "*.exe", new EnumerationOptions
            {
                RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
            });
        }
        else
        {
            using var input = File.OpenRead(manifestPath);
            if (input.Length > LauncherSecurityConfig.MaximumManifestBytes) throw new InvalidDataException();
            var manifest = JsonSerializer.Deserialize<LauncherManifest>(input, JsonFiles.Options) ?? throw new InvalidDataException();
            LauncherEngine.ValidateManifest(manifest);
            files = manifest.Files.Select(file => file.Path);
        }
        var names = files.Select(Path.GetFileName).OfType<string>()
            .Where(name => name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension).Distinct(Paths);
        var identity = LogDirectoryIdentity.Read(app);
        foreach (var image in UninstallProcesses.WindowsImages(names, app))
            if (SafePath.IsInside(app, image, SafePath.FileSystemComparison) ||
                UninstallProcesses.ImageIsInside(identity, image))
                throw new Refused("3D 앱을 종료하고 다시 실행하세요. " + image);
    }

    private static bool IsSha256(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);

    private bool OverlapsRuntimeData(string path) =>
        UninstallRegistrations.Overlap(RuntimeDataPolicy.DefaultRoot(), path) ||
        config.RuntimeData?.RootDirectory is { } configured && UninstallRegistrations.Overlap(Resolve(configured), path);

    private void RecordUnmanagedAppFiles(string rootPath)
    {
        var pending = new Stack<string>();
        pending.Push(rootPath);
        while (pending.TryPop(out var directory))
            Enumerate(directory, 0, path =>
            {
                if (entries.ContainsKey(path)) return;
                try
                {
                    if (!LogFileCleanup.HasProtectedComponent(path) && !OverlapsRuntimeData(path) &&
                        PortableUninstallFiles.Attributes(path) is { } type && (type & FileAttributes.Directory) != 0)
                        pending.Push(path);
                    else Keep(path, "사용자 파일·저장 데이터 또는 소유 미확인 파일");
                }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
                { Keep(path, "링크 또는 소유 미확인 경로"); }
            });
    }

    private string Resolve(string path) => LauncherPaths.ResolveConfigRelative(configuration, path);

    private void FileEntry(string path, string reason, int order = 0, string? digest = null, string? cleanupRoot = null,
        bool verifiedSlot = false, bool currentOwnerOnly = false, bool launcherFiles = true, bool legacyUpdateFile = false,
        string? appDataRoot = null, UninstallFile[]? sharedRecords = null, UninstallFile? expectedFile = null,
        long? expectedBytes = null)
    {
        try
        {
            if (PortableUninstallFiles.Attributes(path) is null)
            {
                if (expectedFile is not null) throw new Refused("설치 기록이 바뀌었습니다. 삭제 내용을 다시 확인하세요.");
                return;
            }
            if (!verifiedSlot && LauncherSlotPaths.Find(path) is not null)
            {
                Keep(path, "다른 런처 업데이트 슬롯의 파일");
                return;
            }
            var mountRoot = MountRootFor(path, cleanupRoot);
            var file = OperatingSystem.IsLinux() && legacyUpdateFile && legacyUpdate is not null
                ? LogFileCleanup.ReadLegacyUninstallFile(path, verifiedSlot, mountRoot!, legacyUpdate.Directories)
                : LogFileCleanup.ReadUninstallFile(path, verifiedSlot, mountRoot, currentOwnerOnly, appDataRoot,
                    bindPrivateAppAccess: sharedRecords is { Length: > 0 });
            if (expectedFile is not null && file != expectedFile)
                throw new Refused("설치 기록이 바뀌었습니다. 삭제 내용을 다시 확인하세요.");
            if (expectedBytes.HasValue && expectedBytes.Value != file.Bytes ||
                digest is not null && !string.Equals(digest, file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                Keep(path, ModifiedFileReason, file.Bytes, needsLauncherFileReview: launcherFiles);
                return;
            }
            if (sharedRecords is { Length: > 0 } && (file.ProtectedPermissions || LogFileCleanup.HasProtectedComponent(path) ||
                (!file.PrivateAppAccess && !RecordWritersCanDelete(sharedRecords, file))))
            {
                entries[path] = new(path, "공유 설치 기록만으로 지울 수 없는 보호 파일을 남깁니다.", file.Bytes, false)
                { File = file, OptionalAppFile = true };
                return;
            }
            if (OperatingSystem.IsLinux() && legacyUpdateFile) legacyUpdate?.RecordFile(path, file);
            entries[path] = Entry(file, reason, order);
            for (var dir = Path.GetDirectoryName(path); cleanupRoot is not null && dir is not null &&
                (Paths.Equals(dir, cleanupRoot) || SafePath.IsInside(cleanupRoot, dir, SafePath.FileSystemComparison));
                dir = Path.GetDirectoryName(dir))
            {
                if (launcherFiles) cleanupDirectories[dir] = true;
                else cleanupDirectories.TryAdd(dir, false);
                if (appDataRoot is not null) appCleanupRoots.TryAdd(dir, appDataRoot);
            }
        }
        catch (Exception error) when (IsSharingFailure(error))
        {
            entries[path] = new(path, "다른 작업에서 사용 중인 제거 대상입니다.", null, true) { Order = order };
        }
        catch (LogFileCleanup.AppRemovalOwnerException error) { Keep(path, error.Message); }
        catch (Exception error) when (error is not Refused && PortableUninstallFiles.IsBoundaryError(error))
        { Keep(path, Unverified, needsLauncherFileReview: launcherFiles); }
    }

    private static bool RecordWritersCanDelete(UninstallFile[] records, UninstallFile file)
    {
        if (file.WriteDeleteSids is not { Length: > 0 } allowed) return false;
        var sids = allowed.Split('|').ToHashSet(StringComparer.Ordinal);
        return records.All(record => record.SharedWriterSids is { Length: > 0 } writers && writers.Split('|').All(sids.Contains));
    }

    private string? MountRootFor(string path, string? fallback = null)
    {
        if (!OperatingSystem.IsLinux()) return null;
        if (Paths.Equals(root, path) || SafePath.IsInside(root, path, SafePath.FileSystemComparison)) return root;
        var state = Resolve(config.StateRootDir);
        return Paths.Equals(state, path) || SafePath.IsInside(state, path, SafePath.FileSystemComparison) ? state : fallback;
    }

    private static UninstallEntry Entry(UninstallFile file, string reason, int order) =>
        new(file.Path, reason, file.Bytes, true) { File = file, Order = order };

    private void Keep(string path, string reason, long? bytes = null, bool needsLauncherFileReview = false)
    {
        try
        {
            if (bytes is null && PortableUninstallFiles.Attributes(path) is { } attributes &&
                (attributes & FileAttributes.Directory) == 0)
                bytes = new FileInfo(path).Length;
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
        entries.TryAdd(path, new(path, reason, bytes, false) { NeedsLauncherFileReview = needsLauncherFileReview });
    }

    private void Block(string path, string reason) => blocks.Add($"{path} · {reason}");

    private static bool IsSharingFailure(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
            if (OperatingSystem.IsWindows() && (current is IOException && (current.HResult & 0xffff) is 32 or 33 ||
                    current is System.ComponentModel.Win32Exception { NativeErrorCode: 32 or 33 }) ||
                OperatingSystem.IsLinux() && current is System.ComponentModel.Win32Exception { NativeErrorCode: 11 })
                return true;
        return false;
    }

    private void Enumerate(string directory, int depth, Action<string> found, bool launcherFiles = false)
    {
        try
        {
            if (PortableUninstallFiles.Attributes(directory) is not { } attributes || (attributes & FileAttributes.Directory) == 0) return;
            if (OperatingSystem.IsLinux() && LogMountBoundary.FindNotice(directory, []) is not null)
            {
                Keep(directory, "마운트 아래 경로를 보존합니다.");
                return;
            }
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                found(path);
                if (depth > 0 && PortableUninstallFiles.Attributes(path) is { } type && (type & FileAttributes.Directory) != 0)
                    Enumerate(path, depth - 1, found, launcherFiles);
            }
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        { Keep(directory, Unverified, needsLauncherFileReview: launcherFiles); }
    }
}
