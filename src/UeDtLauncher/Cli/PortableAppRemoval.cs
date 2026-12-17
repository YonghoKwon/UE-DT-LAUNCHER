using System.Text.Json;

namespace UeDtLauncher;

internal sealed partial class PortableUninstall
{
    internal sealed record AppRemovalItem(string Path, long? Bytes, string Reason, UninstallFile? File,
        bool Optional = false, bool Changed = false, bool Record = false, bool Unavailable = false)
    {
        internal bool Selected(bool includeData) => (File is not null || Unavailable) && (!Optional || includeData);
    }

    internal sealed record AppRemovalTarget(InstalledAppFolder App, string? Identity, string? Block,
        InstalledAppRemovalState.Record? Prior, AppRemovalItem[] Items, Dictionary<string, string> Directories)
    {
        internal string? PreservedPath { get; init; }
        internal SimpleFolderSwap.Journal? CommittedSwap { get; init; }
    }

    internal sealed record AppRemovalPlan(string Project, string? SelectedPath, UninstallFile Configuration,
        AppRemovalTarget[] Targets);

    internal sealed record AppRemovalResult(long RemovedBytes, AppRemovalItem[] Remaining, string[] Folders, bool Incomplete);

    internal AppRemovalPlan ReadAppRemoval(string project, string? selectedPath, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var verification = new CancellationTokenSource(LegacyVerificationBudget);
        var settings = ReadRemovalConfiguration();
        var inventory = ReadAppRemovalInventory(token);
        var targets = inventory.Folders.Where(app => Paths.Equals(app.Project, project) &&
            (selectedPath is null || Paths.Equals(app.Path, selectedPath)) &&
            !app.RemovalComplete &&
            (app.Status != InstalledAppStatus.FolderMissing || app.RecordConfirmed)).ToArray();
        if (targets.Length == 0) throw new Refused("선택한 설치 폴더가 바뀌었습니다. 설치 정보를 다시 확인하세요.");
        var plans = targets.Select(app => ReadRemovalTarget(app, inventory, token, verification.Token)).ToArray();
        if (selectedPath is null && inventory.BlockedPaths.Count != 0)
            throw new Refused("모든 설치 폴더를 확인할 수 없습니다. 설치 위치와 접근 권한을 확인하세요.");
        if (ReadRemovalConfiguration() != settings) throw ChangedRemoval();
        return new(project, selectedPath, settings, plans);
    }

    private UninstallFile ReadRemovalConfiguration()
    {
        try { return LogFileCleanup.ReadUninstallFile(configuration); }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        { throw new Refused("현재 Windows 계정의 보호된 등록 설정을 확인할 수 없습니다. 앱을 설치한 등록으로 다시 열어 주세요."); }
    }

    private readonly List<InstalledAppInventory.ResumeLocation> removalLocations = [];

    private InstalledAppInventory ReadAppRemovalInventory(CancellationToken token)
    {
        using (var input = UninstallRegistrations.Open(configuration))
            config = UninstallRegistrations.ReadConfiguration(input);
        if (config.IsManagedDeployment || LauncherUpdateStartup.IsManagedRoot(root))
            throw new Refused("관리형 설치입니다. 관리자에게 문의하세요.");
        RefreshRemovalRegistrations();
        removalLocations.Clear();
        return InstalledAppInventory.Read(configuration, token, removalLocations);
    }

    private void RefreshRemovalRegistrations()
    {
        registrations = new(configuration, root, windowsAccount);
        registrations.Discover();
    }

