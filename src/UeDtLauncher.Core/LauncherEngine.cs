using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;

namespace UeDtLauncher;

public sealed partial class LauncherEngine : IDisposable
{
    private readonly LauncherConfig _config;
    private readonly HttpClient _httpClient;
    private readonly DistributionReadRetry _readRetry;
    private readonly Action<LauncherProgress>? _progress;
    private readonly FileLogger? _fileLogger;
    private readonly bool _echoToConsole;
    private readonly bool _ownsHttpClient;
    private readonly object _progressGate = new();
    private readonly SemaphoreSlim _hashSlots;
    private ClientPerformanceCounters _performance = new();
    private bool _performanceReported;
    private ConcurrentDictionary<string, string>? _ownedSimpleWork;
    public LauncherPerformanceMetrics PerformanceMetrics => _performance.Snapshot();
    public bool InstallationCommitted { get; private set; }
    public string? ManifestSha256 { get; private set; }
    private ResumeCache? _resume;

    public LauncherEngine(LauncherConfig config, Action<LauncherProgress>? progress = null, FileLogger? fileLogger = null, bool echoToConsole = true)
        : this(config, progress, fileLogger, echoToConsole, httpClient: null)
    {
    }

    internal LauncherEngine(
        LauncherConfig config,
        Action<LauncherProgress>? progress,
        FileLogger? fileLogger,
        bool echoToConsole,
        HttpClient? httpClient,
        DistributionReadRetry? readRetry = null)
    {
        LauncherConfigValidator.Validate(config);
        _config = config;
        _hashSlots = new SemaphoreSlim(config.Performance.HashConcurrency);
        _progress = progress;
        _fileLogger = fileLogger;
        _echoToConsole = echoToConsole;
        _ownsHttpClient = httpClient is null;
        _readRetry = readRetry ?? new();
        _readRetry.ReportWait = seconds =>
            Report(DistributionReadRetry.WaitProgress(seconds) with { Performance = PerformanceMetrics });
        if (httpClient is not null) httpClient.Timeout = TimeSpan.FromSeconds(Math.Max(10, config.HttpTimeoutSeconds));
        _httpClient = httpClient ?? SecureHttpClientFactory.Create(config, _readRetry);
    }

    public void Dispose()
    {
        if (_ownsHttpClient) _httpClient.Dispose();
        _hashSlots.Dispose();
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        LaunchWarning = null;
        if (_config.SimpleLayout is { } simple)
        {
            if (_config.ExpectedNewInstallDirectory is not null)
                throw new IOException("새 설치 위치를 확인할 수 없습니다. 설치 위치를 다시 확인해 주세요.");
            LauncherManifest simpleManifest;
            using (RuntimeServiceState.Lock(_config))
                simpleManifest = await RunSimpleUnderServiceLockAsync(simple, cancellationToken);
            if (!cancellationToken.IsCancellationRequested) await CompleteRunAsync(simpleManifest, cancellationToken);
            return;
        }
        LauncherManifest manifest;
        using (var prepared = await PrepareAsync(cancellationToken))
        {
            _ = await CommitPreparedAsync(prepared, cancellationToken);
            manifest = prepared.RemoteManifest;
        }
        if (!cancellationToken.IsCancellationRequested) await CompleteRunAsync(manifest, cancellationToken);
    }

    internal async Task<PreparedLauncherUpdate> PrepareAsync(CancellationToken cancellationToken = default)
    {
        if (_config.SimpleLayout is not null)
            throw new InvalidOperationException("단순 폴더 설치는 런처 설치·업데이트 명령에서 진행해 주세요.");
        _performance = new ClientPerformanceCounters();
        _performanceReported = false;
        var instanceLock = InstallationMutationLease.Acquire(_config);
        try
        {
            InstalledAppRemovalState.RequireFinished(_config);
            var saved = _ownedSimpleWork is null ? PortableInstallLocations.NewInstallOverride(_config) : null;
            if (_config.ExpectedNewInstallDirectory is { } intended &&
                !SafePath.FileSystemComparer.Equals(intended, saved?.InstallDirectory))
                throw new IOException("새 설치 위치가 바뀌었습니다. 설치 위치를 다시 확인해 주세요.");
            if (saved is not null) SavedNewInstall.CheckPath(_config, saved);
            if (_ownedSimpleWork is null) PortableInstallTopology.CheckBound(_config, null);
            if (_ownedSimpleWork is { } ownedWork)
            {
                ownedWork.TryAdd("update.lock", ResumeCache.Digest(""));
                ownedWork.TryAdd("runtime-state.json", await Hashing.Sha256FileAsync(RuntimeStore.RecordPath(_config), CancellationToken.None));
            }
            InstallationCommitted = false;
            ManifestSha256 = null;
            _resume = null;
            _retainedPartialDownload = 0;
            ManifestDocument? resumedDocument = null;
            if (_config.ExpectedResumeManifestSha256 is not null)
            {
                resumedDocument = await ManifestDownloader.DownloadAsync(_config, _httpClient, cancellationToken: cancellationToken);
                if (!resumedDocument.SignatureVerified || ResumeCache.Digest(resumedDocument.Json) != _config.ExpectedResumeManifestSha256)
                    throw new InvalidDataException("Authenticated manifest changed; start a new operation instead of resuming.");
            }
            var targetExisted = Directory.Exists(_config.InstallDir) || File.Exists(_config.InstallStatePath);
            // Keep a new portable platform directory absent during download so the
            // commit recheck and retries cannot mistake it for an existing install.
            if (_config.IsManagedDeployment || _config.SelectedRelease is null || _ownedSimpleWork is not null)
                CreateInstallationDirectory(_config.InstallDir);
            CreateInstallationDirectory(_config.StagingDir);
            CreateInstallationDirectory(_config.BackupDir);
            await UpdateTransactionManager.RecoverIfNeededAsync(
                _config,
                message => Log("Recovery", message),
                cancellationToken, instanceLock);
            if (saved is not null) await SavedNewInstall.RequireEmptyUntilCommittedAsync(_config, cancellationToken);

            Log("Manifest", "Downloading remote manifest...", 5);
            var manifestDocument = resumedDocument ?? await ManifestDownloader.DownloadAsync(
                _config,
                _httpClient,
                (stage, message, percent) => Log(stage, message, percent),
                cancellationToken);
            if (saved is not null && !manifestDocument.SignatureVerified)
                throw new InvalidDataException("저장한 새 설치 위치에는 서명 검증이 완료된 배포만 설치할 수 있습니다.");
            var remoteManifest = manifestDocument.Manifest;
            await InstalledAppRemovalState.CheckReinstallFilesAsync(_config, remoteManifest, cancellationToken);
            if (_ownedSimpleWork is null) InstallPathLength.CheckBeforeDownload(_config, manifestDocument);
            if (!_config.IsManagedDeployment && _ownedSimpleWork is null)
                InstallPathLength.CheckWindowsFiles(_config.InstallDir, remoteManifest.Files.Select(file => file.Path));
            _readRetry.SetFileCount(remoteManifest.Files.Count);
            var manifestJson = manifestDocument.Json;
            ManifestSha256 = ResumeCache.Digest(manifestJson);
            try { _resume = ResumeCache.Open(_config, manifestDocument); }
            catch (Exception ex) when (!_config.IsManagedDeployment &&
                ex is (IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException))
            {
                _resume = null;
                Log("Download", "이어받기 캐시를 열 수 없어 준비 폴더로 다운로드합니다.");
            }
            var previousInstallations = _ownedSimpleWork is null
                ? await PreviousInstallationReuse.DiscoverAsync(_config, manifestDocument, targetExisted, cancellationToken)
                : null;

            Log("Manifest", $"App: {remoteManifest.AppId} / Version: {remoteManifest.Version} / Platform: {remoteManifest.Platform}", 10);
            var localManifest = await TryLoadLocalManifestAsync(cancellationToken);
            var localState = await TryLoadInstallStateAsync(cancellationToken);

            Log("Plan", "Building update plan...", 15);
            var plan = await BuildPlanAsync(remoteManifest, localManifest, cancellationToken);
            var packageCandidates = _config.Packages
                .Where(package => ShouldPreparePackage(package, localState, _config.RepairMode))
                .ToList();
            var preparedPackages = new PreparedPackages();
            var packagesToPrepare = SelectPackages(remoteManifest, packageCandidates, preparedPackages);
            Log("Plan", $"Download/repair: {plan.DownloadOrRepair.Count}, Remove: {plan.Remove.Count}, Packages: {packagesToPrepare.Count}", 20);

            if (plan.HasChanges || packagesToPrepare.Count > 0)
            {
                var requiredBytes = plan.DownloadOrRepair.Sum(file => Math.Max(0, file.Size))
                                    + packagesToPrepare.Sum(item => item.Package.Size);
                DiskSpace.EnsureAvailable(_config.StagingDir, requiredBytes, (stage, message) => Log(stage, message));
                DiskSpace.EnsureAvailable(_config.InstallDir, requiredBytes, (stage, message) => Log(stage, message));
                if (!_config.IsManagedDeployment && _resume is not null &&
                    DiskSpace.AvailableBytes(_config.StagingDir) is { } available)
                    _resume.LimitAdditionalBytes(available - requiredBytes - requiredBytes / 10);

                Log("Download", "Downloading changed files to staging...", 35);
                await PrepareStagingAsync(plan, remoteManifest, previousInstallations, cancellationToken);
                if (_ownedSimpleWork is null)
                    Log("Verify", "다운로드한 파일을 검증하고 설치를 준비합니다.", 65);
                await PreparePackagesAsync(packagesToPrepare, remoteManifest, preparedPackages, cancellationToken);
            }

            return new PreparedLauncherUpdate(
                remoteManifest,
                manifestJson,
                localManifest,
                localState,
                plan,
                preparedPackages,
                MergePackageHashes(localState, preparedPackages),
                packageCandidates.Count > 0,
                instanceLock);
        }
        catch
        {
            instanceLock.Dispose();
            ReportPerformance();
            throw;
        }
    }

