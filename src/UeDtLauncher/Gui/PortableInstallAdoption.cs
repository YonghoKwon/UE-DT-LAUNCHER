using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    internal static readonly AsyncLocal<Action?> AfterAdoptionPublication = new();

    [SupportedOSPlatform("linux")]
    internal async Task<(string Path, string Version, IReadOnlyList<string> Changes)> AdoptAsync(
        string root, string layout, FileLogger log, CancellationToken token)
    {
        EnsureUnchanged();
        var source = ReadConfiguration();
        using var lane = RuntimeServiceState.Lock(source);
        var receiptPath = AdoptionReceiptPath(source, _physicalConfigPath);
        var pending = ReadAdoptionReceipt(receiptPath);
        var originalDigest = OriginalConfigurationDigest;
        var alreadyPublished = pending is not null && pending.PublishedConfig == originalDigest;
        if (pending is not null)
        {
            if (pending.Root != root || pending.Layout != layout || !alreadyPublished && pending.SourceConfig != originalDigest)
                throw new IOException("전환 미완료 · 먼저 같은 경로와 레이아웃의 adopt 명령으로 다시 시도하세요.");
            source.VersionPolicy = "exact";
            source.RequestedVersion = pending.Release.Version;
        }
        using var http = SecureHttpClientFactory.Create(source);
        await CatalogResolver.ResolveAsync(source, http, log: null, token, forLocationEdit: true);
        if (!source.CatalogAuthenticated || source.SelectedRelease is not { } release || source.Packages.Count != 0)
            throw new InvalidDataException("선택한 서명 파일 배포를 확인할 수 없습니다.");
        var manifest = await ManifestDownloader.DownloadAsync(source, http, cancellationToken: token);
        if (!manifest.SignatureVerified) throw new InvalidDataException("배포 서명을 확인할 수 없습니다.");
        if (pending is not null && (pending.Release != release || pending.Manifest != ResumeCache.Digest(manifest.Json)))
            throw new IOException("전환 미완료 설치의 서명 배포가 바뀌었습니다. 파일을 보존했습니다.");
        if (alreadyPublished)
        {
            using var finished = new AdoptionStage(root, source, log, pending);
            finished.Record(receiptPath, _physicalConfigPath, layout, pending!.Generation, pending.SourceConfig, originalDigest, manifest);
            var observed = finished.VerifyPublished(token, allowRepairHandoff: true);
            finished.Complete = true;
            return (source.InstallDir, release.Version, observed);
        }

        var updated = (JsonObject)_document.DeepClone();
        var shortKey = PortableInstallLocations.ShortKey(release.ProjectId, release.Environment, release.Channel, release.Platform);
        var simpleKey = PortableInstallLocations.TrackSimpleKey(release.ProjectId, release.Environment, release.Channel, release.Platform);
        var versioned = layout == "versioned";
        var targetPath = versioned ? ResolveDestination(root, release).Directory : root;
        var generation = pending?.Generation ?? Guid.NewGuid().ToString("N");
        var requiresServiceTransfer = RuntimeServiceState.Read(source);
        if (requiresServiceTransfer is not null)
        {
            if (!versioned || requiresServiceTransfer.Release is not { } serviceRelease)
                throw new InvalidOperationException("무인 서비스 배포는 versioned 위치에서 관리해 주세요.");
            if (serviceRelease != release)
                throw new InvalidOperationException("서비스가 사용하는 버전을 설정에서 정확히 선택한 뒤 다시 진행해 주세요.");
        }

        var sources = AdoptionSources(source, release).ToArray();
        var paths = VersionedPaths(source).Concat(sources.Where(item =>
                item.InstallDir != targetPath || File.Exists(item.InstallStatePath))
            .SelectMany(item => new ProtectedInstallPath[]
            {
                new("기존 설치 폴더", item.InstallDir), new("기존 직전 보관 폴더", item.SimpleLayout?.Previous)
            })).ToArray();
        ProtectedInstallPath.Check(root, previous: false, paths);
        if (versioned)
            PortableInstallTopology.Check(source, root, InstallRootKind.Versioned, root, release, release.ReleaseId);
        else
        {
            SimpleInstallLayout.ValidateSeparation(source, root, paths);
            CheckFolderTopology(source, root, shortLayout: false);
            SimpleInstallLayout.RejectMetadataPaths(manifest.Manifest);
        }

        RemoveMapEntry(updated, "portableInstallLocations", shortKey);
        RemoveMapEntry(updated, "portableInstallLocations", simpleKey);
        if (versioned)
        {
            // Bind the adopted release to a fresh state generation; future releases use the track root.
            UpdateMap(updated, "portableInstallLocations", release.ReleaseId, JsonSerializer.SerializeToNode(
                new PortableInstallLocationOverride(targetPath, generation), JsonFiles.Options)!);
            UpdateMap(updated, "portableInstallLayouts", shortKey, JsonValue.Create(root)!);
        }
        else
        {
            RemoveMapEntry(updated, "portableInstallLayouts", shortKey);
            UpdateMap(updated, "portableInstallLocations", simpleKey, JsonSerializer.SerializeToNode(
                new PortableInstallLocationOverride(root, generation), JsonFiles.Options)!);
        }

        var target = updated.Deserialize<LauncherConfig>(JsonFiles.Options)!;
        target.ProjectId = release.ProjectId;
        _context.Pin(target);
        target.ClientProfile = source.ClientProfile;
        LauncherPaths.ResolveValidatedInPlace(target, _configPath, readOnly: true);
        target.ManifestUrl = source.ManifestUrl;
        target.ManifestSignatureUrl = source.ManifestSignatureUrl;
        target.ResolvedReleaseVersion = release.Version;
        target.CatalogAuthenticated = true;
        target.AuthenticatedCatalog = source.AuthenticatedCatalog;
        VersionedReleasePaths.Bind(target, release);
        if (target.InstallDir != targetPath) throw new InvalidDataException("설치 경로가 선택한 폴더와 다릅니다.");
        target.ExpectedResumeManifestSha256 = ResumeCache.Digest(manifest.Json);
        target.Performance.ReusePreviousInstallations = false;
        target.SimpleSourceMatch = SimpleInstallSourceMatch.ExactIfInstalled;
        target.LaunchAfterUpdate = false;

        var previousService = RuntimeServiceState.RequireRelocationSource(source, release.Version);
        var leases = new List<(LauncherConfig Config, InstallationMutationLease Lease)>();
        try
        {
            foreach (var item in sources)
            {
                if (pending is not null && item.InstallDir == target.InstallDir) continue;
                RequireReinstallIdle(item);
                RuntimeStore.RequireQuiescent(item);
                if (LauncherPaths.UpdateLockPath(item) != LauncherPaths.UpdateLockPath(target))
                    leases.Add((item, InstallationMutationLease.AcquireMaintenance(item)));
            }

            RecheckEmpty();
            using var stage = new AdoptionStage(root, target, log, pending);
            if (pending is null) await stage.PrepareAsync(manifest, token);
            var authority = ReadConfiguration();
            if (pending is not null)
            {
                authority.VersionPolicy = "exact";
                authority.RequestedVersion = release.Version;
            }
            await CatalogResolver.ResolveAsync(authority, http, log: null, token, forLocationEdit: true);
            var confirmed = await ManifestDownloader.DownloadAsync(authority, http, cancellationToken: token);
            if (!authority.CatalogAuthenticated || authority.SelectedRelease != release ||
                !confirmed.SignatureVerified || ResumeCache.Digest(confirmed.Json) != target.ExpectedResumeManifestSha256)
                throw new InvalidDataException("전환 전에 배포 권한이나 서명 배포가 바뀌었습니다.");
            if (previousService is not null) stage.PrepareServiceState(previousService, generation, updated);
            var replacementDigest = PublishedConfigurationDigest(updated);
            if (pending is not null && pending.PublishedConfig != replacementDigest)
                throw new IOException("전환 미완료 설정이 준비할 당시와 다릅니다. 파일을 보존했습니다.");
            IReadOnlyList<string> changes = [];
            WithConfigurationSaveLock(() => SaveConfiguration(updated, () =>
            {
                token.ThrowIfCancellationRequested();
                foreach (var (item, lease) in leases) lease.Validate(item);
                CheckEmpty(stage);
            }, () =>
            {
                stage.Record(receiptPath, _physicalConfigPath, layout, generation, originalDigest, replacementDigest, manifest);
                changes = stage.Publish(token);
                AfterAdoptionPublication.Value?.Invoke();
                token.ThrowIfCancellationRequested();
            }));
            stage.Complete = true;
            log.Log(changes.Count == 0 ? LauncherLogLevel.Information : LauncherLogLevel.Warning, "Adopt",
                changes.Count == 0 ? "서명된 설치를 확인하고 설정을 전환했습니다." :
                    "변경된 설치 파일을 보존하고 복구할 위치로 설정을 전환했습니다.", version: release.Version);
            return (target.InstallDir, release.Version, changes);
        }
        finally
        {
            for (var i = leases.Count - 1; i >= 0; i--) leases[i].Lease.Dispose();
        }

        void RecheckEmpty()
        {
            EnsureUnchanged();
            CheckEmpty();
        }

        void CheckEmpty(AdoptionStage? stage = null)
        {
            LinuxAdoptionPath.RequireSafeTarget(root);
            var info = LinuxAdoptionPath.Inspect(root);
            if (DiskSpace.DriveFor(info.Anchor)?.DriveType != DriveType.Fixed)
                throw new IOException("로컬 고정 드라이브의 폴더를 선택해 주세요.");
            if (!info.Writable)
                throw new UnauthorizedAccessException("설치 폴더에 쓸 권한이 없습니다.");
            if (pending is null && (stage?.DestinationHasFiles() ??
                (Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())))
                throw new IOException("설치 폴더에 기존 파일이 있습니다. 앱을 멈추고 폴더를 비운 뒤 다시 실행하세요.");
            if (target.SimpleLayout is { } folder)
            {
                SimpleFolderSwap.ValidatePaths(root);
                SimpleFolderSwap.RequireAbsent(folder.Previous);
            }
            if (LinuxAdoptionPath.HasRunningApp(root, sources.Select(item => item.InstallDir)))
                throw new IOException("앱이 실행 중입니다. 앱(스트리밍)을 멈춘 뒤 다시 실행하세요.");
        }
    }

    internal void CheckAdoptionPreview(LauncherConfig source, string root, string layout, ReleaseSelection selection)
    {
        var paths = ConfigurationPaths(source).Concat(new ProtectedInstallPath[]
        {
            new("실행 파일", Environment.ProcessPath), new("런처 업데이트 폴더", source.SelfUpdate?.InstallDir),
            new("사용자 데이터 폴더", source.RuntimeData?.RootDirectory), new("CA 인증서", source.Security.CustomCaCertificatePath)
        }).Concat(source.Security.TrustedSigningKeys.Select(key => new ProtectedInstallPath("배포 서명 공개 키", key.PublicKeyPath)));
        ProtectedInstallPath.Check(root, previous: false, paths);
        if (layout == "simple" && root != source.SimpleLayout?.Root)
            SimpleInstallLayout.ValidateSeparation(source, root, paths);
        if (layout == "versioned")
            PortableInstallTopology.Check(source, root, InstallRootKind.Versioned, root, selection, selection.ReleaseId);
        else CheckFolderTopology(source, root, shortLayout: false);
    }

    internal static IEnumerable<LauncherConfig> AdoptionSources(LauncherConfig bound, ReleaseSelection release)
    {
        yield return bound;
        if (bound.SimpleLayout is not null) yield break;
        var versioned = VersionedReleasePaths.TrackRoot(bound, release) ?? bound.VersionedInstallRoot!;
        var track = SafePath.ResolveInside(versioned, $"{release.ProjectId}/{release.Environment}/{release.Channel}");
        SafePath.EnsureNoReparsePoints("/", track);
        var versions = Directory.Exists(track) ? Directory.EnumerateDirectories(track).Select(Path.GetFileName) : [];
        var saved = bound.PortableInstallLocations?.Keys.Select(key => key.Split('/'))
            .Where(parts => parts.Length == 5 && parts[0] == release.ProjectId && parts[1] == release.Environment &&
                parts[2] == release.Channel && parts[4] == release.Platform).Select(parts => parts[3]) ?? [];
        foreach (var version in versions.Concat(saved).Distinct(StringComparer.Ordinal))
        {
            if (version is null || version == release.Version) continue;
            var other = release with { Version = version };
            other.Validate();
            var copy = bound.CopyForSimpleWork();
            VersionedReleasePaths.Bind(copy, other, forLocationEdit: true);
            if (Directory.Exists(copy.InstallDir) || File.Exists(copy.InstallStatePath) || File.Exists(copy.InstalledManifestPath))
                yield return copy;
        }
    }
}