    private AppRemovalTarget ReadRemovalTarget(InstalledAppFolder app, InstalledAppInventory inventory, CancellationToken token,
        CancellationToken verification, bool lockHeld = false)
    {
        entries.Clear();
        blocks.Clear();
        lockPaths.Clear();
        cleanupDirectories.Clear();
        projectRemovalManifest = null;
        try
        {
            token.ThrowIfCancellationRequested();
            if (app.Metadata is null)
                throw new Refused("설치 기록을 확인할 수 없습니다.");
            if (AppIsShared(app, inventory, protectRegistrationFiles: true))
                throw new Refused("다른 등록이 함께 쓰거나 공유 여부를 확인할 수 없습니다.");
            if (OverlapsRuntimeData(app.Path) || Paths.Equals(root, app.Path) ||
                SafePath.IsInside(app.Path, root, SafePath.FileSystemComparison) ||
                UninstallRegistrations.Overlap(configuration, app.Path) ||
                UninstallRegistrations.Overlap(Resolve(config.LogDir), app.Path) ||
                ConfiguredLocationOverlaps(app) ||
                inventory.Folders.Any(other => !Paths.Equals(other.Path, app.Path) &&
                    UninstallRegistrations.Overlap(app.Path, other.Path)))
                throw new Refused("다른 설치 또는 보호 폴더와 경로가 겹칩니다.");

            var host = RemovalLockOwner(app, inventory);
            var state = host.SwapJournal is { } swap ? Path.GetDirectoryName(swap)! : host.Previous
                ? Path.GetDirectoryName(Path.GetDirectoryName(host.Path))! : host.Metadata!;
            RequireNoRunningRemovalOperation(app, host);
            var committedSwap = ReadRemovalSwap(host.SwapJournal);
            RequireNoRemovalRecovery(state, app.Simple || string.IsNullOrWhiteSpace(config.DistributionServerUrl));
            RequireNoVersionedReinstall(host, removalLocations);
            if (!app.RecordConfirmed || app.Version is null)
                throw new Refused("설치 기록을 확인할 수 없습니다.");
            var lockPath = AppRemovalLock(app, inventory);
            if (!lockHeld && PortableUninstallFiles.Attributes(lockPath) is not null)
            {
                try { using var probe = File.Open(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { throw new Refused("설치 폴더를 사용하는 작업이 진행 중입니다. 작업이 끝난 뒤 다시 시도하세요.\n" +
                    $"{host.Path}\n마지막 단계 확인 필요 · 마지막 기록 시각 확인 필요"); }
            }

            var identity = PortableUninstallFiles.DirectoryIdentity(app.Path, appDataRoot: app.Path);
            var prior = InstalledAppRemovalState.Read(InstalledAppRemovalState.Marker(app), app.Path);
            if (prior is { Complete: true } && !File.Exists(Path.Combine(app.Metadata, "install-state.json")))
                throw new Refused("설치 삭제가 끝났습니다.");
            if (prior is { Complete: true }) prior = null;
            if (prior is not null && (prior.DirectoryIdentity != identity || !Paths.Equals(prior.Release.ProjectId, app.Project) ||
                prior.Release.Version != app.Version || prior.Release.Channel != app.Channel || prior.Release.Environment != app.Environment))
                throw ChangedRemoval();
            if (!Paths.Equals(host.Path, app.Path) && Directory.Exists(host.Path))
            {
                var hostMarker = InstalledAppRemovalState.Read(InstalledAppRemovalState.Marker(host), host.Path);
                _ = RequireAppStopped(host, host.Metadata!, state, recordsRetiring: hostMarker?.Records is not null, scanAppExecutables: true);
            }

            Dictionary<string, AppRemovalItem> items = new(Paths);
            var recordPaths = AppRecordPaths(app).ToHashSet(Paths);
            if (prior?.Records is { } retiring)
            {
                _ = RequireAppStopped(app, app.Metadata, app.SwapJournal is null ? app.Metadata : Path.GetDirectoryName(app.SwapJournal)!,
                    recordsRetiring: true, scanAppExecutables: true);
                foreach (var file in retiring)
                {
                    if (!recordPaths.Contains(file.Path) || file.VerifiedSlot || file.MountRoot is not null ||
                        file.AppDataRoot is not null && !Paths.Equals(file.AppDataRoot, AppRemovalRoot(app, file.Path)))
                        throw ChangedRemoval();
                    if (PortableUninstallFiles.Attributes(file.Path) is not null)
                        items.Add(file.Path, new(file.Path, file.Bytes, "설치 기록", file, Record: true));
                }
            }
            else
            {
                if (app.Simple && Directory.EnumerateFileSystemEntries(app.Metadata).Any(path => !recordPaths.Contains(path)))
                    throw new Refused("단순 폴더의 설치 기록에 예상하지 않은 파일이 있습니다.");
                ReadApplication(app, inventory, ownsJournal: !app.Previous, token, verification, projectRemoval: true);
                if (blocks.Count != 0) throw new Refused(blocks.First());
                if (entries.TryGetValue(app.Path, out var kept)) throw new Refused(kept.Reason);
                var manifest = projectRemovalManifest ?? throw ChangedRemoval();
                foreach (var entry in entries.Values)
                {
                    var record = recordPaths.Contains(entry.Path);
                    var changed = !record && !entry.Remove && entry.Reason == ModifiedFileReason;
                    if (record && entry.File is null) throw new Refused("설치 기록을 읽거나 지울 수 없습니다. " + entry.Path);
                    items.Add(entry.Path, new(entry.Path, entry.Bytes, entry.Reason,
                        changed ? LogFileCleanup.ReadUninstallFile(entry.Path, appDataRoot: app.Path) : entry.File,
                        Optional: changed || entry.OptionalAppFile, Changed: changed, Record: record, Unavailable: entry.Remove && entry.File is null));
                }
                if (!items.ContainsKey(Path.Combine(app.Metadata, "install-state.json")) ||
                    !items.ContainsKey(Path.Combine(app.Metadata, "installed-manifest.json")) || manifest.Version != app.Version)
                    throw ChangedRemoval();
            }

            var directories = new Dictionary<string, string>(Paths) { [app.Path] = identity };
            if (app.Simple || app.Previous) AddRemovalDirectory(app.Metadata, app.Path, directories);
            ScanRemovalItems(app, items, directories, recordPaths, token);
            return new(app, identity, null, prior, items.Values.OrderBy(item => item.Path, Paths).ToArray(), directories)
            {
                PreservedPath = app.Previous ? PreservationPath(app, identity) : null,
                CommittedSwap = committedSwap
            };
        }
        catch (Refused error) { return new(app, null, error.Message, null, [], new(Paths)); }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        {
            var reason = error switch
            {
                LogFileCleanup.AppRemovalOwnerException owner => owner.Message,
                LogFileCleanup.BoundaryException boundary => boundary.Message,
                LauncherUpdateDirectoryAccessException => "설치 기록 폴더의 소유자나 권한을 확인할 수 없습니다. 설치한 계정으로 확인해 주세요.",
                UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception { NativeErrorCode: 5 } =>
                    "앱 폴더나 기록에 접근할 수 없습니다. 설치한 Windows 계정과 폴더 권한을 확인해 주세요.",
                FileNotFoundException or DirectoryNotFoundException or JsonException or InvalidDataException or ArgumentException or InvalidOperationException =>
                    "설치 기록이 없거나 읽을 수 없습니다. 먼저 앱 설치 상태를 확인해 주세요.",
                _ => "앱 파일 또는 폴더의 상태를 확인할 수 없습니다. 사용 중인 프로그램을 닫고 경로를 확인해 주세요."
            };
            return new(app, null, reason, null, [], new(Paths));
        }
    }

    private static string PreservationPath(InstalledAppFolder app, string identity)
    {
        var root = app.Path;
        if (app.Simple)
        {
            var name = Path.GetFileName(root);
            var preserved = name.LastIndexOf(".preserved-", StringComparison.OrdinalIgnoreCase);
            if (preserved > 0 && Guid.TryParseExact(name[(preserved + ".preserved-".Length)..], "N", out _)) return root;
            var previous = name.LastIndexOf(".previous", StringComparison.OrdinalIgnoreCase);
            if (previous <= 0) throw ChangedRemoval();
            root = Path.Combine(Path.GetDirectoryName(root)!, name[..previous]);
        }
        return SimpleFolderSwap.Preserved(root, PortableInstallLocations.PathIdentity(app.Path + "\n" + identity));
    }

    private bool ConfiguredLocationOverlaps(InstalledAppFolder app)
    {
        if (string.IsNullOrWhiteSpace(config.DistributionServerUrl) && config.Projects.Any(project =>
            !Paths.Equals(project.ProjectId, app.Project) &&
            UninstallRegistrations.Overlap(app.Path, Resolve(project.InstallPath ?? config.InstallDir)))) return true;
        var locations = config.PortableInstallLocations;
        if (locations is null) return false;
        var exact = 0;
        foreach (var (key, _) in locations)
        {
            var location = PortableInstallLocations.Find(config, key, config.TargetPlatform);
            if (location is null || !UninstallRegistrations.Overlap(app.Path, location.InstallDirectory)) continue;
            if (!Paths.Equals(app.Path, location.InstallDirectory) || ++exact > 1) return true;
            var parts = key.Split('/');
            var project = parts.Length switch { 6 => parts[2], 3 => parts[1], _ => parts[0] };
            if (!Paths.Equals(project, app.Project)) return true;
        }
        return false;
    }

    private void ScanRemovalItems(InstalledAppFolder app, Dictionary<string, AppRemovalItem> items,
        Dictionary<string, string> directories, HashSet<string> records, CancellationToken token)
    {
        var pending = new Stack<string>();
        pending.Push(app.Path);
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                if (items.ContainsKey(path) || records.Contains(path) || Paths.Equals(path, app.Metadata)) continue;
                try
                {
                    if (OverlapsRuntimeData(path) || LauncherSlotPaths.Find(path) is not null)
                        throw new Refused("보호 폴더 또는 파일을 남깁니다.");
                    var attributes = PortableUninstallFiles.Attributes(path);
                    if (attributes is null) continue;
                    if ((attributes.Value & FileAttributes.Directory) != 0)
                    {
                        AddRemovalDirectory(path, app.Path, directories);
                        pending.Push(path);
                        continue;
                    }
                    var file = LogFileCleanup.ReadUninstallFile(path, appDataRoot: app.Path);
                    items.Add(path, new(path, file.Bytes, "앱이 만든 파일", file, Optional: true));
                }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
                {
                    var reason = error is Refused or LogFileCleanup.AppRemovalOwnerException or LogFileCleanup.BoundaryException
                        ? error.Message : "파일을 읽을 수 없습니다. 위치와 권한을 확인해 주세요.";
                    items.Add(path, new(path, null, reason, null, Optional: true, Unavailable: IsSharingFailure(error)));
                }
            }
        }
    }

