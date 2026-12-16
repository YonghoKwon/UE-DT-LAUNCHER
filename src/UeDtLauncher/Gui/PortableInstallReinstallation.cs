using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    private const string TargetOwner = ".uedt-reinstall-owner.json";
    internal static readonly AsyncLocal<Action<string>?> ReinstallBoundary = new(); // Test seam.

    internal sealed record ReinstallIntent(string Generation, string Root, string SourceId,
        string ManifestHash, bool Verified = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Activated = false);
    internal sealed record ReinstallPlan(Destination Destination, LauncherConfig Target, ManifestDocument Manifest,
        string Key, string Journal, ReinstallIntent Intent, bool Resuming, LauncherConfig? UnmovedTarget = null);

    internal void PreflightReinstallFolder(string root, ReleaseSelection? retainedRelease)
    {
        EnsureUnchanged();
        var original = ReadConfiguration();
        if (_context.Selection is { } selection) VersionedReleasePaths.Bind(original, selection);
        var source = retainedRelease is null ? original : ReadRetainedInstallation(original, retainedRelease);
        var paths = ReinstallPaths(source, retainedRelease is null ? null : original);
        var target = source.SimpleLayout is { IsShort: true } ? FolderFor(root, shortLayout: true)
            : ResolveDestination(root, source.SimpleLayout is null ? original.SelectedRelease : null).Directory;
        CheckMoveTopology(original, root, target, source.SimpleLayout);
        if (source.SimpleLayout is not null)
        {
            SimpleInstallLayout.ValidateSeparation(source, target, paths,
                source.SimpleLayout.IsShort ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) : null);
            SimpleFolderSwap.ValidatePaths(target);
        }
        else
        {
            ProtectedInstallPath.Check(target, previous: false, paths);
            EnsureDestinationHasNoLinks(target);
        }
    }

    internal async Task<ReinstallPlan> PrepareReinstallAsync(string root, CancellationToken token,
        ReleaseSelection? retainedRelease = null)
    {
        EnsureUnchanged();
        var original = ReadConfiguration(confirmRecommendation: retainedRelease is not null);
        using var http = SecureHttpClientFactory.Create(original);
        await CatalogResolver.ResolveAsync(original, http, cancellationToken: token);
        if (_context.Selection != original.SelectedRelease ||
            !string.IsNullOrWhiteSpace(original.CatalogUrl) && !original.CatalogAuthenticated)
            throw new InvalidDataException("현재 설치의 권한과 배포를 확인할 수 없습니다.");
        var manifest = await ManifestDownloader.DownloadAsync(original, http, cancellationToken: token);
        if (!manifest.SignatureVerified || original.Packages.Count != 0 ||
            string.IsNullOrWhiteSpace(original.CatalogUrl) && string.IsNullOrWhiteSpace(original.Security.CredentialName))
            throw new InvalidOperationException("서명된 파일 배포만 새 위치에 다시 설치할 수 있습니다.");
        var source = retainedRelease is null ? original : ReadRetainedInstallation(original, retainedRelease);
        var unmovedTarget = retainedRelease is null ? null : original;
        await RequireRelocationSourceAsync(source, manifest, unmovedTarget, token);

        var selection = original.SelectedRelease;
        var simple = source.SimpleLayout;
        var (choice, directory) = ResolveDestination(root, simple is null ? selection : null);
        if (simple is { IsShort: true }) directory = FolderFor(choice, shortLayout: true);
        CheckMoveTopology(original, choice, directory, simple);
        var key = simple switch
        {
            { IsShort: true } => PortableInstallLocations.ShortKey(_context.ProjectId, _context.Environment, _context.Channel, _context.Platform),
            not null => PortableInstallLocations.TrackSimpleKey(_context.ProjectId, _context.Environment, _context.Channel, _context.Platform),
            _ => selection?.ReleaseId ?? PortableInstallLocations.LegacyKey(_context.ProjectId, _context.Platform)
        };
        var journal = SafePath.ResolveInsideChecked(simple?.StateDirectory ?? Path.GetDirectoryName(original.InstallStatePath)!, "reinstall.json");
        var prior = File.Exists(journal) ? await ReadReinstallIntentAsync(journal, token) : null;
        var intent = new ReinstallIntent(prior?.Generation ?? Guid.NewGuid().ToString("N"), choice,
            RuntimeStore.InstallationId(source), ResumeCache.Digest(manifest.Json));
        if (prior is not null && (prior with { Verified = false }) != intent)
            throw new InvalidOperationException("이전 재설치의 폴더, 설정 또는 서명 배포가 다릅니다. 이전 설치 위치를 계속 사용할 수 있습니다.");

        var target = ReadConfiguration();
        var releaseUsesVersionedOverride = PortableInstallLocations.Find(source, key, source.TargetPlatform)?.NewInstallOnly == true;
        PortableInstallLocations.Set(target, key, new(directory, intent.Generation) { NewInstallOnly = releaseUsesVersionedOverride });
        // Use the already authenticated selection and the pinned Manifest URL for the detached engine run.
        target.ManifestUrl = original.ManifestUrl;
        target.ManifestSignatureUrl = original.ManifestSignatureUrl;
        target.ResolvedReleaseVersion = original.ResolvedReleaseVersion;
        target.CatalogAuthenticated = original.CatalogAuthenticated;
        target.AuthenticatedCatalog = original.AuthenticatedCatalog;
        if (selection is not null) VersionedReleasePaths.Bind(target, selection);
        else LauncherPaths.ResolveInPlace(target, _configPath, _legacyOverride ? _oldRoot : null);
        target.LaunchAfterUpdate = false;
        target.Performance.ReusePreviousInstallations = false;
        target.ExpectedResumeManifestSha256 = intent.ManifestHash;
        target.SimpleSourceMatch = SimpleInstallSourceMatch.ExactIfInstalled;
        var destination = new Destination(choice, directory, source.StateRootDir, target.StagingDir,
            manifest.Manifest.Files.Sum(file => file.Size), manifest.Manifest.Files.Select(file => file.Path).ToArray(),
            ReinstallPaths(source, unmovedTarget), source);
        if (target.SimpleLayout is { } targetSimple)
            destination = destination.WithDetachedStage(targetSimple);
        destination = await CheckReinstallSpaceAsync(destination, manifest.Manifest, prior, token);
        return new(destination, target, manifest, key, journal, prior ?? intent, prior is not null, unmovedTarget);
    }

    private ProtectedInstallPath[] ReinstallPaths(LauncherConfig source, LauncherConfig? unmovedTarget) =>
    [
        .. VersionedPaths(source),
        new("기존 설치 폴더", source.InstallDir),
        new("권장 버전 설치 폴더", unmovedTarget?.InstallDir),
        new("기존 직전 보관 폴더", source.SimpleLayout?.Previous),
        .. (source.SelectedRelease is null ? PortableInstallTopology.SavedPathsForDirectMove(source).Concat(
            source.Projects.Where(project => !string.IsNullOrWhiteSpace(project.InstallPath))
                .Select(project => new ProtectedInstallPath("프로젝트에 지정된 설치 위치",
                    LauncherPaths.ResolveConfigRelative(_configPath, project.InstallPath!)))) : [])
    ];

    private static void CheckMoveTopology(LauncherConfig config, string root, string destination, SimpleInstallLayout? simple)
    {
        if (config.SelectedRelease is not { } release) return;
        var kind = simple is null ? InstallRootKind.Versioned : simple.IsShort ? InstallRootKind.Short : InstallRootKind.Simple;
        PortableInstallTopology.Check(config, destination, kind, simple is { IsShort: true } ? Path.GetFullPath(root) : null,
            release, simple?.LocationKey(release) ?? release.ReleaseId,
            simple is null ? [] : [SimpleInstallLayout.PreviousPath(destination), SingleInstanceLock.LockPathFor(destination)]);
    }

    internal async Task ReinstallAsync(ReinstallPlan plan, Action<LauncherProgress> progress, CancellationToken token)
    {
        var source = plan.Destination.ExistingConfiguration;
        using var service = RuntimeServiceState.Lock(source);
        var unmovedTarget = plan.UnmovedTarget;
        var sourceFirst = unmovedTarget is null ||
            string.CompareOrdinal(RuntimeStore.InstallationId(source), RuntimeStore.InstallationId(unmovedTarget)) <= 0;
        var first = sourceFirst ? source : unmovedTarget!;
        var second = sourceFirst ? unmovedTarget : source;
        using var firstLease = InstallationMutationLease.AcquireMaintenance(first);
        using var secondLease = second is null ? null : InstallationMutationLease.AcquireMaintenance(second);
        EnsureUnchanged();
        var serviceSnapshot = await RequireRelocationSourceAsync(source, plan.Manifest, unmovedTarget, token);
        if (plan.Target.SimpleLayout is not null && serviceSnapshot is not null)
            throw new InvalidOperationException("무인 서비스 배포는 기존 버전별 위치에서 관리해 주세요.");
        await CheckReinstallSpaceAsync(plan.Destination, plan.Manifest.Manifest, plan.Resuming ? plan.Intent : null, token);
        ProbeInstallDirectory(plan.Destination.Root, plan.Destination.InstallDirectory);
        var intent = plan.Intent;
        if (plan.Resuming)
        {
            if (await ReadReinstallIntentAsync(plan.Journal, token) != intent)
                throw new InvalidDataException("재설치 준비 기록이 바뀌었습니다.");
        }
        else
        {
            await JsonFiles.WriteAsync(plan.Journal, intent, overwrite: false, token);
        }
        ReinstallBoundary.Value?.Invoke("intent-written");

        var owner = SafePath.ResolveInsideChecked(plan.Target.InstallDir, TargetOwner);
        if (!intent.Verified && plan.Target.SimpleLayout is { } simple)
        {
            using var engine = new LauncherEngine(plan.Target, progress, echoToConsole: false);
            await engine.RunSimpleUnderServiceLockAsync(simple, token);
            ReinstallBoundary.Value?.Invoke("target-installed");
        }
        else if (!intent.Verified)
        {
            Directory.CreateDirectory(plan.Target.InstallDir);
            if (!File.Exists(owner))
            {
                if (Directory.EnumerateFileSystemEntries(plan.Target.InstallDir).Any())
                    throw new IOException("새 설치 위치에 다른 파일이 있습니다.");
                // Establish the new identity while the directory is still empty. A marker would look
                // like a pre-supervision installation to the engine's runtime guard.
                using var initialization = InstallationMutationLease.Acquire(plan.Target);
                await JsonFiles.WriteAsync(owner, intent.Generation, overwrite: false, token);
            }
            if (await JsonFiles.ReadAsync<string>(owner, token) != intent.Generation)
                throw new InvalidDataException("새 설치 위치의 작업 표식을 확인할 수 없습니다.");
            ValidateTargetInventory(plan, allowOwner: true);
            using var engine = new LauncherEngine(plan.Target, progress, echoToConsole: false);
            using var prepared = await engine.PrepareAsync(token);
            await engine.CommitPreparedAsync(prepared, token);
            ReinstallBoundary.Value?.Invoke("target-installed");
        }

        using var targetLease = InstallationMutationLease.AcquireMaintenance(plan.Target);
        await VerifyTargetAsync(plan, token);
        if (!intent.Verified)
        {
            intent = intent with { Verified = true };
            await JsonFiles.WriteAsync(plan.Journal, intent, token);
        }
        if (File.Exists(owner))
        {
            if (await JsonFiles.ReadAsync<string>(owner, token) != intent.Generation)
                throw new InvalidDataException("새 설치 작업 표식이 바뀌었습니다.");
            File.Delete(owner);
        }
        await VerifyTargetAsync(plan, token);
        // A fresh authenticated read is required even when resuming a previously verified destination.
        await VerifyReinstallAuthorityAsync(plan, token);

        var serviceKey = serviceSnapshot is null ? null : RuntimeServiceState.StageRelocation(plan.Target, serviceSnapshot, intent.Generation);
        ReinstallBoundary.Value?.Invoke("before-activation");
        WithConfigurationSaveLock(() =>
        {
            var updated = (JsonObject)_document.DeepClone();
            UpdateMap(updated, "portableInstallLocations", plan.Key, JsonSerializer.SerializeToNode(
                PortableInstallLocations.Find(plan.Target, plan.Key, plan.Target.TargetPlatform)!, JsonFiles.Options)!);
            if (serviceKey is not null)
                UpdateMap(updated, "portableServiceStateGenerations", serviceKey, JsonValue.Create(intent.Generation)!);
            SaveConfiguration(updated, () =>
            {
                token.ThrowIfCancellationRequested();
                firstLease.Validate(first);
                if (second is not null) secondLease!.Validate(second);
                targetLease.Validate(plan.Target);
                RequireReinstallIdle(source);
                RequireSimpleReinstallSource(source);
                if (unmovedTarget is not null) RequireUninstalledTarget(unmovedTarget);
                ValidateTargetInventory(plan, allowOwner: false);
                if (OperatingSystem.IsWindows() && plan.Target.SimpleLayout is null && plan.Target.SelectedRelease is { } release)
                {
                    VersionedReinstallHistory.RememberActiveGeneration(unmovedTarget ?? source, release, token);
                    ReinstallBoundary.Value?.Invoke("history-recorded");
                    EnsureUnchanged();
                }
            });
        });

        if (OperatingSystem.IsWindows() && plan.Target.SimpleLayout is null && plan.Target.SelectedRelease is not null)
        {
            try
            {
                if (await ReadReinstallIntentAsync(plan.Journal, CancellationToken.None) != intent)
                    throw new InvalidDataException("재설치 준비 기록이 바뀌었습니다.");
                await JsonFiles.WriteAsync(plan.Journal, intent with { Activated = true }, CancellationToken.None);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                // The saved generation remains the confirmation of an activated installation.
                progress(new LauncherProgress("Recovery", "새 설치 위치는 적용됐습니다. 재설치 이력에 완료 상태를 기록하지 못했습니다."));
            }
        }
    }

    private static async Task<Destination> CheckReinstallSpaceAsync(Destination plan, LauncherManifest manifest,
        ReinstallIntent? intent, CancellationToken token)
    {
        if (plan.ExistingConfiguration.SimpleLayout is not null)
        {
            var shortBase = plan.ExistingConfiguration.SimpleLayout.IsShort ? plan.Root : null;
            SimpleInstallLayout.ValidateSeparation(plan.ExistingConfiguration, plan.InstallDirectory, plan.ProtectedPaths, shortBase);
            SimpleFolderSwap.ValidatePaths(plan.InstallDirectory);
        }
        if (intent is null)
        {
            ValidateDestination(plan, DiskSpace.AvailableBytes);
            return plan;
        }
        var withoutPayload = plan with { PayloadBytes = 0 };
        ValidateDestination(withoutPayload, DiskSpace.AvailableBytes, resuming: true);
        if (intent.Verified) return withoutPayload;

        long remaining = 0;
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            var path = SafePath.ResolveInsideChecked(plan.InstallDirectory, file.Path);
            if (!File.Exists(path) || new FileInfo(path).Length != file.Size ||
                !await Hashing.Sha256MatchesAsync(path, file.Sha256, token))
                remaining = checked(remaining + file.Size);
        }
        var outstanding = plan with { PayloadBytes = remaining };
        ValidateDestination(outstanding, DiskSpace.AvailableBytes, resuming: true);
        return outstanding;
    }

    internal static void UpdateMap(JsonObject document, string property, string key, JsonNode value)
    {
        var name = PropertyName(document, property);
        if (document[name] is null) document[name] = new JsonObject();
        var map = document[name] as JsonObject ?? throw new InvalidDataException("설치 위치 설정을 확인할 수 없습니다.");
        map[PropertyName(map, key, SafePath.FileSystemComparer)] = value;
    }

    private async Task VerifyReinstallAuthorityAsync(ReinstallPlan plan, CancellationToken token)
    {
        var config = ReadConfiguration(confirmRecommendation: plan.UnmovedTarget is not null);
        if (string.IsNullOrWhiteSpace(config.CatalogUrl))
        {
            await LaunchPolicy.VerifyOnlineAsync(config, token,
                new DirectManifestLaunchIdentity(plan.Manifest.Manifest.Version, plan.Intent.ManifestHash));
            return;
        }
        using var http = SecureHttpClientFactory.Create(config);
        await CatalogResolver.ResolveAsync(config, http, cancellationToken: token);
        var current = await ManifestDownloader.DownloadAsync(config, http, cancellationToken: token);
        if (!config.CatalogAuthenticated || _context.Selection != config.SelectedRelease ||
            !current.SignatureVerified || ResumeCache.Digest(current.Json) != plan.Intent.ManifestHash)
            throw new InvalidDataException("서버의 서명된 배포가 바뀌었습니다. 기존 설치 위치를 유지합니다.");
    }

    private LauncherConfig ReadConfiguration(bool confirmRecommendation = false)
    {
        var config = _document.Deserialize<LauncherConfig>(JsonFiles.Options)!;
        config.ProjectId = _context.ProjectId;
        config.ClientProfile = _clientProfile;
        _context.Pin(config);
        if (confirmRecommendation && _context.VersionPolicy == "latest")
        {
            config.VersionPolicy = "latest";
            config.RequestedVersion = null;
        }
        LauncherPaths.ResolveValidatedInPlace(config, _configPath, readOnly: true);
        if (_context.Selection is null && _legacyOverride) LauncherPaths.ResolveInPlace(config, _configPath, _oldRoot);
        return config;
    }

    private static async Task<ReinstallIntent> ReadReinstallIntentAsync(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > 8192)
            throw new InvalidDataException("재설치 준비 기록을 확인할 수 없습니다.");
        var intent = await JsonFiles.ReadAsync<ReinstallIntent>(path, token);
        if (!Guid.TryParseExact(intent.Generation, "N", out _))
            throw new InvalidDataException("재설치 준비 세대를 확인할 수 없습니다.");
        return intent;
    }

    private LauncherConfig ReadRetainedInstallation(LauncherConfig original, ReleaseSelection retained)
    {
        if (original.SelectedRelease is not { } selected || retained.Version == selected.Version ||
            (retained with { Version = selected.Version }) != selected)
            throw new InvalidDataException("기존 설치와 선택한 업데이트의 대상이 일치하지 않습니다.");
        var source = ReadConfiguration();
        source.RequestedVersion = retained.Version;
        source.ResolvedReleaseVersion = retained.Version;
        VersionedReleasePaths.Bind(source, retained);
        return source;
    }

    private static async Task<ServiceRuntimeSnapshot?> RequireRelocationSourceAsync(LauncherConfig source, ManifestDocument manifest,
        LauncherConfig? unmovedTarget, CancellationToken token)
    {
        RequireReinstallIdle(source);
        RuntimeStore.RequireQuiescent(source);
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(source.InstallDir)!, source.InstallDir);
        SafePath.EnsureNoReparsePoints(source.SimpleLayout?.Root ?? source.StateRootDir, source.InstallStatePath);
        RequireSimpleReinstallSource(source);
        var state = await JsonFiles.ReadAsync<InstallState>(source.InstallStatePath, token);
        var installed = await JsonFiles.ReadAsync<LauncherManifest>(source.InstalledManifestPath, token);
        LauncherEngine.ValidateManifest(installed, source);
        var version = unmovedTarget is null ? manifest.Manifest.Version : source.SelectedRelease!.Version;
        if (!File.Exists(SafePath.ResolveInsideChecked(source.InstallDir, installed.EntryPoint)) ||
            installed.Version != version || state.Version != version ||
            (unmovedTarget is null && state.ManifestSha256 != ResumeCache.Digest(manifest.Json)))
            throw new InvalidDataException("설치한 릴리스와 현재 서명된 배포가 일치해야 합니다.");
        var service = RuntimeServiceState.RequireRelocationSource(source, version);
        if (unmovedTarget is not null)
        {
            RequireUninstalledTarget(unmovedTarget);
            if (service is not null) throw new InvalidOperationException("무인 서비스가 사용하는 배포는 기존 설치 위치에서 관리해 주세요.");
        }
        return service;
    }

    private static void RequireSimpleReinstallSource(LauncherConfig config)
    {
        if (config.SimpleLayout is { } layout)
            SimpleInstallLayout.RequireExactRelease(layout.ReadInstallation(layout.Root)?.Release, config.SelectedRelease);
    }

    private static void RequireUninstalledTarget(LauncherConfig config)
    {
        RequireReinstallIdle(config);
        RuntimeStore.RequireQuiescent(config);
        if (File.Exists(config.InstalledManifestPath) || File.Exists(config.InstallStatePath) ||
            (ExistingAttributes(config.InstallDir) is { } attributes &&
                ((attributes & FileAttributes.Directory) == 0 || (attributes & FileAttributes.ReparsePoint) != 0 ||
                    Directory.EnumerateFileSystemEntries(config.InstallDir).Any())))
            throw new InvalidOperationException("선택한 업데이트 위치에 설치나 작업 기록이 있습니다. 상태를 다시 확인해 주세요.");
    }

    private static void RequireReinstallIdle(LauncherConfig config)
    {
        if (File.Exists(UpdateTransactionManager.JournalPath(config)))
            throw new RelocationBlockedException(RelocationBlock.Transaction);
        new OperationRegistry(Path.Combine(config.StateRootDir, "operations"))
            .RequireRelocationIdle(config.SelectedRelease, RuntimeIdentities.Current());
    }

    internal async Task<LauncherUiOperationResult?> ResolveBlockedOperationAsync(OperationStatus operation, bool resume,
        Action<LauncherProgress> progress, FileLogger? logger,
        Func<IReadOnlyList<string>, CancellationToken, Task<bool>> confirmFiles, CancellationToken token)
    {
        EnsureUnchanged();
        var config = ReadConfiguration();
        var generation = new PortableConfigGeneration(_configPath, _original,
            OperatingSystem.IsLinux() ? _physicalConfigPath : null);
        using var current = generation.OpenCurrent();
        var registry = new OperationRegistry(Path.Combine(config.StateRootDir, "operations"));
        if (resume && !LauncherUiOperations.CanResume(operation, operation.Selection))
            throw new InvalidOperationException("재개할 배포 기록을 확인할 수 없습니다.");
        token.ThrowIfCancellationRequested();
        LauncherUiOperationResult? result = null;
        try
        {
            await registry.ResolveRelocationRecordAsync(operation, RuntimeIdentities.Current(), resume ? async () =>
            {
                var release = operation.Selection!;
                var context = _context with { Selection = release, VersionPolicy = "exact", RequestedVersion = release.Version };
                config.PortableConfigGeneration = generation;
                config.ConfirmSimpleFiles = confirmFiles;
                config.SelfUpdate = null;
                config.UiResumeOperation = operation;
                result = await LauncherUiOperations.ExecuteAsync(context, config, operation.Command == "repair", launch: false,
                    progress, logger, token);
            } : null);
        }
        catch (Exception error) when (result is not null && error is
            (IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException))
        {
            return result with
            {
                Completion = LauncherUiCompletion.CommittedRefreshRequired,
                FollowUpFailure = new("OperationArchive", result.FollowUpFailure is { } original
                    ? new AggregateException(original.Error, error) : error)
            };
        }
        return result;
    }

    private static async Task VerifyTargetAsync(ReinstallPlan plan, CancellationToken token)
    {
        ValidateTargetInventory(plan, allowOwner: true);
        var config = plan.Target;
        if (File.Exists(UpdateTransactionManager.JournalPath(config)) ||
            RuntimeStore.Read(config) is not { State: RuntimeState.Quiescent, Origin: "new-install" })
            throw new InvalidDataException("새 설치의 런타임 기록을 확인할 수 없습니다.");
        var state = await JsonFiles.ReadAsync<InstallState>(config.InstallStatePath, token);
        if (state.ManifestSha256 != plan.Intent.ManifestHash)
            throw new InvalidDataException("새 설치가 점검한 서명 배포와 일치하지 않습니다.");
        var status = await ManagedProjectStatusInspector.InspectAsync(config, plan.Manifest.Manifest, token);
        if (!status.IsInstalled || status.UpdateRequired)
            throw new InvalidDataException("새 설치 파일이 서명된 배포와 일치하지 않습니다.");
    }

    private static void ValidateTargetInventory(ReinstallPlan plan, bool allowOwner)
    {
        var root = plan.Target.InstallDir;
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(root)!, root);
        var simple = plan.Target.SimpleLayout;
        if (simple is not null && simple.ReadInstallation(root)?.Release != plan.Target.SelectedRelease)
            throw new InvalidDataException("새 단순 폴더의 설치 기록을 확인할 수 없습니다.");
        var files = plan.Manifest.Manifest.Files.Select(file => SafePath.ResolveInside(root, file.Path))
            .ToHashSet(SafePath.FileSystemComparer);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var kind = File.GetAttributes(path);
                if ((kind & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("새 설치 폴더에는 링크를 사용할 수 없습니다.");
                if (simple is not null && directory == root &&
                    SafePath.FileSystemComparer.Equals(Path.GetFileName(path), SimpleInstallLayout.Metadata)) continue;
                if ((kind & FileAttributes.Directory) != 0) pending.Push(path);
                else if (!files.Contains(path) && !(allowOwner && directory == root && Path.GetFileName(path) == TargetOwner))
                    throw new IOException("새 설치 위치에서 배포에 없는 파일을 발견했습니다.");
            }
        }
    }
}
