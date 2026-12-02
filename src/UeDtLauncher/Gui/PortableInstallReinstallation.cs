using System.Text.Json;
using System.Text.Json.Nodes;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    private const string TargetOwner = ".uedt-reinstall-owner.json";
    internal static readonly AsyncLocal<Action<string>?> ReinstallBoundary = new(); // Test seam.

    internal sealed record ReinstallIntent(string Generation, string Root, string SourceId,
        string ManifestHash, bool Verified = false);
    internal sealed record ReinstallPlan(Destination Destination, LauncherConfig Target, ManifestDocument Manifest,
        string Key, string Journal, ReinstallIntent Intent, bool Resuming);

    internal async Task<ReinstallPlan> PrepareReinstallAsync(string root, CancellationToken token)
    {
        EnsureUnchanged();
        var source = ReadConfiguration();
        using var http = SecureHttpClientFactory.Create(source);
        await CatalogResolver.ResolveAsync(source, http, cancellationToken: token);
        if (_context.Selection != source.SelectedRelease ||
            !string.IsNullOrWhiteSpace(source.CatalogUrl) && !source.CatalogAuthenticated)
            throw new InvalidDataException("현재 설치의 권한과 배포를 확인할 수 없습니다.");
        var manifest = await ManifestDownloader.DownloadAsync(source, http, cancellationToken: token);
        if (!manifest.SignatureVerified || source.Packages.Count != 0 ||
            string.IsNullOrWhiteSpace(source.CatalogUrl) && string.IsNullOrWhiteSpace(source.Security.CredentialName))
            throw new InvalidOperationException("서명된 파일 배포만 새 위치에 다시 설치할 수 있습니다.");
        await RequireReinstallSourceAsync(source, manifest, token);
        RuntimeServiceState.RequireRelocationSource(source, manifest.Manifest.Version);

        if (!Path.IsPathFullyQualified(root)) throw new IOException("로컬 설치 폴더를 선택해 주세요.");
        var choice = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var selection = source.SelectedRelease;
        var key = selection?.ReleaseId ?? PortableInstallLocations.LegacyKey(_context.ProjectId, _context.Platform);
        var journal = SafePath.ResolveInsideChecked(Path.GetDirectoryName(source.InstallStatePath)!, "reinstall.json");
        var prior = File.Exists(journal) ? await ReadReinstallIntentAsync(journal, token) : null;
        var intent = new ReinstallIntent(prior?.Generation ?? Guid.NewGuid().ToString("N"), choice,
            RuntimeStore.InstallationId(source), ResumeCache.Digest(manifest.Json));
        if (prior is not null && (prior with { Verified = false }) != intent)
            throw new InvalidOperationException("이전 재설치의 폴더, 설정 또는 서명 배포가 다릅니다. 이전 설치 위치를 계속 사용할 수 있습니다.");

        var directory = selection is not null ? SafePath.ResolveInside(choice, selection.ReleaseId) : choice;
        var target = ReadConfiguration();
        PortableInstallLocations.Set(target, key, new(directory, intent.Generation));
        // Use the already authenticated selection and the pinned Manifest URL for the detached engine run.
        target.ManifestUrl = source.ManifestUrl;
        target.ManifestSignatureUrl = source.ManifestSignatureUrl;
        target.ResolvedReleaseVersion = source.ResolvedReleaseVersion;
        target.CatalogAuthenticated = source.CatalogAuthenticated;
        target.AuthenticatedCatalog = source.AuthenticatedCatalog;
        if (selection is not null) VersionedReleasePaths.Bind(target, selection);
        else LauncherPaths.ResolveInPlace(target, _configPath, _legacyOverride ? _oldRoot : null);
        target.LaunchAfterUpdate = false;
        target.Performance.ReusePreviousInstallations = false;
        target.ExpectedResumeManifestSha256 = intent.ManifestHash;
        var protectedPaths = new List<string> { source.InstallDir, _configPath, _physicalConfigPath, source.StateRootDir, source.LogDir,
            (DeviceCredentials.StorageLayout(source) ?? ManagedLauncherPathLayout.Current()).CredentialRoot,
            Path.Combine(LauncherUpdateStartup.BaseDirectory, PortableLauncherUpdate.VersionsDirectory) };
        if (source.SelfUpdate is { } selfUpdate) protectedPaths.Add(selfUpdate.InstallDir);
        if (source.PortableInstallLocations is { } oldLocations)
            protectedPaths.AddRange(oldLocations.Values.Select(value => value.InstallDirectory));
        var destination = new Destination(choice, directory, source.StateRootDir, target.StagingDir,
            manifest.Manifest.Files.Sum(file => file.Size), manifest.Manifest.Files.Select(file => file.Path).ToArray(),
            protectedPaths, source);
        destination = await CheckReinstallSpaceAsync(destination, manifest.Manifest, prior, token);
        return new(destination, target, manifest, key, journal, prior ?? intent, prior is not null);
    }

    internal async Task ReinstallAsync(ReinstallPlan plan, Action<LauncherProgress> progress, CancellationToken token)
    {
        var source = plan.Destination.ExistingConfiguration;
        using var service = RuntimeServiceState.Lock(source);
        using var sourceLease = InstallationMutationLease.AcquireMaintenance(source);
        EnsureUnchanged();
        await RequireReinstallSourceAsync(source, plan.Manifest, token);
        var serviceSnapshot = RuntimeServiceState.RequireRelocationSource(source, plan.Manifest.Manifest.Version);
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
        if (!intent.Verified)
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
                new PortableInstallLocationOverride(plan.Target.InstallDir, intent.Generation), JsonFiles.Options)!);
            if (serviceKey is not null)
                UpdateMap(updated, "portableServiceStateGenerations", serviceKey, JsonValue.Create(intent.Generation)!);
            SaveConfiguration(updated, () =>
            {
                token.ThrowIfCancellationRequested();
                sourceLease.Validate(source);
                targetLease.Validate(plan.Target);
                RequireReinstallIdle(source);
                ValidateTargetInventory(plan, allowOwner: false);
            });
        });
    }

    private static async Task<Destination> CheckReinstallSpaceAsync(Destination plan, LauncherManifest manifest,
        ReinstallIntent? intent, CancellationToken token)
    {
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
        var config = ReadConfiguration();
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

    private LauncherConfig ReadConfiguration()
    {
        var config = _document.Deserialize<LauncherConfig>(JsonFiles.Options)!;
        config.ProjectId = _context.ProjectId;
        config.ClientProfile = _clientProfile;
        _context.Pin(config);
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

    private static async Task RequireReinstallSourceAsync(LauncherConfig source, ManifestDocument manifest, CancellationToken token)
    {
        RuntimeStore.RequireQuiescent(source);
        RequireReinstallIdle(source);
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(source.InstallDir)!, source.InstallDir);
        SafePath.EnsureNoReparsePoints(source.StateRootDir, source.InstallStatePath);
        var state = await JsonFiles.ReadAsync<InstallState>(source.InstallStatePath, token);
        var installed = await JsonFiles.ReadAsync<LauncherManifest>(source.InstalledManifestPath, token);
        LauncherEngine.ValidateManifest(installed, source);
        if (!File.Exists(SafePath.ResolveInsideChecked(source.InstallDir, installed.EntryPoint)) ||
            installed.Version != manifest.Manifest.Version || state.ManifestSha256 != ResumeCache.Digest(manifest.Json))
            throw new InvalidDataException("설치한 릴리스와 현재 서명된 배포가 일치해야 합니다.");
    }

    private static void RequireReinstallIdle(LauncherConfig config)
    {
        if (File.Exists(UpdateTransactionManager.JournalPath(config)))
            throw new InvalidOperationException("완료되지 않은 설치 또는 복원을 먼저 복구해 주세요.");
        new OperationRegistry(Path.Combine(config.StateRootDir, "operations")).RequireRelocationIdle(config.SelectedRelease);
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
                if ((kind & FileAttributes.Directory) != 0) pending.Push(path);
                else if (!files.Contains(path) && !(allowOwner && directory == root && Path.GetFileName(path) == TargetOwner))
                    throw new IOException("새 설치 위치에서 배포에 없는 파일을 발견했습니다.");
            }
        }
    }
}