    private static void AddRemovalDirectory(string path, string app, Dictionary<string, string> directories)
    {
        if (PortableUninstallFiles.Attributes(path) is not null)
            directories.Add(path, PortableUninstallFiles.DirectoryIdentity(path, appDataRoot: app));
    }

    private void RequireNoRunningRemovalOperation(InstalledAppFolder app, InstalledAppFolder host)
    {
        var selections = new[] { app, host }.Where(folder => folder.Version is not null)
            .Select(folder => new ReleaseSelection(folder.Project, folder.Environment!, folder.Channel!, config.TargetPlatform, folder.Version!))
            .Distinct().ToArray();
        var registry = new OperationRegistry(Path.Combine(Resolve(config.StateRootDir), "operations"));
        var (blocked, operation) = registry.FindRunningAppOperation(RuntimeIdentities.Current(), selections);
        if (!blocked) return;
        const string action = "설치·업데이트·복구 작업이 진행 중입니다. 작업이 끝난 뒤 다시 시도하세요.";
        if (operation is null) throw new Refused(action);
        var kind = operation.Command == "repair" ? "복구" : "설치·업데이트";
        var phase = operation.Phase switch
        {
            "Pending" => "대기", "Downloading" => "다운로드", "Applying" => "파일 적용", "Cancelling" => "중단 요청",
            "Cancelled" => "중단 완료", "Failed" => "실패", "Completed" => "완료", _ => "확인 필요"
        };
        var release = operation.Selection is { } selection ? $" · {selection.Version}" : "";
        throw new Refused($"{action}\n{kind} 작업 {operation.Id}{release}\n" +
            $"마지막 단계 {phase} · 마지막 기록 시각 {RemovalTimestamp(operation.UpdatedAtUtc)}");
    }

