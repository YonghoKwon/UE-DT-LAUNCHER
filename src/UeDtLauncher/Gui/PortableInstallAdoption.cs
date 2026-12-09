using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    [SupportedOSPlatform("linux")]
    internal LauncherConfig ReadAdoptionSource(ReleaseSelection track)
    {
        EnsureUnchanged();
        var raw = _document.Deserialize<LauncherConfig>(JsonFiles.Options)!;
        if ((raw.ProjectId ?? "default") != _context.ProjectId || raw.Environment != _context.Environment ||
            raw.Channel != _context.Channel || raw.TargetPlatform != _context.Platform ||
            raw.VersionPolicy != _context.VersionPolicy || raw.RequestedVersion != _context.RequestedVersion)
            throw new IOException("선택한 배포 설정이 바뀌었습니다. 다시 확인해 주세요.");
        var source = ReadConfiguration();
        VersionedReleasePaths.Bind(source, track, forLocationEdit: true);
        return source;
    }

    internal static IEnumerable<LauncherConfig> AdoptionInstallations(LauncherConfig source)
    {
        var track = source.SelectedRelease!;
        yield return source;
        if (source.SimpleLayout is not null) yield break;
        var root = VersionedReleasePaths.TrackRoot(source, track) ?? source.VersionedInstallRoot!;
        var directory = SafePath.ResolveInsideChecked(root, $"{track.ProjectId}/{track.Environment}/{track.Channel}");
        SafePath.EnsureNoReparsePoints("/", directory);
        var onDisk = Directory.Exists(directory) ? Directory.EnumerateDirectories(directory).Select(Path.GetFileName) : [];
        var saved = source.PortableInstallLocations?.Keys.Select(key => key.Split('/'))
            .Where(parts => parts.Length == 5 && parts[0] == track.ProjectId && parts[1] == track.Environment &&
                parts[2] == track.Channel && parts[4] == track.Platform).Select(parts => parts[3]) ?? [];
        foreach (var version in onDisk.Concat(saved).Distinct(StringComparer.Ordinal))
        {
            if (version is null || version == track.Version) continue;
            var selection = track with { Version = version };
            selection.Validate();
            var other = source.CopyForSimpleWork();
            VersionedReleasePaths.Bind(other, selection, forLocationEdit: true);
            if (Directory.Exists(other.InstallDir) || File.Exists(other.InstallStatePath) || File.Exists(other.InstalledManifestPath))
                yield return other;
        }
    }

    [SupportedOSPlatform("linux")]
    internal void CheckAdoptionTarget(LauncherConfig source, string root, bool versioned)
    {
        var paths = VersionedPaths(source).Concat(new ProtectedInstallPath[]
        {
            new("실행 파일", Environment.ProcessPath), new("사용자 데이터 폴더", source.RuntimeData?.RootDirectory),
            new("CA 인증서", source.Security.CustomCaCertificatePath)
        }).Concat(source.Security.TrustedSigningKeys.Select(key => new ProtectedInstallPath("배포 서명 공개 키", key.PublicKeyPath)));
        ProtectedInstallPath.Check(root, previous: false, paths);
        var release = source.SelectedRelease!;
        if (versioned)
            PortableInstallTopology.Check(source, root, InstallRootKind.Versioned, root, release, release.ReleaseId);
        else
        {
            CheckFolderTopology(source, root, shortLayout: false);
            SimpleInstallLayout.ValidateSeparation(source, root, paths);
            SimpleFolderSwap.ValidatePaths(root);
            SimpleFolderSwap.RequireAbsent(SimpleInstallLayout.PreviousPath(root));
        }
    }

    [SupportedOSPlatform("linux")]
    internal async Task<(LauncherConfig Config, string Retained)> AdoptAsync(LauncherConfig source, string root, bool versioned, bool confirmedStopped,
        Action<string> workCreated, CancellationToken token)
    {
        EnsureUnchanged();
        var parent = Path.GetDirectoryName(root)!;
        if (!Directory.Exists(parent)) throw new IOException("설치 폴더의 상위 폴더를 먼저 준비해 주세요.");
        RequireEmptyAdoptionFolder(root);
        using var http = SecureHttpClientFactory.Create(source);
        var track = source.SelectedRelease!;
        await ResolveAdoptionReleaseAsync(source, http, token);
        var release = source.SelectedRelease!;
        if ((release with { Version = track.Version }) != track)
            throw new InvalidDataException("인증된 배포 트랙이 선택한 설정과 다릅니다.");
        CheckAdoptionTarget(source, root, versioned);
        var manifest = await ManifestDownloader.DownloadAsync(source, http, cancellationToken: token);
        if (!manifest.SignatureVerified) throw new InvalidDataException("배포 서명을 확인할 수 없습니다.");
        if (!versioned) SimpleInstallLayout.RejectMetadataPaths(manifest.Manifest);

        var generation = Guid.NewGuid().ToString("N");
        var (updated, target) = BuildAdoptionConfiguration(source, root, versioned, generation);
        using var lane = RuntimeServiceState.Lock(source);
        var service = CheckAdoptionService(source, versioned);
        var sources = AdoptionInstallations(source).ToArray();
        var leases = new List<(LauncherConfig Config, InstallationMutationLease Lease)>();
        try
        {
            RequireAdoptionIdle(root, sources, confirmedStopped);
            RequireEmptyAdoptionFolder(root);
            foreach (var item in sources.Append(target).GroupBy(LauncherPaths.UpdateLockPath, StringComparer.Ordinal)
                .Select(group => group.First()).OrderBy(RuntimeStore.InstallationId, StringComparer.Ordinal))
            {
                SafePath.EnsureNoReparsePoints("/", LauncherPaths.UpdateLockPath(item));
                leases.Add((item, InstallationMutationLease.AcquireMaintenance(item)));
            }

            using var stage = new LinuxAdoptionStage(root, target, generation, workCreated);
            await stage.PrepareAsync(manifest, http, token);
            var confirmed = ReadConfiguration();
            await ResolveAdoptionReleaseAsync(confirmed, http, token);
            if (confirmed.SelectedRelease != release)
                throw new InvalidDataException("선택된 배포가 바뀌었습니다. 다시 확인해 주세요.");
            var current = await ManifestDownloader.DownloadAsync(confirmed, http, cancellationToken: token);
            if (!current.SignatureVerified || ResumeCache.Digest(current.Json) != ResumeCache.Digest(manifest.Json))
                throw new InvalidDataException("서명된 배포가 바뀌었습니다. 다시 확인해 주세요.");

            if (service is not null)
            {
                var key = RuntimeServiceState.StageRelocation(target, service, generation);
                UpdateMap(updated, "portableServiceStateGenerations", key, JsonValue.Create(generation)!);
            }
            string? retained = null;
            WithConfigurationSaveLock(() =>
            {
                LauncherSlotPaths.Writable(_physicalConfigPath);
                using var journal = PortableAdoptionJournal.Open(_configPath, _physicalConfigPath, create: true);
                journal.Recover();
                using var original = PortableConfigGeneration.OpenLinux(_physicalConfigPath, exclusive: true);
                EnsureUnchanged(original);
                ValidateAndPublish();
                LinuxAdoptionStage.TestBoundary.Value?.Invoke("before-config-replace");
                stage.RequirePublished(manifest, token);
                token.ThrowIfCancellationRequested();
                EnsureUnchanged(original);
                var candidateBytes = JsonSerializer.SerializeToUtf8Bytes(updated, JsonFiles.Options);
                retained = journal.Replace(_original, candidateBytes, stage.TargetDirectory, stage.TargetIdentity, original, VerifyOnDisk,
                    LinuxAdoptionStage.TestBoundary.Value);
            });
            return (target, retained!);

            void VerifyOnDisk(byte[] bytes)
            {
                var disk = JsonSerializer.Deserialize<LauncherConfig>(bytes, JsonFiles.Options)
                    ?? throw new InvalidDataException("교체한 런처 설정을 읽을 수 없습니다.");
                if (disk.IsManagedDeployment || disk.ProjectId != release.ProjectId || disk.Environment != release.Environment ||
                    disk.Channel != release.Channel || disk.TargetPlatform != release.Platform ||
                    disk.VersionPolicy != _context.VersionPolicy || disk.RequestedVersion != _context.RequestedVersion)
                    throw new InvalidDataException("디스크의 설정이 검증할 배포를 선택하지 않습니다.");
                LauncherPaths.ResolveValidatedInPlace(disk, _configPath, readOnly: true);
                VersionedReleasePaths.Bind(disk, release);
                LinuxAdoptionPath.RequireNoRunningApp(root, sources.Select(item => item.InstallDir));
                stage.RequirePublished(manifest, token, disk);
                token.ThrowIfCancellationRequested();
            }

            void ValidateAndPublish()
            {
                token.ThrowIfCancellationRequested();
                foreach (var (config, lease) in leases) lease.Validate(config);
                RequireAdoptionIdle(root, sources, confirmedStopped);
                stage.Publish(token);
                LinuxAdoptionStage.TestBoundary.Value?.Invoke("published");
                token.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            for (var index = leases.Count - 1; index >= 0; index--) leases[index].Lease.Dispose();
        }
    }

    internal static ServiceRuntimeSnapshot? CheckAdoptionService(LauncherConfig source, bool versioned, bool preflight = false)
    {
        var service = RuntimeServiceState.Read(source);
        if (!versioned && service is not null)
            throw new InvalidOperationException("무인 서비스는 versioned 설치 구조를 사용하세요.");
        if (preflight && source.VersionPolicy == "latest" && service?.Release is { } active &&
            (active with { Version = source.SelectedRelease!.Version }) == source.SelectedRelease)
        {
            source = source.CopyForSimpleWork();
            VersionedReleasePaths.Bind(source, active, forLocationEdit: true);
        }
        return RuntimeServiceState.RequireRelocationSource(source, source.SelectedRelease!.Version);
    }

    private (JsonObject Document, LauncherConfig Target) BuildAdoptionConfiguration(
        LauncherConfig source, string root, bool versioned, string generation)
    {
        var release = source.SelectedRelease!;
        var track = PortableInstallLocations.ShortKey(release.ProjectId, release.Environment, release.Channel, release.Platform);
        var simple = PortableInstallLocations.TrackSimpleKey(release.ProjectId, release.Environment, release.Channel, release.Platform);
        var updated = (JsonObject)_document.DeepClone();
        RemoveMapEntry(updated, "portableInstallLocations", track);
        RemoveMapEntry(updated, "portableInstallLocations", simple);
        if (versioned)
            UpdateMap(updated, "portableInstallLayouts", track, JsonValue.Create(root)!);
        else
            RemoveMapEntry(updated, "portableInstallLayouts", track);

        var directory = versioned ? SafePath.ResolveInside(root, release.ReleaseId) : root;
        var key = versioned ? release.ReleaseId : simple;
        UpdateMap(updated, "portableInstallLocations", key, JsonSerializer.SerializeToNode(
            new PortableInstallLocationOverride(directory, generation), JsonFiles.Options)!);
        var target = updated.Deserialize<LauncherConfig>(JsonFiles.Options)!;
        _context.Pin(target);
        LauncherPaths.ResolveValidatedInPlace(target, _configPath, readOnly: true);
        target.ManifestUrl = source.ManifestUrl;
        target.ManifestSignatureUrl = source.ManifestSignatureUrl;
        target.ResolvedReleaseVersion = release.Version;
        target.CatalogAuthenticated = true;
        target.AuthenticatedCatalog = source.AuthenticatedCatalog;
        VersionedReleasePaths.Bind(target, release);
        if (target.InstallDir != directory) throw new InvalidDataException("설치 경로가 선택한 폴더와 다릅니다.");
        return (updated, target);
    }

    internal static async Task ResolveAdoptionReleaseAsync(LauncherConfig config, HttpClient http, CancellationToken token)
    {
        await CatalogResolver.ResolveAsync(config, http, log: null, token, forLocationEdit: true);
        if (!config.CatalogAuthenticated || config.SelectedRelease is null || config.Packages.Count != 0)
            throw new InvalidDataException("서명된 파일 배포를 확인할 수 없습니다.");
    }

    [SupportedOSPlatform("linux")]
    internal static void RequireAdoptionIdle(string root, IReadOnlyList<LauncherConfig> sources, bool confirmedStopped,
        bool inspectManualFiles = false)
    {
        LinuxAdoptionPath.RequireNoRunningApp(root, sources.Select(item => item.InstallDir));
        // /proc cannot establish that streaming on a host or in another PID namespace has stopped.
        if (!confirmedStopped)
            throw new IOException("앱 실행 여부 확인 불가 · 호스트에서 스트리밍 서비스나 실행 스크립트가 종료됐는지 확인한 뒤 --confirm-stopped를 붙이세요.");
        foreach (var source in sources)
        {
            SafePath.EnsureNoReparsePoints("/", source.InstallDir);
            // RuntimeStore treats a nonempty legacy directory as unknown. Files alone
            // in the manual target are allowed only for read-only operator guidance.
            if (!inspectManualFiles || !SafePath.IsInside(root, source.InstallDir, StringComparison.Ordinal) ||
                HasAdoptionEvidence(source))
                RuntimeStore.RequireQuiescent(source);
            RequireReinstallIdle(source);
        }
    }

    internal static bool HasAdoptionEvidence(LauncherConfig config)
    {
        foreach (var path in new[] { config.InstalledManifestPath, config.InstallStatePath,
            RuntimeStore.RecordPath(config), config.AppPidPath, config.SimpleLayout?.JournalPath,
            config.SimpleLayout is null ? null : Path.Combine(config.InstallDir, SimpleInstallLayout.Metadata, "identity.json"),
            UpdateTransactionManager.JournalPath(config) })
        {
            if (path is null) continue;
            SafePath.EnsureNoReparsePoints("/", path);
            if (ExistingAttributes(path).HasValue) return true;
        }
        return false;
    }

    [SupportedOSPlatform("linux")]
    private static void RequireEmptyAdoptionFolder(string root)
    {
        var info = LinuxAdoptionPath.Inspect(root);
        if (info.Exists && Directory.EnumerateFileSystemEntries(root).Any())
            throw new IOException("설치 폴더에 파일이 있습니다. 파일을 보존했습니다.");
        if (!info.Writable) throw new UnauthorizedAccessException("설치 폴더에 쓸 권한이 없습니다.");
    }
}
