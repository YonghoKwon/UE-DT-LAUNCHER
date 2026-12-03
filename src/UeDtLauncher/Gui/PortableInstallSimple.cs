using System.Text.Json;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    internal void PreflightSimpleFolder(string root)
    {
        EnsureUnchanged();
        var config = ReadConfiguration();
        if (_context.Selection is { } selection) VersionedReleasePaths.Bind(config, selection);
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (config.SimpleLayout is { } current && SafePath.FileSystemComparer.Equals(current.Root, destination)) return;
        ValidateSimpleDestination(SimpleDestination(config, destination), DiskSpace.AvailableBytes);
    }

    private Destination SimpleDestination(LauncherConfig config, string directory, LauncherManifest? manifest = null) =>
        new(directory, directory, config.StateRootDir, config.StagingDir,
            manifest?.Files.Sum(file => file.Size) ?? 0, manifest?.Files.Select(file => file.Path).ToArray() ?? [],
            [.. ConfigurationPaths(config), new("선택한 버전의 설치 폴더", config.InstallDir),
                new("기존 직전 보관 폴더", config.SimpleLayout?.Previous),
                new("버전별 설치 루트", config.VersionedInstallRoot)], config);

    private static void ValidateSimpleDestination(Destination plan, Func<string, long?> available)
    {
        SimpleInstallLayout.ValidateSeparation(plan.ExistingConfiguration, plan.Root, plan.ProtectedPaths);
        SimpleFolderSwap.ValidatePaths(plan.Root);
        SimpleFolderSwap.RequireAbsent(SimpleInstallLayout.PreviousPath(plan.Root));
        ValidateDestination(plan, available);
    }

    internal async Task SetSimpleLayoutAsync(string root, bool simple, CancellationToken token)
    {
        EnsureUnchanged();
        var config = ReadConfiguration();
        if (string.IsNullOrWhiteSpace(config.DistributionServerUrl))
            throw new InvalidOperationException("단순 폴더는 배포 서버에 등록한 Windows·Linux portable 런처에서 사용합니다.");
        using var http = SecureHttpClientFactory.Create(config);
        await CatalogResolver.ResolveAsync(config, http, cancellationToken: token);
        if (!config.CatalogAuthenticated || config.SelectedRelease is not { } selected ||
            _context.Selection is not null && _context.Selection != selected)
            throw new InvalidDataException("선택한 서명 배포를 확인할 수 없습니다.");
        var key = PortableInstallLocations.SimpleKey(selected.ProjectId, selected.Platform);
        var current = config.SimpleLayout;
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (simple && current is not null && SafePath.FileSystemComparer.Equals(current.Root, destination)) return;
        if (!simple && !SafePath.FileSystemComparer.Equals(destination, Path.TrimEndingDirectorySeparator(_oldRoot)))
            throw new InvalidOperationException($"버전별 설치로 돌아갈 때는 기존 기본 폴더를 선택해 주세요. {_oldRoot}");

        Destination? proposal = null;
        var updated = (System.Text.Json.Nodes.JsonObject)_document.DeepClone();
        if (simple)
        {
            var manifest = await ManifestDownloader.DownloadAsync(config, http, cancellationToken: token);
            if (!manifest.SignatureVerified || config.Packages.Count != 0)
                throw new InvalidDataException("단순 폴더에는 서명된 파일 배포가 필요합니다.");
            SimpleInstallLayout.RejectMetadataPaths(manifest.Manifest);
            proposal = SimpleDestination(config, destination, manifest.Manifest);
            var location = new PortableInstallLocationOverride(destination, Guid.NewGuid().ToString("N"));
            PortableInstallLocations.Set(config, key, location);
            proposal = proposal.WithDetachedStage(SimpleInstallLayout.Find(config, selected.ProjectId, selected.Platform)!);
            ValidateSimpleDestination(proposal, DiskSpace.AvailableBytes);
            UpdateMap(updated, "portableInstallLocations", key, JsonSerializer.SerializeToNode(location, JsonFiles.Options)!);
        }
        else if (updated[PropertyName(updated, "portableInstallLocations")] is System.Text.Json.Nodes.JsonObject locations)
            locations.Remove(PropertyName(locations, key, SafePath.FileSystemComparer));

        WithConfigurationSaveLock(() =>
        {
            using var lane = RuntimeServiceState.Lock(config);
            using var installed = InstallationMutationLease.AcquireMaintenance(config);
            EnsureUnchanged();
            if (File.Exists(UpdateTransactionManager.JournalPath(config)) ||
                RuntimeServiceState.RequireRelocationSource(config, selected.Version) is not null)
                throw new InvalidOperationException("설치 복구 또는 무인 서비스 작업을 정리한 뒤 위치를 변경해 주세요.");
            if (proposal is not null)
            {
                ValidateSimpleDestination(proposal, DiskSpace.AvailableBytes);
                ProbeInstallDirectory(destination, destination);
            }
            SaveConfiguration(updated, () =>
            {
                token.ThrowIfCancellationRequested();
                installed.Validate(config);
                if (proposal is not null)
                {
                    ValidateSimpleDestination(proposal, DiskSpace.AvailableBytes);
                }
            });
        });
    }
}