    private static SimpleFolderSwap.Journal? ReadRemovalSwap(string? swap)
    {
        if (swap is not null && ReadRecovery<SimpleFolderSwap.Journal>(swap, 8192) is { } journal)
        {
            try { SimpleFolderSwap.Validate(journal); }
            catch (InvalidDataException) { throw Recovery(swap, "교체 기록 확인 필요"); }
            if (!journal.Committed) throw Recovery(swap, journal.Rollback ? "이전 버전 복원" : "설치 폴더 교체", journal.Attempt);
            return journal;
        }
        return null;
    }

    private static void RequireNoRemovalRecovery(string state, bool checkLocalReinstall)
    {
        var transaction = Path.Combine(state, "transaction.json");
        if (ReadRecovery<UpdateTransactionJournal>(transaction, BackupManager.MaxBackupMetadataBytes) is { } update &&
            update.Status is not (UpdateTransactionStatus.Committed or UpdateTransactionStatus.RolledBack))
            throw Recovery(transaction, update.Status switch
            {
                UpdateTransactionStatus.Prepared => "교체 준비",
                UpdateTransactionStatus.Applying => "파일 적용",
                _ => "설치 기록 확인 필요"
            }, update.TransactionId);

        if (checkLocalReinstall)
        {
            var reinstall = Path.Combine(state, "reinstall.json");
            if (ReadRecovery<Gui.PortableInstallLocation.ReinstallIntent>(reinstall, 8192) is { } intent)
                throw ReinstallRecovery(reinstall, intent);
        }
    }

