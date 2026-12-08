using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    [SupportedOSPlatform("linux")]
    internal async Task<(string Path, string Version)> AdoptAsync(string root, string layout, FileLogger log, CancellationToken token)
    {
        EnsureUnchanged();
        var source = ReadConfiguration();
        using var lane = RuntimeServiceState.Lock(source);
        using var http = SecureHttpClientFactory.Create(source);
        await CatalogResolver.ResolveAsync(source, http, log: null, token, forLocationEdit: true);
        if (!source.CatalogAuthenticated || source.SelectedRelease is not { } release || source.Packages.Count != 0)
            throw new InvalidDataException("선택한 서명 파일 배포를 확인할 수 없습니다.");
        var manifest = await ManifestDownloader.DownloadAsync(source, http, cancellationToken: token);
        if (!manifest.SignatureVerified) throw new InvalidDataException("배포 서명을 확인할 수 없습니다.");

        var updated = (JsonObject)_document.DeepClone();
        var shortKey = PortableInstallLocations.ShortKey(release.ProjectId, release.Environment, release.Channel, release.Platform);
        var simpleKey = PortableInstallLocations.TrackSimpleKey(release.ProjectId, release.Environment, release.Channel, release.Platform);
        var versioned = layout == "versioned";
        var targetPath = versioned ? ResolveDestination(root, release).Directory : root;
        var generation = PortableInstallLocations.PathIdentity(JsonSerializer.Serialize(new[]
            { _physicalConfigPath, source.DistributionServerUrl, root, shortKey, layout }));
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
            // An existing per-release override takes precedence over the new track root.
            RemoveMapEntry(updated, "portableInstallLocations", release.ReleaseId);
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

        var parent = LinuxAdoptionPath.Inspect(root).Anchor;
        var destination = new Destination(parent, targetPath, target.StateRootDir, target.StagingDir,
            manifest.Manifest.Files.Sum(file => file.Size), manifest.Manifest.Files.Select(file => file.Path).ToArray(), paths, source);
        if (target.SimpleLayout is { } simple) destination = destination.WithDetachedStage(simple);
        var previousService = RuntimeServiceState.RequireRelocationSource(source, release.Version);
        var leases = new List<(LauncherConfig Config, InstallationMutationLease Lease)>();
        try
        {
            foreach (var item in sources)
            {
                RequireReinstallIdle(item);
                RuntimeStore.RequireQuiescent(item);
                if (LauncherPaths.UpdateLockPath(item) != LauncherPaths.UpdateLockPath(target))
                    leases.Add((item, InstallationMutationLease.AcquireMaintenance(item)));
            }

            var resume = await AdoptionHasVerifiedStateAsync(target, target.ExpectedResumeManifestSha256, token);
            EnsureUnchanged();
            CheckDestination(resume);
            ValidateDestination(destination, DiskSpace.AvailableBytes, resuming: resume);
            if (!resume)
            {
                using var engine = new LauncherEngine(target, fileLogger: log, echoToConsole: false);
                if (target.SimpleLayout is { } folder)
                {
                    SimpleFolderSwap.RequireAbsent(folder.Previous);
                    await engine.RunSimpleUnderServiceLockAsync(folder, token, RecheckEmpty);
                }
                else
                {
                    using var prepared = await engine.PrepareAsync(token);
                    RecheckEmpty();
                    await engine.CommitPreparedAsync(prepared, token);
                }
            }

            using var targetLease = InstallationMutationLease.AcquireMaintenance(target);
            var issues = await PortableInstallAudit.VerifyAsync(target, manifest, token);
            if (issues.Count > 0) throw new InvalidDataException("새 설치가 서명 배포와 일치하지 않습니다.");
            var authority = ReadConfiguration();
            await CatalogResolver.ResolveAsync(authority, http, log: null, token, forLocationEdit: true);
            var confirmed = await ManifestDownloader.DownloadAsync(authority, http, cancellationToken: token);
            if (!authority.CatalogAuthenticated || authority.SelectedRelease != release ||
                !confirmed.SignatureVerified || ResumeCache.Digest(confirmed.Json) != target.ExpectedResumeManifestSha256)
                throw new InvalidDataException("전환 전에 배포 권한이나 서명 배포가 바뀌었습니다.");
            if (previousService is not null)
            {
                var key = RuntimeServiceState.StageRelocation(target, previousService, generation);
                UpdateMap(updated, "portableServiceStateGenerations", key, JsonValue.Create(generation)!);
            }
            WithConfigurationSaveLock(() => SaveConfiguration(updated, () =>
            {
                token.ThrowIfCancellationRequested();
                foreach (var (item, lease) in leases) lease.Validate(item);
                targetLease.Validate(target);
                CheckDestination(allowInstalled: true);
                if (PortableInstallAudit.VerifyAsync(target, manifest, token).GetAwaiter().GetResult().Count != 0)
                    throw new InvalidDataException("전환 전에 설치 파일이 바뀌었습니다.");
            }));
            log.Log(LauncherLogLevel.Information, "Adopt", "서명된 설치를 확인하고 설정을 전환했습니다.", version: release.Version);
            return (target.InstallDir, release.Version);
        }
        finally
        {
            for (var i = leases.Count - 1; i >= 0; i--) leases[i].Lease.Dispose();
        }

        void RecheckEmpty()
        {
            EnsureUnchanged();
            CheckDestination(allowInstalled: false);
        }

        void CheckDestination(bool allowInstalled)
        {
            if (!LinuxAdoptionPath.Inspect(root).Writable)
                throw new UnauthorizedAccessException("설치 폴더에 쓸 권한이 없습니다.");
            if (!allowInstalled && Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any())
                throw new IOException("설치 폴더에 기존 파일이 있습니다. 앱을 멈추고 폴더를 비운 뒤 다시 실행하세요.");
            if (allowInstalled && versioned)
                for (var child = targetPath; child != root; child = Path.GetDirectoryName(child)!)
                {
                    var directory = Path.GetDirectoryName(child)!;
                    if (Directory.EnumerateFileSystemEntries(directory).Any(path => path != child))
                        throw new IOException("버전별 폴더에 설치와 별도인 파일이 있습니다.");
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

    private static async Task<bool> AdoptionHasVerifiedStateAsync(LauncherConfig target, string digest, CancellationToken token)
    {
        if (!File.Exists(target.InstallStatePath)) return false;
        SafePath.EnsureNoReparsePoints("/", target.InstallStatePath);
        var state = await JsonFiles.ReadAsync<InstallState>(target.InstallStatePath, token);
        return state.Version == target.SelectedRelease?.Version && state.ManifestSha256 == digest &&
            RuntimeStore.Read(target) is { State: RuntimeState.Quiescent, Origin: "new-install" } &&
            (target.SimpleLayout is not { } simple || simple.ReadInstallation(simple.Root)?.Release == target.SelectedRelease) &&
            !File.Exists(UpdateTransactionManager.JournalPath(target));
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
