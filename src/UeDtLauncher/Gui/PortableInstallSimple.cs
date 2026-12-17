using System.Text.Json;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    internal void PreflightSimpleFolder(string root, bool shortLayout = false)
    {
        EnsureUnchanged();
        var config = ReadConfiguration();
        if (_context.Selection is { } selection) VersionedReleasePaths.Bind(config, selection, forLocationEdit: true);
        var destination = FolderFor(root, shortLayout);
        CheckFolderTopology(config, destination, shortLayout);
        if (config.SimpleLayout is { } current && current.IsShort == shortLayout &&
            SafePath.FileSystemComparer.Equals(current.Root, destination)) return;
        ValidateSimpleDestination(SimpleDestination(config, destination,
            shortLayout ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) : null), DiskSpace.AvailableBytes);
    }

    private Destination SimpleDestination(LauncherConfig config, string directory, string? shortBase, LauncherManifest? manifest = null) =>
        new(shortBase ?? directory, directory, config.StateRootDir, config.StagingDir,
            manifest?.Files.Sum(file => file.Size) ?? 0, manifest?.Files.Select(file => file.Path).ToArray() ?? [],
            [.. ConfigurationPaths(config), new("선택한 버전의 설치 폴더", config.InstallDir),
                new("기존 직전 보관 폴더", config.SimpleLayout?.Previous)], config);

    private static void ValidateSimpleDestination(Destination plan, Func<string, long?> available)
    {
        var shortBase = SafePath.FileSystemComparer.Equals(plan.Root, plan.InstallDirectory) ? null : plan.Root;
        SimpleInstallLayout.ValidateSeparation(plan.ExistingConfiguration, plan.InstallDirectory, plan.ProtectedPaths, shortBase);
        SimpleFolderSwap.ValidatePaths(plan.InstallDirectory);
        SimpleFolderSwap.RequireAbsent(SimpleInstallLayout.PreviousPath(plan.InstallDirectory));
        ValidateDestination(plan, available);
    }

    private string FolderFor(string root, bool shortLayout) => shortLayout
        ? PortableInstallLocations.ShortPath(root, _context.ProjectId, _context.Environment, _context.Channel, _context.Platform)
        : Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    internal Task SetSimpleLayoutAsync(string root, bool simple, CancellationToken token) =>
        SetLayoutAsync(root, simple ? "simple" : "versioned", token);

    internal async Task SetLayoutAsync(string root, string layout, CancellationToken token)
    {
        EnsureUnchanged();
        var config = ReadConfiguration();
        if (string.IsNullOrWhiteSpace(config.DistributionServerUrl))
            throw new InvalidOperationException($"단순 폴더는 {LauncherDeviceNames.DistributionServer}에 등록한 portable 런처에서 사용합니다.");
        using var http = SecureHttpClientFactory.Create(config);
        await CatalogResolver.ResolveAsync(config, http, log: null, token, forLocationEdit: true);
        if (!config.CatalogAuthenticated || config.SelectedRelease is not { } selected ||
            _context.Selection is not null && _context.Selection != selected)
            throw new InvalidDataException("선택한 서명 배포를 확인할 수 없습니다.");
        var simpleKey = PortableInstallLocations.TrackSimpleKey(selected.ProjectId, selected.Environment, selected.Channel, selected.Platform);
        var shortKey = PortableInstallLocations.ShortKey(selected.ProjectId, selected.Environment, selected.Channel, selected.Platform);
        var shortLayout = layout == "short";
        var key = shortLayout ? shortKey : simpleKey;
        var current = config.SimpleLayout;
        var destination = FolderFor(root, shortLayout);
        if (layout != "versioned") CheckFolderTopology(config, destination, shortLayout);
        var sameFolder = current is not null && current.IsShort == shortLayout &&
            SafePath.FileSystemComparer.Equals(current.Root, destination);
        if (layout != "versioned" && sameFolder &&
            (!shortLayout || PortableInstallLocations.Find(config, shortKey, selected.Platform) is not null)) return;

        Destination? proposal = null;
        var versioned = layout == "versioned";
        var updated = (System.Text.Json.Nodes.JsonObject)_document.DeepClone();
        var replaced = new List<string>();
        if (current is { IsTrackScoped: false } legacy)
        {
            var legacyKey = legacy.LocationKey(selected);
            try { PortableInstallTopology.CheckBound(config, legacy); }
            catch (InstallPathConflictException)
            {
                // Releasing this unusable legacy alias does not change any files in the shared folder.
                replaced.Add(legacyKey);
            }
        }
        if (versioned)
        {
            if (config.PortableInstallLayouts?.Count >= PortableInstallLocations.MaximumLocations &&
                VersionedReleasePaths.TrackRoot(config, selected) is null)
                throw new IOException("저장할 수 있는 설치 구조 수를 넘었습니다.");
            var target = ResolveDestination(root, selected);
            if (PortableInstallLocations.Find(config, selected.ReleaseId, selected.Platform) is { } relocated &&
                !SafePath.FileSystemComparer.Equals(target.Directory, relocated.InstallDirectory))
                throw new InvalidOperationException("이 배포의 설치 위치를 바꾸려면 새 위치에 다시 설치해 주세요.");
            ProtectedInstallPath[] paths =
                [.. VersionedPaths(config), new("기존 설치 폴더", current?.Root), new("기존 직전 보관 폴더", current?.Previous)];
            ProtectedInstallPath.Check(target.Directory, previous: false, paths);
            PortableInstallTopology.Check(config, target.Directory, InstallRootKind.Versioned, target.Root, selected, selected.ReleaseId);
            EnsureDestinationHasNoLinks(target.Directory);
            var previousRoot = VersionedReleasePaths.TrackRoot(config, selected) ?? config.VersionedInstallRoot!;
            if (!SafePath.FileSystemComparer.Equals(target.Root, previousRoot))
            {
                if (Directory.Exists(target.Directory) && Directory.EnumerateFileSystemEntries(target.Directory).Any())
                    throw new IOException("선택한 설치 경로에 기존 파일이 있습니다. 다른 폴더를 선택해 주세요.");
                var manifest = await ManifestDownloader.DownloadAsync(config, http, cancellationToken: token);
                var targetConfig = config.CopyForSimpleWork();
                targetConfig.PortableInstallLayouts = new Dictionary<string, string>(SafePath.FileSystemComparer) { [shortKey] = target.Root };
                var state = VersionedReleasePaths.StateDirectory(targetConfig, selected);
                proposal = new(target.Root, target.Directory, config.StateRootDir, Path.Combine(state, "staging"),
                    manifest.Manifest.Files.Sum(file => file.Size), manifest.Manifest.Files.Select(file => file.Path).ToArray(), paths, config);
                ValidateDestination(proposal, DiskSpace.AvailableBytes);
            }
            UpdateMap(updated, "portableInstallLayouts", shortKey, System.Text.Json.Nodes.JsonValue.Create(target.Root)!);
            replaced.Add(simpleKey);
            replaced.Add(shortKey);
        }
        else
        {
            replaced.Add(shortLayout ? simpleKey : shortKey);
            var location = new PortableInstallLocationOverride(destination,
                sameFolder ? current!.Generation : Guid.NewGuid().ToString("N"));
            var proposalConfig = config.CopyForSimpleWork();
            PortableInstallLocations.Set(proposalConfig, key, location, [.. replaced]);
            if (!sameFolder)
            {
                var manifest = await ManifestDownloader.DownloadAsync(config, http, cancellationToken: token);
                if (!manifest.SignatureVerified || config.Packages.Count != 0)
                    throw new InvalidDataException("단순 폴더에는 서명된 파일 배포가 필요합니다.");
                SimpleInstallLayout.RejectMetadataPaths(manifest.Manifest);
                proposal = SimpleDestination(config, destination,
                    shortLayout ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) : null, manifest.Manifest);
                var state = SafePath.ResolveInsideChecked(config.StateRootDir, $"{key}/loc/{location.Generation}");
                proposal = proposal.WithDetachedStage(new SimpleInstallLayout(destination, location.Generation, state)
                    { IsShort = shortLayout, IsTrackScoped = true });
                ValidateSimpleDestination(proposal, DiskSpace.AvailableBytes);
            }
            foreach (var obsolete in replaced) RemoveMapEntry(updated, "portableInstallLocations", obsolete);
            UpdateMap(updated, "portableInstallLocations", key, JsonSerializer.SerializeToNode(location, JsonFiles.Options)!);
            RemoveMapEntry(updated, "portableInstallLayouts", shortKey);
        }
        if (versioned)
            foreach (var obsolete in replaced) RemoveMapEntry(updated, "portableInstallLocations", obsolete);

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
                ValidateProposal(proposal);
                ProbeInstallDirectory(proposal.Root, proposal.InstallDirectory);
            }
            SaveConfiguration(updated, () =>
            {
                token.ThrowIfCancellationRequested();
                installed.Validate(config);
                if (!versioned) CheckFolderTopology(config, destination, shortLayout);
                else
                {
                    var target = ResolveDestination(root, selected);
                    PortableInstallTopology.Check(config, target.Directory, InstallRootKind.Versioned, target.Root, selected, selected.ReleaseId);
                }
                if (proposal is not null)
                {
                    ValidateProposal(proposal);
                }
            });
        });

        void ValidateProposal(Destination plan)
        {
            if (versioned) ValidateDestination(plan, DiskSpace.AvailableBytes);
            else ValidateSimpleDestination(plan, DiskSpace.AvailableBytes);
        }
    }

    private void CheckFolderTopology(LauncherConfig config, string destination, bool shortLayout)
    {
        var release = config.SelectedRelease ?? _context.Selection ??
            new ReleaseSelection(_context.ProjectId, _context.Environment, _context.Channel, _context.Platform, "preflight");
        var kind = shortLayout ? InstallRootKind.Short : InstallRootKind.Simple;
        var key = shortLayout ? PortableInstallLocations.ShortKey(release.ProjectId, release.Environment, release.Channel, release.Platform)
            : PortableInstallLocations.TrackSimpleKey(release.ProjectId, release.Environment, release.Channel, release.Platform);
        var current = config.SimpleLayout ?? SimpleInstallLayout.Find(config, _context.ProjectId,
            _context.Platform, _context.Environment, _context.Channel);
        if (!shortLayout && current is { IsTrackScoped: false } legacy &&
            SafePath.FileSystemComparer.Equals(legacy.Root, destination))
            key = legacy.LocationKey(release);
        var basePath = shortLayout ? PortableInstallLocations.ShortRoot(destination, release.Environment, release.Channel) : null;
        PortableInstallTopology.Check(config, destination, kind, basePath, release, key,
            SimpleInstallLayout.PreviousPath(destination), SingleInstanceLock.LockPathFor(destination));
    }

    private static void RemoveMapEntry(System.Text.Json.Nodes.JsonObject document, string map, string key)
    {
        if (document[PropertyName(document, map)] is System.Text.Json.Nodes.JsonObject values)
            values.Remove(PropertyName(values, key, SafePath.FileSystemComparer));
    }
}