    private void RequireNoVersionedReinstall(InstalledAppFolder host, IReadOnlyList<InstalledAppInventory.ResumeLocation> locations)
    {
        if (host.Simple || host.Environment is null || host.Channel is null) return;
        var sourceId = VersionedReinstallHistory.InstallationId(host.Path);
        var resolved = config.CopyForSimpleWork();
        resolved.StateRootDir = Resolve(config.StateRootDir);
        resolved.VersionedInstallRoot = Resolve(config.InstallDir);
        foreach (var location in locations.Where(location => location.Release is not null &&
            Paths.Equals(location.Project, host.Project) && Paths.Equals(location.Environment, host.Environment) &&
            Paths.Equals(location.Channel, host.Channel)).GroupBy(location => location.Release!))
        {
            var currentJournal = Path.Combine(VersionedReleasePaths.StateDirectory(resolved, location.Key), "reinstall.json");
            (VersionedReinstallHistory.Entry[] Entries, HashSet<string> Completed) history;
            try { history = VersionedReinstallHistory.Read(resolved, location.Key, UnreadableReinstallJournal); }
            catch (Exception error) when (error is not Refused && PortableUninstallFiles.IsBoundaryError(error))
            {
                var historyDirectory = Path.Combine(resolved.StateRootDir, location.Key.ReleaseId);
                throw Recovery(historyDirectory, "재설치 기록 확인 필요",
                    action: $"재설치 이력 목록을 확인할 수 없습니다. 관리자에게 다음 폴더를 확인해 달라고 요청하세요.\n{historyDirectory}");
            }

            var hostJournals = location.Where(candidate => Paths.Equals(candidate.AppPath, host.Path))
                .Select(candidate => Path.Combine(candidate.StateDirectory, "reinstall.json")).ToHashSet(Paths);
            foreach (var entry in history.Entries)
            {
                if (history.Completed.Contains(entry.Path) ||
                    !Paths.Equals(entry.Intent.SourceId, sourceId) && !hostJournals.Contains(entry.Path)) continue;
                if (Paths.Equals(entry.Path, currentJournal)) throw ReinstallRecovery(entry.Path, entry.Intent);
                throw Recovery(entry.Path, "이전 재설치 완료 여부 확인 필요", entry.Intent.Generation,
                    "이 창을 닫고 현재 설치 위치와 이전 재설치 기록을 관리자에게 확인해 주세요. " + entry.Path);
            }
        }
    }

    private static Refused UnreadableReinstallJournal(string path, Exception error)
    {
        var reason = error is JsonException or InvalidDataException or ArgumentException
            ? "재설치 기록 형식이 올바르지 않습니다."
            : "재설치 기록을 읽을 수 없습니다.";
        return Recovery(path, "재설치 기록 확인 필요",
            action: $"{reason} 관리자에게 다음 파일을 확인해 달라고 요청하세요.\n{path}");
    }

    private static Refused ReinstallRecovery(string path, Gui.PortableInstallLocation.ReinstallIntent intent) =>
        Recovery(path, intent.Verified ? "재설치 파일 확인 완료" : "재설치 준비", intent.Generation,
            "이 창에서 삭제를 취소하고, 설치 위치에서 같은 폴더를 선택해 재설치를 마친 뒤 다시 시도하세요.");