    internal async Task<string?> CommitPreparedAsync(
        PreparedLauncherUpdate prepared,
        CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            PortableInstallTopology.CheckBound(_config, null);
            return await CommitPreparedCoreAsync(prepared, cancellationToken);
        }
        finally
        {
            if (InstallationCommitted && !_config.IsManagedDeployment && _resume is not null &&
                !_resume.ClearCompleted(_config.StateRootDir, prepared.RemoteManifest.Files))
                Log("Cache", "설치는 완료됐지만 이어받기 캐시 일부를 정리하지 못했습니다.");
            _performance.AddApply(started);
            ReportPerformance();
        }
    }

    internal async Task<LauncherManifest> RunSimpleUnderServiceLockAsync(SimpleInstallLayout layout, CancellationToken token)
    {
        _performance = new ClientPerformanceCounters();
        _performanceReported = false;
        if (_config.SelectedRelease is not { } selection || !_config.CatalogAuthenticated || _config.Packages.Count != 0)
            throw new InvalidOperationException("단순 폴더에는 인증된 서명 파일 배포를 설치해 주세요.");
        if (RuntimeServiceState.RequireRelocationSource(_config, selection.Version) is not null)
            throw new InvalidOperationException("무인 서비스 배포는 기존 버전별 위치에서 관리해 주세요.");
        try { InstallPathLength.Check(layout.LockPath, preparation: true, purpose: "설치 잠금 파일"); }
        catch (InstallPathLengthException error) when (OperatingSystem.IsWindows())
        {
            var signed = await ManifestDownloader.DownloadAsync(_config, _httpClient, cancellationToken: token);
            if (signed.SignatureVerified) error.VerifiedManifest = signed;
            throw;
        }
        using var lease = InstallationMutationLease.Acquire(_config);
        InstalledAppRemovalState.RequireFinished(_config);
        var sourceMatch = _config.SimpleSourceMatch;
        if (sourceMatch is (SimpleInstallSourceMatch.Exact or SimpleInstallSourceMatch.SameTrack) &&
            File.Exists(layout.JournalPath))
            throw new RelocationBlockedException(RelocationBlock.Transaction);
        PortableInstallTopology.CheckBound(_config, layout);
        _ = SimpleFolderSwap.Recover(layout, message => Log("Recovery", message), _config);
        var live = layout.ReadInstallation(layout.Root);
        if (layout.IsTrackScoped && live is not null)
            SimpleInstallLayout.RequireExactRelease(live.Release with { Version = selection.Version }, selection);
        if (sourceMatch == SimpleInstallSourceMatch.Exact ||
            (live is not null && (_config.RepairMode || sourceMatch == SimpleInstallSourceMatch.ExactIfInstalled)))
            SimpleInstallLayout.RequireExactRelease(live?.Release, selection);
        else if (sourceMatch == SimpleInstallSourceMatch.SameTrack && live is not null)
            SimpleInstallLayout.RequireExactRelease(live.Release with { Version = selection.Version }, selection);
        if (live is not null && (live.Release.ProjectId != selection.ProjectId || live.Release.Platform != selection.Platform))
            throw new InvalidDataException("단순 폴더의 설치 기록과 선택한 프로젝트가 일치하지 않습니다.");
        var manifest = await ManifestDownloader.DownloadAsync(_config, _httpClient, cancellationToken: token);
        if (!manifest.SignatureVerified) throw new InvalidDataException("단순 폴더의 배포 서명을 확인할 수 없습니다.");
        SimpleInstallLayout.RejectMetadataPaths(manifest.Manifest);
        var reinstall = live is null && InstalledAppRemovalState.Reinstalling(_config);
        if (reinstall) await InstalledAppRemovalState.CheckReinstallFilesAsync(_config, manifest.Manifest, token);
        ManifestSha256 = ResumeCache.Digest(manifest.Json);
        if (_config.ExpectedResumeManifestSha256 is { } resumed && resumed != ManifestSha256)
            throw new InvalidDataException("서명 배포가 바뀌었습니다. 새 작업을 시작해 주세요.");
        InstallPathLength.CheckBeforeDownload(_config, manifest);
        InstallPathLength.CheckWindowsFiles(layout.Root, manifest.Manifest.Files.Select(file => file.Path));
        await layout.RecoverDetachedWorkAsync(_config, selection, manifest, _httpClient,
            message => Log("Recovery", message), token);
        if (!_config.RepairMode && live?.Release == selection &&
            (await TryLoadInstallStateAsync(token))?.ManifestSha256 == ManifestSha256 &&
            await VerifySimplePayloadAsync(layout.Root, manifest.Manifest, token))
        {
            InstallationCommitted = true;
            Log("Plan", "Already up to date.", 70);
            return manifest.Manifest;
        }

        SimpleFolderSwap.ValidatePaths(layout.Root);
        var approved = reinstall ? null : await layout.ReviewFilesAsync(_config, live, token);
        var attempt = Guid.NewGuid().ToString("N");
        var stagedConfig = layout.CreateDetachedStage(_config, attempt);
        PortableInstallTopology.CheckBound(_config, layout, stagedConfig.InstallDir);
        stagedConfig.ExpectedResumeManifestSha256 = ManifestSha256;
        SimpleFolderSwap.RequireAbsent(stagedConfig.InstallDir);
        var work = Path.GetDirectoryName(stagedConfig.InstallStatePath)!;
        SimpleFolderSwap.RequireAbsent(work);
        var ownedWork = layout.BeginDetachedWork(work, attempt, selection, manifest);
        using var staged = new LauncherEngine(stagedConfig, progress =>
        {
            Report(progress.Stage is "Apply" or "Backup" ? progress with { Stage = "Verify" } : progress);
        }, echoToConsole: false)
        {
            _ownedSimpleWork = ownedWork
        };
        var ownedStageFiles = new Dictionary<string, string>(SafePath.FileSystemComparer);
        try
        {
            using (var prepared = await staged.PrepareAsync(token))
            {
                _performance = staged._performance;
                Report(new LauncherProgress("Verify", "다운로드한 파일을 검증하고 설치를 준비합니다.",
                    Performance: staged.PerformanceMetrics));
                staged.MaterializeSimpleStage(prepared, ownedStageFiles, token);
            }
            if (!await VerifySimplePayloadAsync(stagedConfig.InstallDir, manifest.Manifest, token))
                throw new InvalidDataException("새 단순 폴더의 파일 검증에 실패했습니다.");
            layout.MarkStage(stagedConfig, attempt, manifest.Json,
                staged.CreateInstallState(manifest.Manifest, manifest.Json, null, new Dictionary<string, string>(), []),
                ownedStageFiles);
            var authorized = await ManifestDownloader.DownloadAsync(_config, _httpClient, cancellationToken: token);
            if (!authorized.SignatureVerified || ResumeCache.Digest(authorized.Json) != ManifestSha256)
                throw new InvalidDataException("전환 전에 서명 배포나 권한이 바뀌었습니다.");
            lease.Validate(_config);
            if (layout.ReadInstallation(layout.Root) != live || approved is not null &&
                layout.Inventory(layout.Root, live, _config.Security.MaxManifestFiles).Fingerprint != approved.Fingerprint)
                throw new IOException("파일 목록이 바뀌었습니다. 설치 폴더를 다시 확인해 주세요.");
            var stagedInstallation = layout.ReadInstallation(stagedConfig.InstallDir);
            if (layout.Inventory(stagedConfig.InstallDir, stagedInstallation, _config.Security.MaxManifestFiles).Unmanaged.Length != 0)
                throw new IOException("준비 폴더에서 별도 파일을 발견했습니다. 파일을 보관한 채 설치를 중단합니다.");
            token.ThrowIfCancellationRequested();
            Log("Apply", "검증한 파일을 적용하고 이전 설치를 보관합니다.", 80);
            var applying = Stopwatch.GetTimestamp();
            try
            {
                if (reinstall) await PublishSimpleReinstallAsync(layout, stagedConfig.InstallDir, manifest.Manifest, token);
                else SimpleFolderSwap.Apply(layout, attempt, attempt, rollback: false, token, message => Log("Recovery", message), _config);
            }
            finally { _performance.AddApply(applying); }
            InstallationCommitted = true;
            if (staged._resume is { } cache && !cache.ClearCompleted(_config.StateRootDir, manifest.Manifest.Files))
                Log("Cache", "설치는 완료됐지만 이어받기 캐시 일부를 정리하지 못했습니다.");
            return manifest.Manifest;
        }
        finally
        {
            _performance = staged._performance;
            if (staged.RetainedPartialDownload) _retainedPartialDownload = 1;
            if (!File.Exists(layout.JournalPath))
            {
                if (!SimpleInstallLayout.RemoveOwnedFiles(stagedConfig.InstallDir, ownedStageFiles))
                    Log("Recovery", $"별도 파일을 보존했습니다. {stagedConfig.InstallDir}");
            }
            if (!SimpleInstallLayout.RemoveOwnedFiles(work, staged._ownedSimpleWork, "staging", "backups"))
                Log("Recovery", $"별도 준비 기록을 보존했습니다. {work}");
            ReportPerformance();
        }
    }

    private async Task PublishSimpleReinstallAsync(SimpleInstallLayout layout, string stage, LauncherManifest manifest, CancellationToken token)
    {
        await InstalledAppRemovalState.CheckReinstallFilesAsync(_config, manifest, token);
        CreateInstallationDirectory(layout.Root);
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            var destination = SafePath.ResolveInsideChecked(layout.Root, file.Path);
            if (File.Exists(destination))
            {
                if (new FileInfo(destination).Length != file.Size || !await Hashing.Sha256MatchesAsync(destination, file.Sha256, token))
                    throw new RetainedAppFilesConflict(layout.Root, [destination], 1);
                continue;
            }
            CreateInstallationDirectory(Path.GetDirectoryName(destination)!);
            File.Move(SafePath.ResolveInsideChecked(stage, file.Path), destination);
        }
        if (!await VerifySimplePayloadAsync(layout.Root, manifest, token))
            throw new IOException("다시 설치할 파일이 바뀌었습니다. 설치 폴더를 확인해 주세요.");
        token.ThrowIfCancellationRequested();
        Directory.Move(SafePath.ResolveInsideChecked(stage, SimpleInstallLayout.Metadata),
            SafePath.ResolveInsideChecked(layout.Root, SimpleInstallLayout.Metadata));
    }

    private void MaterializeSimpleStage(PreparedLauncherUpdate prepared, Dictionary<string, string> ownedFiles, CancellationToken token)
    {
        prepared.Lease.Validate(_config);
        if (Directory.EnumerateFileSystemEntries(_config.InstallDir).Any())
            throw new IOException("준비 폴더에서 별도 파일을 발견했습니다. 파일을 보관한 채 설치를 중단합니다.");
        foreach (var file in prepared.RemoteManifest.Files)
        {
            token.ThrowIfCancellationRequested();
            var download = SafePath.ResolveInsideChecked(_config.StagingDir, file.Path);
            var destination = SafePath.ResolveInsideChecked(_config.InstallDir, file.Path);
            InstallPathLength.Check(destination, preparation: true, fileName: file.Path);
            CreateInstallationDirectory(Path.GetDirectoryName(destination)!);
            File.Move(download, destination, overwrite: false);
            EnsurePortablePayloadPrivate(destination, file.Executable);
            ownedFiles.Add(file.Path, file.Sha256);
            TryMarkExecutable(destination, file.Executable);
        }
    }

    internal static async Task<bool> VerifySimplePayloadAsync(string root, LauncherManifest manifest, CancellationToken token)
    {
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            var path = SafePath.ResolveInsideChecked(root, file.Path);
            if (!File.Exists(path) || new FileInfo(path).Length != file.Size || !HasSimpleExecutableMode(path, file.Executable) ||
                !await Hashing.Sha256MatchesAsync(path, file.Sha256, token))
                return false;
        }
        return true;
    }

    internal static bool HasSimpleExecutableMode(string path, bool executable) =>
        !OperatingSystem.IsLinux() || !executable || (File.GetUnixFileMode(path) & UnixFileMode.UserExecute) != 0;

    private async Task<string?> CommitPreparedCoreAsync(
        PreparedLauncherUpdate prepared,
        CancellationToken cancellationToken)
    {
        prepared.ThrowIfDisposed();
        prepared.Lease.Validate(_config);
        await InstalledAppRemovalState.CheckReinstallFilesAsync(_config, prepared.RemoteManifest, cancellationToken);
        if (_ownedSimpleWork is null && PortableInstallLocations.NewInstallOverride(_config) is { } saved)
        {
            SavedNewInstall.CheckPath(_config, saved);
            await SavedNewInstall.RequireEmptyUntilCommittedAsync(_config, cancellationToken);
        }
        CreateInstallationDirectory(_config.InstallDir);
        if (!prepared.HasLiveChanges)
        {
            Log("Plan", "Already up to date.", 70);
            var reinstalling = InstalledAppRemovalState.Reinstalling(_config);
            if (!File.Exists(_config.InstallStatePath) || prepared.PackagePreparationRequested)
            {
                await WriteInstallStateAsync(
                    prepared.RemoteManifest,
                    prepared.ManifestJson,
                    prepared.LocalState?.LastBackupRoot,
                    prepared.PackageHashes,
                    prepared.Packages.SkippedOptionalPackages,
                    cancellationToken);
            }
            if (reinstalling && !File.Exists(_config.InstalledManifestPath))
                await JsonFiles.WritePrivateAsync(_config.InstalledManifestPath, prepared.RemoteManifest, cancellationToken);
            InstallationCommitted=true;
            return null;
        }

        Log("Apply", "Applying update with backup...", 70);
        var transaction = await ApplyUpdateAsync(
            prepared.Plan,
            prepared.Packages.Files,
            prepared.LocalManifest,
            prepared.RemoteManifest,
            cancellationToken, prepared.Lease);
        try
        {
            Log("Manifest", "Writing installed manifest...", 80);
            await JsonFiles.WritePrivateAsync(_config.InstalledManifestPath, prepared.RemoteManifest, cancellationToken);
            await WriteInstallStateAsync(
                prepared.RemoteManifest,
                prepared.ManifestJson,
                transaction.BackupRoot,
                prepared.PackageHashes,
                prepared.Packages.SkippedOptionalPackages,
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            InstallationCommitted=true;
        }
        catch
        {
            Log("Rollback", "State commit failed. Rolling back the update...");
            await transaction.RollbackAsync(message => Log("Rollback", message), CancellationToken.None);
            throw;
        }
        BackupManager.Prune(_config.BackupDir, _config.MaxBackupCount, message => Log("Backup", message));
        return transaction.BackupRoot;
    }

    private async Task CompleteRunAsync(LauncherManifest remoteManifest, CancellationToken cancellationToken)
    {
        if (!_config.IsManagedDeployment && (_config.WindowsIntegration.CreateDesktopShortcut || _config.WindowsIntegration.CreateStartMenuShortcut || _config.WindowsIntegration.RegisterAppEntry))
        {
            Log("Integration", "Applying Windows integration settings...", 90);
            WindowsIntegration.Apply(_config, RuntimeLauncher.ShortcutExecutable(), Log);
        }

        if (_config.SelfUpdate?.Enabled == true)
        {
            Log("SelfUpdate", "Legacy launcher self-update settings and pending files are preserved.", 94);
        }

        if (_config.LaunchAfterUpdate)
        {
            Log("Launch", "Launching application...", 98);
            var launch = await RuntimeLauncher.LaunchWithObservationAsync(_config, cancellationToken);
            LaunchWarning = launch.Warning;
            var supervisor = launch.Supervisor;
            if (SupervisorStarted is { } started) started(supervisor);
            else supervisor.Dispose();
            if (LaunchWarning is null) Log("Complete", "프로그램 시작 확인을 마쳤습니다.", 100);
        }
        else
        {
            Log("Complete", "Update completed. Launch skipped by configuration.", 100);
        }
    }

    internal Action<System.Diagnostics.Process>? SupervisorStarted { get; set; }
    internal RuntimeLaunchWarning? LaunchWarning { get; private set; }

    private void Log(string stage, string message, double? percent = null) =>
        Report(new LauncherProgress(stage, message, percent, Performance: PerformanceMetrics));

    private void Report(LauncherProgress progress)
    {
        lock (_progressGate)
        {
            var (stage, message, percent) = (progress.Stage, progress.Message, progress.Percent);
            if (_echoToConsole)
            {
                Console.WriteLine(percent.HasValue ? $"[{stage}] {message} ({percent:0}%)" : $"[{stage}] {message}");
            }
            _fileLogger?.Log(stage, message);
            _progress?.Invoke(progress);
        }
    }

    private void ReportPerformance()
    {
        if (_performanceReported) return;
        _performanceReported = true;
        var summary = System.Text.Json.JsonSerializer.Serialize(PerformanceMetrics,
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase });
        // Machine-readable diagnostics are not a GUI/IPC progress phase.
        if (_echoToConsole) Console.WriteLine("[Performance] " + summary);
        _fileLogger?.Log("Performance", summary);
    }

    private async Task<bool> HashMatchesAsync(string path, string expected, CancellationToken cancellationToken)
    {
        await _hashSlots.WaitAsync(cancellationToken);
        var started = Stopwatch.GetTimestamp();
        try { return await Hashing.Sha256MatchesAsync(path, expected, cancellationToken); }
        finally { _performance.AddHash(started); _hashSlots.Release(); }
    }

    private Task WriteInstallStateAsync(
        LauncherManifest manifest,
        string manifestJson,
        string? backupRoot,
        IReadOnlyDictionary<string, string> appliedPackageHashes,
        IReadOnlyCollection<string> skippedOptionalPackages,
        CancellationToken cancellationToken) =>
        JsonFiles.WritePrivateAsync(_config.InstallStatePath,
            CreateInstallState(manifest, manifestJson, backupRoot, appliedPackageHashes, skippedOptionalPackages), cancellationToken);

    private InstallState CreateInstallState(LauncherManifest manifest, string manifestJson, string? backupRoot,
        IReadOnlyDictionary<string, string> appliedPackageHashes, IReadOnlyCollection<string> skippedOptionalPackages) =>
        new()
        {
            Version = manifest.Version,
            Channel = manifest.Channel,
            Environment = _config.Environment,
            Platform = manifest.Platform,
            ManifestSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(manifestJson))).ToLowerInvariant(),
            LastBackupRoot = backupRoot,
            AppliedPackageHashes = new Dictionary<string, string>(appliedPackageHashes, StringComparer.OrdinalIgnoreCase),
            SkippedOptionalPackages = skippedOptionalPackages.ToList()
        };

    private async Task<LauncherManifest?> TryLoadLocalManifestAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_config.InstalledManifestPath)) return null;
        try
        {
            return await JsonFiles.ReadAsync<LauncherManifest>(_config.InstalledManifestPath, cancellationToken);
        }
        catch (Exception ex)
        {
            Log("Repair", $"Local manifest is unreadable, repair scan will be used. Reason: {ex.Message}");
            return null;
        }
    }

    private async Task<InstallState?> TryLoadInstallStateAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_config.InstallStatePath)) return null;
        try
        {
            return await JsonFiles.ReadAsync<InstallState>(_config.InstallStatePath, cancellationToken);
        }
        catch (Exception ex)
        {
            Log("Repair", $"Install state is unreadable and will be rebuilt. Reason: {ex.Message}");
            return null;
        }
    }

    internal static bool ShouldPreparePackage(
        LauncherPackage package,
        InstallState? state,
        bool repairMode)
    {
        if (repairMode) return true;
        return package.Id is null || state is null
               || !state.AppliedPackageHashes.TryGetValue(package.Id, out var installedHash)
               || !string.Equals(installedHash, package.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> MergePackageHashes(
        InstallState? localState,
        PreparedPackages preparedPackages)
    {
        var result = localState is null
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(localState.AppliedPackageHashes, StringComparer.OrdinalIgnoreCase);
        foreach (var (packageId, hash) in preparedPackages.AppliedPackageHashes)
        {
            result[packageId] = hash;
        }

        return result;
    }

    private async Task<UpdatePlan> BuildPlanAsync(LauncherManifest remote, LauncherManifest? local, CancellationToken cancellationToken)
    {
        var plan = new UpdatePlan();
        var reinstalling = InstalledAppRemovalState.Reinstalling(_config);
        var localByPath = local?.Files.ToDictionary(file => file.Path, SafePath.FileSystemComparer)
                          ?? new Dictionary<string, ManifestFile>(SafePath.FileSystemComparer);

        var needsDownload = new bool[remote.Files.Count];
        await BoundedFileWorkers.RunAsync(remote.Files.Count, _config.Performance.HashConcurrency, async (index, token) =>
        {
            var remoteFile = remote.Files[index];
            token.ThrowIfCancellationRequested();
            var installedPath = SafePath.ResolveInsideChecked(_config.InstallDir, remoteFile.Path);
            var shouldDownload = _config.RepairMode && !reinstalling || !File.Exists(installedPath);

            if (!shouldDownload && localByPath.TryGetValue(remoteFile.Path, out var localFile))
            {
                shouldDownload = !string.Equals(localFile.Sha256, remoteFile.Sha256, StringComparison.OrdinalIgnoreCase) || localFile.Size != remoteFile.Size;
            }

            if (!shouldDownload)
            {
                shouldDownload = new FileInfo(installedPath).Length != remoteFile.Size ||
                    !await HashMatchesAsync(installedPath, remoteFile.Sha256, token);
            }

            needsDownload[index] = shouldDownload;
        }, cancellationToken);
        // Preserve manifest order regardless of hash worker completion order.
        for (var index = 0; index < remote.Files.Count; index++)
            if (needsDownload[index]) plan.DownloadOrRepair.Add(remote.Files[index]);

        if (_config.RemoveFilesNotInManifest && local is not null)
        {
            var remotePaths = remote.Files.Select(file => file.Path).ToHashSet(SafePath.FileSystemComparer);
            foreach (var localFile in local.Files)
            {
                if (!remotePaths.Contains(localFile.Path)) plan.Remove.Add(localFile.Path);
            }
        }

        return plan;
    }

    private async Task PrepareStagingAsync(UpdatePlan plan, LauncherManifest remote,
        PreviousInstallationReuse? previousInstallations, CancellationToken cancellationToken)
    {
        if (_ownedSimpleWork is null)
        {
            if (Directory.Exists(_config.StagingDir)) Directory.Delete(_config.StagingDir, recursive: true);
        }
        else if (Directory.EnumerateFileSystemEntries(_config.StagingDir).Any())
            throw new IOException("다운로드 준비 폴더에 별도 파일이 있습니다. 기존 파일을 보관했습니다.");
        CreateInstallationDirectory(_config.StagingDir);

        var progress = new DownloadProgressAggregator(plan.DownloadOrRepair, value =>
        {
            lock (_progressGate) _progress?.Invoke(value with { Performance = PerformanceMetrics });
        });
        var started = Stopwatch.GetTimestamp();
        try
        {
            await BoundedFileWorkers.RunAsync(plan.DownloadOrRepair.Count, _config.Performance.DownloadConcurrency, async (index, token) =>
            {
                var file = plan.DownloadOrRepair[index];
                token.ThrowIfCancellationRequested();
                var stagingPath = SafePath.ResolveInsideChecked(_config.StagingDir, file.Path);
                if (!_config.IsManagedDeployment)
                    InstallPathLength.Check(stagingPath, preparation: true, fileName: file.Path);
                CreateInstallationDirectory(Path.GetDirectoryName(stagingPath)!);
                Action? remember = _ownedSimpleWork is null ? null : () => RememberSimpleWorkFile(file);
                if (_resume is not null && await _resume.TryCopyAsync(file, stagingPath, token, remember))
                {
                    _performance.AddReusedBytes(file.Size);
                    _readRetry.FileCompleted();
                    progress.Report(index, file.Size, completed: true);
                    return;
                }
                if (previousInstallations is null || !await previousInstallations.TryCopyAsync(file, stagingPath, HashMatchesAsync, _performance, token))
                {
                    var downloadUri = ResolveDownloadUri(_config, remote, file);
                    await DownloadWithRetryAsync(downloadUri, stagingPath, file,
                        (bytes, retainedPartial) => progress.Report(index, bytes, retainedPartial: retainedPartial), token);
                }
                if (_resume is not null) await _resume.StoreAsync(file, stagingPath, token);
                _readRetry.FileCompleted();
                progress.Report(index, file.Size, completed: true);
            }, cancellationToken);
        }
        finally { _performance.AddDownload(started); }
    }

    internal static Uri ResolveDownloadUri(LauncherConfig config, LauncherManifest manifest, ManifestFile file)
    {
        if (Uri.TryCreate(file.Url, UriKind.Absolute, out var absolute))
        {
            LauncherConfigValidator.ValidateUrl(config, absolute, "file download");
            return absolute;
        }
        var baseUrl = manifest.BaseUrl ?? throw new InvalidOperationException($"File URL is relative but manifest.baseUrl is missing: {file.Path}");
        var resolved = new Uri(baseUrl.TrimEnd('/') + "/" + (file.Url ?? file.Path).TrimStart('/'));
        LauncherConfigValidator.ValidateUrl(config, resolved, "file download");
        return resolved;
    }

    private int _retainedPartialDownload;
    internal bool RetainedPartialDownload => Volatile.Read(ref _retainedPartialDownload) != 0;
    internal Action<string>? BeforeStagingVerification { get; set; }
    private sealed class CacheScratchIOException(Exception inner) : IOException("Resume cache scratch I/O failed.", inner);

    internal static string DownloadScratchPath(string stagingDirectory, Guid id) =>
        Path.Combine(stagingDirectory, $".download-{id:N}");

    private void RememberSimpleWorkFile(ManifestFile file) =>
        _ownedSimpleWork?.TryAdd("staging/" + file.Path, file.Sha256);

    private async Task DownloadWithRetryAsync(Uri uri, string targetPath, ManifestFile file, Action<long, bool>? onBytes, CancellationToken cancellationToken)
    {
        // A private randomized scratch file cannot alias another manifest entry such as app.download.
        // The same scratch path is retained across retries so Range resume still works.
        try
        {
            using var cacheReservation = ScratchIo(() => _resume?.ReservePartial(file), cached: true);
            if (cacheReservation is not null)
            {
                try
                {
                    var cachedPath = cacheReservation.Path;
                    var complete = ScratchIo(() => File.Exists(cachedPath) && new FileInfo(cachedPath).Length == file.Size, cached: true);
                    if (complete && await VerifyScratchAsync(cachedPath, file, cancellationToken, cached: true))
                    {
                        _performance.AddReusedBytes(file.Size);
                        onBytes?.Invoke(file.Size, false);
                    }
                    else
                    {
                        await TransferWithRetryAsync(uri, file, cachedPath,
                            onBytes is null ? null : bytes => onBytes(bytes, bytes > 0 && bytes < file.Size), cancellationToken, cached: true);
                    }
                    // A placement failure retries the move with the same verified bytes. It cannot restart the transfer.
                    await PlaceStagedFileAsync(cachedPath, targetPath, file, cancellationToken);
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    if (HasPartialDownload(cacheReservation.Path, file.Size))
                        Interlocked.Exchange(ref _retainedPartialDownload, 1);
                    throw;
                }
            }
        }
        catch (CacheScratchIOException)
        {
            Log("Cache", "이어받기 캐시에 쓸 수 없어 준비 폴더에 파일을 다시 다운로드합니다.");
        }
        var scratch = DownloadScratchPath(_config.StagingDir, Guid.NewGuid());
        if (!_config.IsManagedDeployment)
            InstallPathLength.Check(scratch, preparation: true, fileName: file.Path);
        var scratchOptions = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (OperatingSystem.IsLinux() && !_config.IsManagedDeployment)
            scratchOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (new FileStream(scratch, scratchOptions)) { }
        try
        {
            await TransferWithRetryAsync(uri, file, scratch,
                onBytes is null ? null : bytes => onBytes(bytes, false), cancellationToken);
            await PlaceStagedFileAsync(scratch, targetPath, file, cancellationToken);
        }
        finally
        {
            DeletePlacementScratch(scratch);
        }
    }

    private async Task TransferWithRetryAsync(Uri uri, ManifestFile file, string tempPath,
        Action<long>? onBytes, CancellationToken cancellationToken, bool cached = false)
    {
        Exception? lastError = null;
        var maxAttempts = Math.Max(1, _config.MaxRetryCount);
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                await DownloadFileAsync(uri, tempPath, file.Size, onBytes, cancellationToken, cached);
                if (!await VerifyScratchAsync(tempPath, file, cancellationToken, cached))
                    throw new IOException($"SHA-256 mismatch after download: {file.Path}");
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (HttpStatusFailureException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw;
            }
            catch (CacheScratchIOException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex;
                if (!IsTransientDownloadError(ex))
                {
                    throw new InvalidOperationException($"Download failed (not retryable): {file.Path}: {ex.Message}", ex);
                }

                if (attempt >= maxAttempts) break;

                var delay = TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt - 1))) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 500));
                Log("Retry", $"{file.Path}: retry {attempt}/{maxAttempts} in {delay.TotalSeconds:0.#}s: {ex.Message}");
                await Task.Delay(delay, cancellationToken);
            }
        }

        throw new InvalidOperationException($"Download failed: {file.Path}", lastError);
    }

    private static bool HasPartialDownload(string path, long expectedSize)
    {
        try { return new FileInfo(path).Length is > 0 and var length && length < expectedSize; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static bool IsTransientDownloadError(Exception ex)
    {
        if (ex is HttpRequestException http)
        {
            if (http.StatusCode is null) return true; // DNS/connection-level failure
            var statusCode = (int)http.StatusCode.Value;
            return statusCode == 408 || statusCode == 429 || statusCode >= 500;
        }

        // TaskCanceledException without external cancellation means the HttpClient timeout fired.
        return ex is IOException or System.Net.Sockets.SocketException or TaskCanceledException;
    }

    private static T ScratchIo<T>(Func<T> action, bool cached)
    {
        try { return action(); }
        catch (Exception ex) when (cached && ex is (IOException or UnauthorizedAccessException))
        { throw new CacheScratchIOException(ex); }
    }

    private static async Task ScratchIoAsync(Func<Task> action, bool cached)
    {
        try { await action(); }
        catch (Exception ex) when (cached && ex is (IOException or UnauthorizedAccessException))
        { throw new CacheScratchIOException(ex); }
    }

    private async Task<bool> VerifyScratchAsync(string path, ManifestFile file, CancellationToken cancellationToken, bool cached)
    {
        try { return await HashMatchesAsync(path, file.Sha256, cancellationToken); }
        catch (Exception ex) when (cached && ex is (IOException or UnauthorizedAccessException))
        { throw new CacheScratchIOException(ex); }
    }

    private async Task DownloadFileAsync(Uri uri, string tempPath, long expectedSize,
        Action<long>? onBytes, CancellationToken cancellationToken, bool cached)
    {
        var existingLength = ScratchIo(() => File.Exists(tempPath) ? new FileInfo(tempPath).Length : 0, cached);

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (existingLength > 0 && existingLength < expectedSize) request.Headers.Range = new RangeHeaderValue(existingLength, null);

        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        HttpFailures.EnsureSuccess(response);
        if (existingLength > 0 && response.StatusCode != HttpStatusCode.PartialContent)
        {
            existingLength = 0;
            await ScratchIoAsync(() => DeleteFileWithRetryAsync(tempPath, cancellationToken), cached);
        }
        if (existingLength > 0)
        {
            var rangeError = ValidateResumeResponse(response, existingLength, expectedSize);
            if (rangeError is not null)
            {
                await ScratchIoAsync(() => DeleteFileWithRetryAsync(tempPath, cancellationToken), cached);
                throw new IOException(rangeError);
            }
        }

        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
        // Unbuffer cached writes so a local write error is reported at the scratch boundary, including on cancellation.
        await using (var target = ScratchIo(() => OpenDownloadTarget(tempPath, existingLength, cached), cached))
        {
            onBytes?.Invoke(existingLength);
            const int transferBufferSize = 81920;
            var buffer = ArrayPool<byte>.Shared.Rent(transferBufferSize);
            try
            {
                // The pool can return a larger array. Preserve the transfer chunk size.
                var chunk = buffer.AsMemory(0, transferBufferSize);
                var written = existingLength;
                while (true)
                {
                    var read = await source.ReadAsync(chunk, cancellationToken);
                    if (read == 0) break;
                    _performance.AddNetworkBytes(read);
                    if (written + read > expectedSize) throw new IOException("File body exceeds the manifest size.");
                    try { await target.WriteAsync(chunk[..read], cancellationToken); }
                    catch (Exception ex) when (cached && ex is (IOException or UnauthorizedAccessException))
                    { throw new CacheScratchIOException(ex); }
                    written += read;
                    onBytes?.Invoke(written);
                }

                await ScratchIoAsync(() => target.FlushAsync(cancellationToken), cached);
                onBytes?.Invoke(written);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
            }
        }

        var actualSize = ScratchIo(() => new FileInfo(tempPath).Length, cached);
        if (actualSize != expectedSize) throw new IOException($"Size mismatch. Expected {expectedSize}, actual {actualSize}.");
    }

    private void CreateInstallationDirectory(string path)
    {
        if (OperatingSystem.IsLinux() && !_config.IsManagedDeployment)
            LinuxFileAccess.CreatePrivateDirectory(path);
        else Directory.CreateDirectory(path);
    }

    private FileStream OpenDownloadTarget(string path, long existingLength, bool cached)
    {
        var options = new FileStreamOptions
        {
            Mode = existingLength > 0 ? FileMode.Append : FileMode.Create, Access = FileAccess.Write,
            Share = FileShare.None, BufferSize = cached ? 1 : 4096
        };
        if (OperatingSystem.IsLinux() && !_config.IsManagedDeployment)
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var stream = new FileStream(path, options);
        if (OperatingSystem.IsLinux() && !_config.IsManagedDeployment && existingLength > 0)
            LinuxFileAccess.SetMode(stream.SafeFileHandle, 0x180);
        return stream;
    }

    internal static string? ValidateResumeResponse(HttpResponseMessage response, long existingLength, long expectedSize,
        bool requireCompleteRange = false)
    {
        if (existingLength <= 0) return null;
        if (response.StatusCode != HttpStatusCode.PartialContent) return "HTTP server did not honor the resume Range request.";
        var range = response.Content.Headers.ContentRange;
        if (range?.From != existingLength) return "HTTP Content-Range start did not match the requested resume offset.";
        if (expectedSize > 0 && range.Length != expectedSize) return "HTTP Content-Range total did not match the manifest size.";
        if (requireCompleteRange && (range.Unit != "bytes" || range.To != expectedSize - 1 ||
            response.Content.Headers.ContentLength is { } length && length != expectedSize - existingLength))
            return "HTTP Content-Range end or response length did not match the requested range.";
        return null;
    }

    private async Task PlaceStagedFileAsync(string sourcePath, string targetPath, ManifestFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        CreateInstallationDirectory(Path.GetDirectoryName(targetPath)!);
        try
        {
            File.Move(sourcePath, targetPath, overwrite: _ownedSimpleWork is null);
            EnsurePortablePayloadPrivate(targetPath, file.Executable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-shared file may be readable but cannot be renamed on Windows.
            var copyPath = DownloadScratchPath(_config.StagingDir, Guid.NewGuid());
            if (!_config.IsManagedDeployment)
                InstallPathLength.Check(copyPath, preparation: true, fileName: file.Path);
            var ownsCopy = false;
            try
            {
                var copyOptions = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None
                };
                if (OperatingSystem.IsLinux() && !_config.IsManagedDeployment)
                    copyOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                await using (var source = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                await using (var copy = new FileStream(copyPath, copyOptions))
                {
                    ownsCopy = true;
                    await source.CopyToAsync(copy, token);
                }
                await MoveFileWithRetryAsync(copyPath, targetPath, token, overwrite: _ownedSimpleWork is null);
            }
            finally
            {
                if (ownsCopy) DeletePlacementScratch(copyPath);
            }
        }
        RememberSimpleWorkFile(file);
        BeforeStagingVerification?.Invoke(targetPath);
        if (new FileInfo(targetPath).Length != file.Size || !await HashMatchesAsync(targetPath, file.Sha256, token))
            throw new IOException($"SHA-256 or size mismatch after staging: {file.Path}");
    }

    private static void DeletePlacementScratch(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static async Task MoveFileWithRetryAsync(string sourcePath, string targetPath, CancellationToken cancellationToken,
        bool overwrite)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
        Exception? lastError = null;

        for (var attempt = 1; attempt <= 6; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Move(sourcePath, targetPath, overwrite);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(150 * attempt), cancellationToken);
            }
        }

        throw new IOException($"Failed to move downloaded file from '{sourcePath}' to '{targetPath}'.", lastError);
    }

    private static async Task DeleteFileWithRetryAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return;
        Exception? lastError = null;

        for (var attempt = 1; attempt <= 6; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                File.Delete(path);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                await Task.Delay(TimeSpan.FromMilliseconds(150 * attempt), cancellationToken);
            }
        }

        throw new IOException($"Failed to delete file '{path}'.", lastError);
    }

    private async Task<UpdateTransactionContext> ApplyUpdateAsync(
        UpdatePlan plan,
        IReadOnlyCollection<PreparedPackageFile> packageFiles,
        LauncherManifest? localManifest,
        LauncherManifest remoteManifest,
        CancellationToken cancellationToken,
        InstallationMutationLease lease)
    {
        var backupRoot = BackupManager.CreateBackupRoot(_config.BackupDir);
        var protectedFirstInstall = localManifest is null && _ownedSimpleWork is null &&
            (PortableInstallLocations.NewInstallOverride(_config) is not null || InstalledAppRemovalState.Reinstalling(_config));
        var addedPaths = plan.DownloadOrRepair
            .Where(file => protectedFirstInstall || !File.Exists(SafePath.ResolveInsideChecked(_config.InstallDir, file.Path)))
            .Select(file => file.Path)
            .Concat(packageFiles
                .Where(file => protectedFirstInstall || !File.Exists(SafePath.ResolveInsideChecked(_config.InstallDir, file.RelativeInstallPath)))
                .Select(file => file.RelativeInstallPath))
            .ToList();
        var transaction = await UpdateTransactionManager.BeginAsync(
            _config,
            backupRoot,
            localManifest?.Version,
            remoteManifest.Version,
            addedPaths,
            cancellationToken, lease, protectedFirstInstall
                ? remoteManifest.Files.Select(file => new FirstInstallFile(file.Path, file.Size, file.Sha256)).ToArray()
                : null);

        try
        {
            // Capture all pre-update data before marking the transaction as Applying.
            // If backup preparation is interrupted, recovery can discard it without touching live files.
            var backup = new BackupInfo
            {
                PreviousVersion = localManifest?.Version,
                NewVersion = remoteManifest.Version,
                AddedPaths = addedPaths
            };
            if (_config.SelectedRelease is not null)
            {
                backup.AdditionalBackupHashes = new(StringComparer.Ordinal);
                backup.PackageAddedPaths = [];
                var tracked = (localManifest?.Files ?? []).Select(file => CanonicalRelativePath(file.Path))
                    .ToHashSet(SafePath.FileSystemComparer);
                var updated = plan.DownloadOrRepair.Select(file => CanonicalRelativePath(file.Path))
                    .ToHashSet(SafePath.FileSystemComparer);
                backup.UnchangedPreexistingPaths = remoteManifest.Files
                    .Where(file => !tracked.Contains(CanonicalRelativePath(file.Path)) && !updated.Contains(CanonicalRelativePath(file.Path)))
                    .Select(file => file.Path).ToList();
                foreach (var file in plan.DownloadOrRepair.Where(file => !tracked.Contains(CanonicalRelativePath(file.Path))))
                {
                    var path = SafePath.ResolveInsideChecked(_config.InstallDir, file.Path);
                    if (File.Exists(path))
                        backup.AdditionalBackupHashes.Add(file.Path, await Hashing.Sha256FileAsync(path, cancellationToken));
                }
                foreach (var file in packageFiles)
                {
                    var path = SafePath.ResolveInsideChecked(_config.InstallDir, file.RelativeInstallPath);
                    if (File.Exists(path))
                        backup.AdditionalBackupHashes.Add(file.RelativeInstallPath, await Hashing.Sha256FileAsync(path, cancellationToken));
                    else
                        backup.PackageAddedPaths.Add(file.RelativeInstallPath);
                }
            }
            await BackupManager.WriteBackupMetadataAsync(backupRoot, backup,
                _config.InstalledManifestPath, _config.InstallStatePath, cancellationToken, includeInventoryDigest: _config.SelectedRelease is not null);

            foreach (var relativePath in plan.Remove)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var installedPath = SafePath.ResolveInsideChecked(_config.InstallDir, relativePath);
                if (File.Exists(installedPath)) BackupFile(installedPath, SafePath.ResolveInside(backupRoot, relativePath));
            }

            foreach (var file in protectedFirstInstall ? [] : plan.DownloadOrRepair)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var installedPath = SafePath.ResolveInsideChecked(_config.InstallDir, file.Path);
                var backupPath = SafePath.ResolveInside(backupRoot, file.Path);
                if (File.Exists(installedPath)) BackupFile(installedPath, backupPath);
            }

            foreach (var file in protectedFirstInstall ? [] : packageFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var installedPath = SafePath.ResolveInsideChecked(_config.InstallDir, file.RelativeInstallPath);
                var backupPath = SafePath.ResolveInside(backupRoot, file.RelativeInstallPath);
                if (File.Exists(installedPath)) BackupFile(installedPath, backupPath);
            }

            await transaction.MarkApplyingAsync(cancellationToken);

            foreach (var relativePath in plan.Remove)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var installedPath = SafePath.ResolveInsideChecked(_config.InstallDir, relativePath);
                if (File.Exists(installedPath)) File.Delete(installedPath);
            }

            foreach (var file in plan.DownloadOrRepair)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stagingPath = SafePath.ResolveInside(_config.StagingDir, file.Path);
                var installedPath = SafePath.ResolveInsideChecked(_config.InstallDir, file.Path);
                CreateInstallationDirectory(Path.GetDirectoryName(installedPath)!);
                File.Move(stagingPath, installedPath, overwrite: !protectedFirstInstall);
                TryMarkExecutable(installedPath, file.Executable);
            }

            foreach (var file in packageFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var installedPath = SafePath.ResolveInsideChecked(_config.InstallDir, file.RelativeInstallPath);
                CreateInstallationDirectory(Path.GetDirectoryName(installedPath)!);
                if (protectedFirstInstall)
                {
                    File.Copy(file.SourcePath, installedPath, overwrite: false);
                    File.Delete(file.SourcePath);
                }
                else if (OperatingSystem.IsWindows()) PublishWindowsPackageFile(file.SourcePath, installedPath);
                else File.Move(file.SourcePath, installedPath, overwrite: true);
            }
        }
        catch
        {
            Log("Rollback", "Apply failed. Rolling back the transaction...");
            await transaction.RollbackAsync(message => Log("Rollback", message), CancellationToken.None);
            throw;
        }

        return transaction;
    }

    internal static void PublishWindowsPackageFile(string source, string target, Action<string, string>? copy = null)
    {
        // The applying transaction already tracks this path and can restore or remove a partial copy.
        // Creating a new file inherits the install ACL and avoids writing through an existing hard link.
        File.Delete(target);
        (copy ?? File.Copy)(source, target);
        File.Delete(source);
    }

    private List<(LauncherPackage Package, Uri Download)> SelectPackages(LauncherManifest manifest,
        IReadOnlyList<LauncherPackage> candidates, PreparedPackages prepared)
    {
        var selected = new List<(LauncherPackage, Uri)>(candidates.Count);
        if (candidates.Count == 0) return selected;
        var (remaining, ids) = ValidateRequiredDownloadBudget(manifest, _config);
        foreach (var package in candidates)
        {
            try
            {
                var uri = ValidatePackage(package, _config);
                if (!package.Required)
                {
                    if (ids.Contains(package.Id)) throw new InvalidOperationException($"Duplicate package id: {package.Id}");
                    TakeDownloadBudget(ref remaining, package.Size);
                    ids.Add(package.Id);
                }
                selected.Add((package, uri));
            }
            catch (Exception error) when (!package.Required &&
                error is InvalidDataException or InvalidOperationException or ArgumentException)
            {
                SkipOptionalPackage(prepared, package, error);
            }
        }
        return selected;
    }

    private void SkipOptionalPackage(PreparedPackages prepared, LauncherPackage package, Exception error)
    {
        prepared.SkippedOptionalPackages.Add(package.Id);
        Log("Package", $"Optional package {package.Id} was skipped: {error.GetBaseException().Message}");
    }

    private async Task PreparePackagesAsync(
        IReadOnlyList<(LauncherPackage Package, Uri Download)> packages,
        LauncherManifest remoteManifest,
        PreparedPackages prepared,
        CancellationToken cancellationToken)
    {
        if (packages.Count == 0) return;

        var workRoot = SafePath.ResolveInsideChecked(_config.StagingDir, "package-work-" + Guid.NewGuid().ToString("N"));
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(workRoot)!, workRoot);
        if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(workRoot);
        else Directory.CreateDirectory(workRoot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var packageRoot = Path.Combine(workRoot, "downloads");
        var expandedRoot = Path.Combine(workRoot, "expanded");
        Directory.CreateDirectory(packageRoot);
        Directory.CreateDirectory(expandedRoot);

        var pathComparer = SafePath.FileSystemComparer;
        var manifestPaths = remoteManifest.Files
            .Select(file => CanonicalRelativePath(file.Path))
            .ToHashSet(pathComparer);
        var packagePaths = new HashSet<string>(pathComparer);

        for (var index = 0; index < packages.Count; index++)
        {
            var (package, uri) = packages[index];
            try
            {
                if (package.Format?.ToLowerInvariant() is "7z" or "7zip")
                    _ = PackageExtractor.Find7ZipTool(_config.Security.SevenZipExecutablePath);
                var archivePath = SafePath.ResolveInsideChecked(packageRoot, package.Id + ".pkg");
                var file = new ManifestFile
                {
                    Path = package.Id,
                    Url = package.Url,
                    Sha256 = package.Sha256,
                    Size = package.Size
                };
                Log("Package", $"Downloading package {package.Id}", 65 + index);
                await DownloadWithRetryAsync(uri, archivePath, file, onBytes: null, cancellationToken);

                var expandedDir = SafePath.ResolveInsideChecked(expandedRoot, package.Id);
                await PackageExtractor.ExtractAsync(
                    archivePath,
                    expandedDir,
                    package.Format,
                    _config.Security.SevenZipExecutablePath,
                    new ZipIntakeLimits(MaxZipBytes: _config.Security.MaxSingleFileBytes),
                    message => Log("Package", message),
                    cancellationToken);

                prepared.Files.AddRange(BuildPreparedPackageFiles(
                    package,
                    expandedDir,
                    manifestPaths,
                    packagePaths,
                    _config.IsManagedDeployment ? null : _config.InstallDir));
                prepared.AppliedPackageHashes[package.Id] = package.Sha256;
                _readRetry.FileCompleted();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (!package.Required)
            {
                SkipOptionalPackage(prepared, package, ex);
            }
        }
    }

    internal static IReadOnlyList<PreparedPackageFile> BuildPreparedPackageFiles(
        LauncherPackage package,
        string expandedDir,
        IReadOnlySet<string> manifestPaths,
        ISet<string> packagePaths,
        string? portableInstallDir = null)
    {
        var files = new List<PreparedPackageFile>();
        var localPaths = new HashSet<string>(
            packagePaths,
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var sourcePath in Directory.EnumerateFiles(expandedDir, "*", SearchOption.AllDirectories))
        {
            var extractedRelative = Path.GetRelativePath(expandedDir, sourcePath);
            var combined = Path.Combine(package.ExtractTo, extractedRelative);
            var installRelative = CanonicalRelativePath(combined);
            if (manifestPaths.Contains(installRelative))
            {
                throw new InvalidOperationException(
                    $"Package {package.Id} would overwrite manifest-managed file: {installRelative}");
            }

            if (!localPaths.Add(installRelative))
            {
                throw new InvalidOperationException(
                    $"Multiple packages target the same install path: {installRelative}");
            }

            files.Add(new PreparedPackageFile(package.Id, sourcePath, installRelative));
        }

        if (portableInstallDir is not null)
            InstallPathLength.CheckWindowsFiles(portableInstallDir, files.Select(file => file.RelativeInstallPath));
        foreach (var file in files) packagePaths.Add(file.RelativeInstallPath);
        return files;
    }

    private static Uri ValidatePackage(LauncherPackage package, LauncherConfig config)
    {
        if (string.IsNullOrWhiteSpace(package.Id)) throw new InvalidDataException("Package id is required.");
        ReleaseSidecar.Segment(package.Id);
        _ = ReleaseSidecar.Relative(package.Id + ".pkg");
        _ = SafePath.ResolveInside("validation-root", package.ExtractTo);
        if (package.Size < 0) throw new InvalidOperationException($"Negative package size: {package.Id}");
        if (package.Size > config.Security.MaxSingleFileBytes)
            throw new InvalidDataException($"Package exceeds the configured size limit: {package.Id}");
        if (package.Sha256 is not { Length: 64 } || !package.Sha256.All(Uri.IsHexDigit))
            throw new InvalidOperationException($"Invalid package sha256: {package.Id}");
        if (!Uri.TryCreate(package.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidOperationException($"Package URL must be an absolute HTTP(S) URL without credentials or a fragment: {package.Id}");
        LauncherConfigValidator.ValidateUrl(config, uri, "package download");
        return uri;
    }

    private static string CanonicalRelativePath(string relativePath)
    {
        var validationRoot = Path.GetFullPath("validation-root");
        var fullPath = SafePath.ResolveInside(validationRoot, relativePath);
        return Path.GetRelativePath(validationRoot, fullPath);
    }

    private void EnsurePortablePayloadPrivate(string path, bool executable)
    {
        if (!OperatingSystem.IsLinux() || _config.IsManagedDeployment || executable) return;
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private void BackupFile(string source, string backupPath)
    {
        var directory = Path.GetDirectoryName(backupPath)!;
        if (OperatingSystem.IsLinux() && !_config.IsManagedDeployment)
        {
            LinuxFileAccess.CreatePrivateDirectory(directory);
            var temp = backupPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            var sourceExecutable = (File.GetUnixFileMode(source) & UnixFileMode.UserExecute) != 0;
            var backupMode = UnixFileMode.UserRead | UnixFileMode.UserWrite |
                (sourceExecutable ? UnixFileMode.UserExecute : UnixFileMode.None);
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                    UnixCreateMode = backupMode
                };
                using (var input = File.OpenRead(source))
                using (var output = new FileStream(temp, options))
                {
                    input.CopyTo(output);
                    output.Flush(flushToDisk: true);
                }
                File.Move(temp, backupPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            return;
        }
        Directory.CreateDirectory(directory);
        File.Copy(source, backupPath, overwrite: true);
    }

    private static void TryMarkExecutable(string path, bool executable)
    {
        if (!executable || OperatingSystem.IsWindows()) return;
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            TrySetUnixExecutable(path);
        }
    }

    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private static void TrySetUnixExecutable(string path)
    {
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Failed to set executable bit for {path}: {ex.Message}");
        }
    }

    internal static void ValidateManifest(LauncherManifest manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest.EntryPoint)) throw new InvalidOperationException("Manifest entryPoint is required.");
        if (manifest.Files is null || manifest.Files.Count == 0 || manifest.Files.Any(file => file is null))
            throw new InvalidOperationException("Manifest files list is missing or invalid.");

        var seenPaths = new HashSet<string>(SafePath.FileSystemComparer);
        foreach (var file in manifest.Files)
        {
            var canonicalPath = CanonicalRelativePath(file.Path);
            if (!seenPaths.Add(canonicalPath)) throw new InvalidOperationException($"Duplicate file path in manifest: {file.Path}");
            if (file.Size < 0) throw new InvalidOperationException($"Negative file size in manifest: {file.Path}");
            if (string.IsNullOrWhiteSpace(file.Sha256)) throw new InvalidOperationException($"Missing sha256 for {file.Path}");
            if (file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit)) throw new InvalidOperationException($"Invalid sha256 format for {file.Path}");
        }

        if (!manifest.Files.Any(file => string.Equals(file.Path, manifest.EntryPoint, SafePath.FileSystemComparison)))
        {
            throw new InvalidOperationException($"Manifest entryPoint is not listed in files: {manifest.EntryPoint}");
        }
    }

    internal static void ValidateManifest(LauncherManifest manifest, LauncherConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.CatalogUrl) && config.VersionPolicy == "exact" && !string.IsNullOrWhiteSpace(config.RequestedVersion) && manifest.Version != config.RequestedVersion)
            throw new InvalidDataException("The direct manifest no longer matches the explicitly selected version.");
        ValidateManifest(manifest);
        if (config.SchemaVersion < 2 && config.Packages.Count == 0) return;
        if (config.SchemaVersion >= 2)
        {
            if (!string.IsNullOrWhiteSpace(config.ProjectId) && !string.Equals(manifest.AppId, config.ProjectId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Manifest appId '{manifest.AppId}' does not match selected project '{config.ProjectId}'.");
            if (!string.Equals(manifest.Platform, config.TargetPlatform, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Manifest platform '{manifest.Platform}' does not match selected platform '{config.TargetPlatform}'.");
            if (!string.IsNullOrWhiteSpace(config.ResolvedReleaseVersion) &&
                !string.Equals(manifest.Version, config.ResolvedReleaseVersion, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Manifest version '{manifest.Version}' does not match catalog release '{config.ResolvedReleaseVersion}'.");
            if (!string.Equals(manifest.Channel, config.Channel, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Manifest channel '{manifest.Channel}' does not match selected channel '{config.Channel}'.");
            if (manifest.Files.Count > config.Security.MaxManifestFiles)
                throw new InvalidDataException("Manifest file count exceeds the configured limit.");
        }
        _ = ValidateRequiredDownloadBudget(manifest, config);
    }

    private static (long Remaining, HashSet<string> Ids) ValidateRequiredDownloadBudget(LauncherManifest manifest, LauncherConfig config)
    {
        var remaining = config.Security.MaxTotalDownloadBytes;
        foreach (var file in manifest.Files)
        {
            if (config.SchemaVersion >= 2 && file.Size > config.Security.MaxSingleFileBytes)
                throw new InvalidDataException($"Manifest file exceeds the configured size limit: {file.Path}");
            TakeDownloadBudget(ref remaining, file.Size);
        }

        var packageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in config.Packages.Where(package => package.Required))
        {
            _ = ValidatePackage(package, config);
            if (!packageIds.Add(package.Id)) throw new InvalidOperationException($"Duplicate package id: {package.Id}");
            TakeDownloadBudget(ref remaining, package.Size);
        }
        return (remaining, packageIds);
    }

    private static void TakeDownloadBudget(ref long remaining, long size)
    {
        if (size > remaining)
            throw new InvalidDataException("Manifest total download size exceeds the configured limit.");
        remaining -= size;
    }
}
