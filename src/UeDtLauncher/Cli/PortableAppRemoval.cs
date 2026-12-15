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
    }

    internal sealed record AppRemovalPlan(string Project, string? SelectedPath, UninstallFile Configuration,
        AppRemovalTarget[] Targets);

    internal sealed record AppRemovalResult(long RemovedBytes, AppRemovalItem[] Remaining, string[] Folders, bool Incomplete);

    internal AppRemovalPlan ReadAppRemoval(string project, string? selectedPath, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var settings = ReadRemovalConfiguration();
        var inventory = ReadAppRemovalInventory(token);
        var targets = inventory.Folders.Where(app => Paths.Equals(app.Project, project) &&
            (selectedPath is null || Paths.Equals(app.Path, selectedPath)) &&
            !app.RemovalComplete &&
            (app.Status != InstalledAppStatus.FolderMissing || app.RecordConfirmed)).ToArray();
        if (targets.Length == 0) throw new Refused("선택한 설치 폴더가 바뀌었습니다. 설치 정보를 다시 확인하세요.");
        var plans = targets.Select(app => ReadRemovalTarget(app, inventory, token)).ToArray();
        if (selectedPath is null && inventory.BlockedPaths.Count != 0)
            throw new Refused("모든 설치 폴더를 확인할 수 없습니다. 설치 위치와 접근 권한을 확인하세요.");
        if (ReadRemovalConfiguration() != settings) throw ChangedRemoval();
        return new(project, selectedPath, settings, plans);
    }

    private UninstallFile ReadRemovalConfiguration()
    {
        try { return LogFileCleanup.ReadUninstallFile(configuration, currentOwnerOnly: true); }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        { throw new Refused("현재 Windows 계정의 보호된 등록 설정을 확인할 수 없습니다. 앱을 설치한 등록으로 다시 열어 주세요."); }
    }

    private InstalledAppInventory ReadAppRemovalInventory(CancellationToken token)
    {
        using (var input = UninstallRegistrations.Open(configuration))
            config = JsonSerializer.Deserialize<LauncherConfig>(input, JsonFiles.Options) ?? throw new InvalidDataException();
        if (config.IsManagedDeployment || LauncherUpdateStartup.IsManagedRoot(root))
            throw new Refused("관리형 설치입니다. 관리자에게 문의하세요.");
        RefreshRemovalRegistrations();
        return InstalledAppInventory.Read(configuration, token);
    }

    private void RefreshRemovalRegistrations()
    {
        registrations = new(configuration, root, windowsAccount);
        registrations.Discover();
    }

    private AppRemovalTarget ReadRemovalTarget(InstalledAppFolder app, InstalledAppInventory inventory, CancellationToken token,
        bool lockHeld = false)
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
            if (AppIsShared(app, protectRegistrationFiles: true))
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
            if (host.BlockedPaths.Contains(Path.Combine(state, "transaction.json"), Paths) ||
                app.SwapJournal is { } journal && app.BlockedPaths.Contains(journal, Paths) ||
                PortableUninstallFiles.Attributes(Path.Combine(state, "transaction.json")) is not null &&
                ReadRemovalTransaction(Path.Combine(state, "transaction.json")) is not
                    (UpdateTransactionStatus.Committed or UpdateTransactionStatus.RolledBack) ||
                PortableUninstallFiles.Attributes(Path.Combine(state, "reinstall.json")) is not null)
                throw new Refused("끝나지 않았거나 확인할 수 없는 설치 작업이 있습니다.");
            if (!app.RecordConfirmed || app.Version is null)
                throw new Refused("설치 기록을 확인할 수 없습니다.");
            var lockPath = AppRemovalLock(app, inventory);
            if (!lockHeld && PortableUninstallFiles.Attributes(lockPath) is not null)
            {
                try { using var probe = File.Open(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { throw new Refused("설치·업데이트·복구가 끝난 뒤 다시 시도하세요."); }
            }
            var registry = new OperationRegistry(Path.Combine(Resolve(config.StateRootDir), "operations"));
            try
            {
                var selection = new ReleaseSelection(app.Project, app.Environment!, app.Channel!, config.TargetPlatform, app.Version);
                // The transaction boundary above protects unfinished filesystem work.
                // A closed, failed preflight has no installation work left to finish.
                registry.RequireRelocationIdle(selection, allowFailed: true);
                if (host.Version is { } hostVersion && !Paths.Equals(app.Path, host.Path))
                    registry.RequireRelocationIdle(new(host.Project, host.Environment!, host.Channel!, config.TargetPlatform, hostVersion),
                        allowFailed: true);
            }
            catch (RelocationBlockedException)
            { throw new Refused("설치·업데이트·복구 작업이 진행 중이거나 기록이 남아 있습니다. 해당 작업을 먼저 끝내 주세요."); }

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
            if (app.Previous && !app.Simple)
            {
                recordPaths.Add(Path.Combine(app.Metadata, "backup-info.json"));
                recordPaths.Add(Path.Combine(app.Metadata, BackupManager.InventoryDigestFileName));
            }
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
                ReadApplication(app, ownsJournal: !app.Previous, projectRemoval: true);
                if (blocks.Count != 0) throw new Refused(blocks.First());
                if (entries.TryGetValue(app.Path, out var kept)) throw new Refused(kept.Reason);
                if (app.Previous && !app.Simple)
                {
                    _ = BackupManager.ReadReleaseBackupInfoAsync(app.Path, token).GetAwaiter().GetResult();
                    foreach (var path in recordPaths.Where(path => !entries.ContainsKey(path)))
                        FileEntry(path, "이전 버전의 설치 기록", order: 40, launcherFiles: false, appDataRoot: AppRemovalRoot(app, path));
                }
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
                PreservedPath = app.Previous ? PreservationPath(app, identity) : null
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

    private static UpdateTransactionStatus? ReadRemovalTransaction(string path)
    {
        using var input = UninstallRegistrations.Open(path);
        if (input.Length > BackupManager.MaxBackupMetadataBytes) throw ChangedRemoval();
        return JsonSerializer.Deserialize<UpdateTransactionJournal>(input, JsonFiles.Options)?.Status;
    }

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
        if (app.Simple)
        {
            if (!host.Previous) return SingleInstanceLock.LockPathFor(host.Path);
            var name = Path.GetFileName(app.Path);
            var index = name.LastIndexOf(".previous", StringComparison.OrdinalIgnoreCase);
            if (index < 0) index = name.LastIndexOf(".preserved-", StringComparison.OrdinalIgnoreCase);
            if (index <= 0) throw ChangedRemoval();
            return SingleInstanceLock.LockPathFor(Path.Combine(Path.GetDirectoryName(app.Path)!, name[..index]));
        }
        var metadata = !host.Previous ? host.Metadata! : Path.GetDirectoryName(Path.GetDirectoryName(app.Path))!;
        return Path.Combine(metadata, "update.lock");
    }

    private static Refused ChangedRemoval() => new("설치 위치나 파일이 바뀌었습니다. 삭제 내용을 다시 확인하세요.");

    internal AppRemovalResult ApplyAppRemoval(AppRemovalPlan approved, bool includeData)
    {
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
                var app = inventory.Folders.SingleOrDefault(item => Paths.Equals(item.Path, plan.App.Path) &&
                    Paths.Equals(item.Project, approved.Project) && item.Version == plan.App.Version && item.Previous == plan.App.Previous &&
                    Paths.Equals(item.Metadata, plan.App.Metadata) && Paths.Equals(item.SwapJournal, plan.App.SwapJournal)) ?? throw ChangedRemoval();
                var path = AppRemovalLock(app, inventory);
                _ = PortableUninstallFiles.Attributes(path);
                using var held = SingleInstanceLock.Acquire(path);
                RefreshRemovalRegistrations();
                var current = ReadRemovalTarget(app, inventory, CancellationToken.None, lockHeld: true);
                if (current.Block is not null) throw new Refused(current.Block);
                if (current.Identity != plan.Identity || !SameRemovalPhase(current.Prior, plan.Prior)) throw ChangedRemoval();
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