    private static T? ReadRecovery<T>(string path, int limit) where T : class
    {
        try
        {
            if (PortableUninstallFiles.Attributes(path) is null) return null;
            using var input = UninstallRegistrations.Open(path);
            if (input.Length > limit) throw new InvalidDataException();
            return JsonSerializer.Deserialize<T>(input, JsonFiles.Options) ?? throw new InvalidDataException();
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        { throw Recovery(path, "복구 기록 확인 필요", action: "앱을 설치한 계정에서 설치 상태와 기록의 접근 권한을 확인해 주세요."); }
    }

    private static Refused Recovery(string path, string phase, string? id = null,
        string action = "기존 위치에서 설치 또는 복구를 마친 뒤 다시 시도하세요.")
    {
        var time = "확인 필요";
        try
        {
            if (PortableUninstallFiles.Attributes(path) is not null)
                time = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz");
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
        return new($"복구가 필요한 설치 기록이 있습니다. {action}\n{Path.GetFileName(path)} {id}\n마지막 단계 {phase} · 마지막 기록 시각 {time}");
    }

    private static string RemovalTimestamp(string value) => DateTimeOffset.TryParse(value, out var time)
        ? time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz") : "확인 필요";

    private static InstalledAppFolder RemovalLockOwner(InstalledAppFolder app, InstalledAppInventory inventory)
    {
        if (!app.Previous) return app;
        return inventory.Folders.FirstOrDefault(other => !other.Previous && (app.Simple
            ? Paths.Equals(app.SwapJournal, other.SwapJournal)
            : Paths.Equals(Path.GetDirectoryName(Path.GetDirectoryName(app.Path)), other.Metadata))) ?? app;
    }

    private static string AppRemovalLock(InstalledAppFolder app, InstalledAppInventory inventory)
    {
        var host = RemovalLockOwner(app, inventory);
        if (app.Simple) return SingleInstanceLock.LockPathFor(RemovalHostPath(app, inventory));
        var metadata = !host.Previous ? host.Metadata! : Path.GetDirectoryName(Path.GetDirectoryName(app.Path))!;
        return Path.Combine(metadata, "update.lock");
    }

    private static string RemovalHostPath(InstalledAppFolder app, InstalledAppInventory inventory)
    {
        var host = RemovalLockOwner(app, inventory);
        if (!host.Previous || !app.Simple) return host.Path;
        var name = Path.GetFileName(app.Path);
        var index = name.LastIndexOf(".previous", StringComparison.OrdinalIgnoreCase);
        if (index < 0) index = name.LastIndexOf(".preserved-", StringComparison.OrdinalIgnoreCase);
        if (index <= 0) throw ChangedRemoval();
        return Path.Combine(Path.GetDirectoryName(app.Path)!, name[..index]);
    }

    private static Refused ChangedRemoval() => new("설치 위치나 파일이 바뀌었습니다. 삭제 내용을 다시 확인하세요.");

    internal AppRemovalResult ApplyAppRemoval(AppRemovalPlan approved, bool includeData)
    {
        using var verification = new CancellationTokenSource(LegacyVerificationBudget);
        using var settings = File.Open(configuration, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (ReadRemovalConfiguration() != approved.Configuration) throw ChangedRemoval();
        var inventory = ReadAppRemovalInventory(CancellationToken.None);
        var remaining = new List<AppRemovalItem>();
        var folders = new HashSet<string>(Paths);
        long bytes = 0;
        var incomplete = false;
        foreach (var plan in approved.Targets.OrderByDescending(target => target.App.Previous))
        {
            try
            {
                if (plan.Block is not null) throw new Refused(plan.Block);
                var app = MatchRemovalTarget(inventory, plan.App);
                var path = AppRemovalLock(app, inventory);
                _ = PortableUninstallFiles.Attributes(path);
                using var held = SingleInstanceLock.Acquire(path);
                inventory = ReadAppRemovalInventory(CancellationToken.None);
                app = MatchRemovalTarget(inventory, plan.App);
                if (!Paths.Equals(path, AppRemovalLock(app, inventory))) throw ChangedRemoval();
                var current = ReadRemovalTarget(app, inventory, CancellationToken.None, verification.Token, lockHeld: true);
                RequireApprovedRemovalTarget(plan, current);
                if (current.CommittedSwap is { } swap)
                {
                    if (swap != plan.CommittedSwap) throw ChangedRemoval();
                    CompleteRemovalSwap(app, inventory, swap);
                    inventory = ReadAppRemovalInventory(CancellationToken.None);
                    app = MatchRemovalTarget(inventory, plan.App);
                    if (!Paths.Equals(path, AppRemovalLock(app, inventory))) throw ChangedRemoval();
                    current = ReadRemovalTarget(app, inventory, CancellationToken.None, verification.Token, lockHeld: true);
                    RequireApprovedRemovalTarget(plan, current);
                    if (current.CommittedSwap is not null) throw ChangedRemoval();
                }
                var result = ApplyRemovalTarget(plan, current, includeData);
                bytes += result.RemovedBytes;
                remaining.AddRange(result.Remaining);
                folders.UnionWith(result.Folders);
                incomplete |= result.Incomplete;
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
            {
                incomplete = true;
                remaining.Add(new(plan.App.Path, null, error is Refused refusal ? refusal.Message :
                    "설치·업데이트 작업 또는 다른 프로그램이 사용 중입니다. 작업이 끝난 뒤 다시 시도하세요.", null));
            }
            if (Directory.Exists(plan.App.Path)) folders.Add(plan.App.Path);
        }

        if (approved.SelectedPath is null)
            foreach (var app in inventory.Folders.Where(folder => Paths.Equals(folder.Project, approved.Project) &&
                folder.RecordConfirmed && !approved.Targets.Any(target => Paths.Equals(folder.Path, target.App.Path))))
            {
                remaining.Add(new(app.Path, app.Bytes, "확인 뒤 발견한 설치를 남겼습니다. 목록을 다시 확인하세요.", null));
                folders.Add(app.Path);
                incomplete = true;
            }
        return new(bytes, remaining.ToArray(), folders.ToArray(), incomplete);
    }

    private static InstalledAppFolder MatchRemovalTarget(InstalledAppInventory inventory, InstalledAppFolder approved) =>
        inventory.Folders.SingleOrDefault(item => Paths.Equals(item.Path, approved.Path) &&
            Paths.Equals(item.Project, approved.Project) && item.Version == approved.Version && item.Previous == approved.Previous &&
            Paths.Equals(item.Metadata, approved.Metadata) && Paths.Equals(item.SwapJournal, approved.SwapJournal)) ?? throw ChangedRemoval();

    private static void RequireApprovedRemovalTarget(AppRemovalTarget plan, AppRemovalTarget current)
    {
        if (current.Block is not null) throw new Refused(current.Block);
        if (current.Identity != plan.Identity || !SameRemovalPhase(current.Prior, plan.Prior)) throw ChangedRemoval();
    }

    private void CompleteRemovalSwap(InstalledAppFolder app, InstalledAppInventory inventory, SimpleFolderSwap.Journal swap)
    {
        var host = RemovalLockOwner(app, inventory);
        var journal = host.SwapJournal!;
        const string phase = "완료된 설치 교체 정리";
        const string action = "설치 기록을 사용 중인 프로그램을 닫고 다시 시도하세요. 계속 막히면 설치 상태를 확인해 주세요.";
        try
        {
            var bound = config.CopyForSimpleWork();
            LauncherPaths.ResolveInPlace(bound, configuration);
            VersionedReleasePaths.Bind(bound, new(host.Project, host.Environment!, host.Channel!, config.TargetPlatform, host.Version!));
            if (bound.SimpleLayout is not { } layout || !Paths.Equals(layout.Root, host.Path) || !Paths.Equals(layout.JournalPath, journal))
                throw new InvalidDataException();
            if (ReadRemovalSwap(journal) != swap) throw ChangedRemoval();
            _ = SimpleFolderSwap.Recover(layout, config: bound);
            if (PortableUninstallFiles.Attributes(journal) is not null) throw new IOException();
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        { throw Recovery(journal, phase, swap.Attempt, action); }
    }

    private static bool SameRemovalPhase(InstalledAppRemovalState.Record? current, InstalledAppRemovalState.Record? approved) =>
        current?.Release == approved?.Release && current?.DirectoryIdentity == approved?.DirectoryIdentity &&
        current?.Complete == approved?.Complete && (current?.Records ?? []).SequenceEqual(approved?.Records ?? []);

    private AppRemovalResult ApplyRemovalTarget(AppRemovalTarget plan, AppRemovalTarget current, bool includeData)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var app = current.App;
        var marker = InstalledAppRemovalState.Marker(app);
        var state = current.Prior ?? new(app.Path, new(app.Project, app.Environment!, app.Channel!, config.TargetPlatform, app.Version!),
            current.Identity!);
        state.Release.Validate();
        var remaining = new List<AppRemovalItem>();
        var changed = false;
        long bytes = 0;
        var approved = plan.Items.ToDictionary(item => item.Path, Paths);
        var currentRecords = current.Items.Where(item => item.Record).ToArray();
        var retiring = currentRecords.Where(item => approved.TryGetValue(item.Path, out var listed) &&
            item.File is not null && item.File == listed.File).Select(item => item.File!).ToArray();
        if (retiring.Length != currentRecords.Length) throw ChangedRemoval();

        if (current.Prior is null) WriteAppRemoval(marker, state);
        foreach (var item in current.Items.Where(item => !item.Record))
        {
            if (!approved.TryGetValue(item.Path, out var listed))
            {
                remaining.Add(item with { Reason = "확인 뒤 생긴 파일을 남겼습니다." });
                changed = true;
            }
            else if (!listed.Selected(includeData)) remaining.Add(item);
            else if (listed.File is null || listed.File != item.File || !RemoveApprovedFile(listed))
            {
                remaining.Add(item with { Reason = "사용 중이거나 확인 뒤 바뀐 파일을 남겼습니다. 다시 시도하세요." });
                changed = true;
            }
            else bytes += listed.Bytes ?? 0;
        }

        if (!changed)
        {
            if (state.Records is null)
            {
                state = state with { Records = retiring };
                WriteAppRemoval(marker, state);
            }
            foreach (var item in currentRecords)
            {
                if (RemoveApprovedFile(item)) bytes += item.Bytes ?? 0;
                else
                {
                    remaining.Add(item with { Reason = "사용 중이거나 확인 뒤 바뀐 설치 기록을 남겼습니다. 다시 시도하세요." });
                    changed = true;
                }
            }
        }
        else
        {
            remaining.AddRange(currentRecords.Select(item => item with { Reason = "부분 정리로 설치 기록을 남겼습니다." }));
        }

        // Keep the retry record until the final inventory has accounted for files created during removal.
        if (Directory.Exists(app.Path))
        {
            var residual = new Dictionary<string, AppRemovalItem>(Paths);
            ScanRemovalItems(app, residual, new(Paths), AppRecordPaths(app).ToHashSet(Paths), CancellationToken.None);
            foreach (var item in residual.Values.Where(item => !remaining.Any(entry => Paths.Equals(entry.Path, item.Path))))
            {
                remaining.Add(item with { Reason = "삭제 중 생긴 파일을 남겼습니다." });
                changed = true;
            }
        }
        foreach (var (directory, identity) in plan.Directories.Where(pair => !Paths.Equals(pair.Key, app.Path))
            .OrderByDescending(pair => pair.Key.Length))
        {
            if (changed && (Paths.Equals(directory, app.Path) || Paths.Equals(directory, app.Metadata))) continue;
            try { PortableUninstallFiles.DeleteEmptyDirectory(directory, identity, appDataRoot: app.Path); }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
            {
                remaining.Add(new(directory, null, "빈 폴더를 정리할 수 없습니다.", null));
                changed = true;
            }
        }

        if (!changed && (app.Simple || app.Previous) && PortableUninstallFiles.Attributes(app.Metadata!) is not null)
        {
            remaining.Add(new(app.Metadata!, null, "설치 기록 폴더를 정리할 수 없습니다. 확인 뒤 다시 시도하세요.", null));
            changed = true;
        }

        string? preserved = null;
        if (!changed && current.PreservedPath is { } destination && Directory.EnumerateFileSystemEntries(app.Path).Any())
        {
            try
            {
                if (!Paths.Equals(destination, plan.PreservedPath) || registrations.Shares(destination, projectRemoval: true) ||
                    OverlapsRuntimeData(destination)) throw ChangedRemoval();
                if (!Paths.Equals(app.Path, destination))
                    PortableUninstallFiles.PreserveSiblingDirectory(app.Path, destination, current.Identity!, appDataRoot: app.Path);
                preserved = destination;
                for (var i = 0; i < remaining.Count; i++)
                    remaining[i] = remaining[i] with { Path = Path.Combine(destination, Path.GetRelativePath(app.Path, remaining[i].Path)) };
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
            {
                remaining.Add(new(app.Path, null, "보관 폴더 이름을 바꾸지 못했습니다. 파일을 쓰는 프로그램을 닫고 다시 시도하세요.", null));
                changed = true;
            }
        }

        if (!changed)
        {
            WriteAppRemoval(marker, state with { Records = null, Complete = true });
            if (preserved is null)
            {
                try { PortableUninstallFiles.DeleteEmptyDirectory(app.Path, current.Identity!, appDataRoot: app.Path); }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
                { remaining.Add(new(app.Path, null, "빈 설치 폴더를 남겼습니다.", null)); }
            }
        }
        return new(bytes, remaining.ToArray(), preserved is null ? [] : [preserved], changed);
    }

    private static bool RemoveApprovedFile(AppRemovalItem item)
    {
        try { return item.File is not null && LogFileCleanup.DeleteUninstallFile(item.File); }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { return false; }
    }

    private static void WriteAppRemoval(string marker, InstalledAppRemovalState.Record state)
    {
        _ = PortableUninstallFiles.Attributes(marker);
        RuntimeStatePersistence.WriteSnapshot(marker, state);
    }
}
