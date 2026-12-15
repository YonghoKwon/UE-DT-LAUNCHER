using System.Text.Json;
using System.Text.Json.Nodes;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    internal const string LongInstallMessage = "설치 폴더 이름이 길어 이 위치에는 설치할 수 없습니다";

    internal sealed record ShortInstall(Destination Destination, string Key, PortableInstallLocationOverride Location,
        LauncherConfig Target, ManifestDocument Manifest)
    {
        internal IReadOnlyList<DestinationSpace> Space { get; init; } = [];
    }

    internal static IEnumerable<string> ShortInstallRoots(string? defaultRoot, IEnumerable<string> fixedDriveRoots)
    {
        if (defaultRoot is not null) yield return defaultRoot;
        foreach (var drive in fixedDriveRoots.OrderBy(root => root.StartsWith("D:", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                     .ThenBy(root => root, StringComparer.OrdinalIgnoreCase))
            yield return Path.Combine(drive, "DT");
    }

    internal IEnumerable<string> ShortInstallRoots(LauncherConfig source) => ShortInstallRoots(source.PortableShortInstallRoot,
        DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady).Select(drive => drive.RootDirectory.FullName))
        .Distinct(SafePath.FileSystemComparer);

    internal ShortInstall PrepareShortInstall(LauncherConfig source, ManifestDocument manifest, string root)
    {
        EnsureUnchanged();
        RequireNewInstall(source, manifest);
        var (choice, directory) = ResolveDestination(root, source.SelectedRelease);
        var defaultRoot = SafePath.FileSystemComparer.Equals(choice, source.PortableShortInstallRoot);
        var key = source.SelectedRelease?.ReleaseId ?? PortableInstallLocations.LegacyKey(_context.ProjectId, _context.Platform);
        if (PortableInstallLocations.Find(source, key, _context.Platform) is not null)
            throw new InvalidOperationException("이미 저장된 설치 위치가 있습니다. 설치 위치 설정을 확인해 주세요.");
        var location = new PortableInstallLocationOverride(directory, Guid.NewGuid().ToString("N")) { NewInstallOnly = true };
        var target = ReadConfiguration();
        target.AuthenticatedCatalog = source.AuthenticatedCatalog;
        PortableInstallLocations.Set(target, key, location);
        if (source.SelectedRelease is { } release)
            VersionedReleasePaths.Bind(target, release);
        else
            LauncherPaths.ResolveInPlace(target, _configPath);

        var plan = new Destination(choice, directory, target.StateRootDir, target.StagingDir,
            checked(manifest.Manifest.Files.Sum(file => file.Size) + source.Packages.Sum(package => Math.Max(0, package.Size))),
            manifest.Manifest.Files.Select(file => file.Path).ToArray(),
            [.. ReinstallPaths(source, null), new("런처 업데이트 폴더", target.SelfUpdate?.InstallDir),
                new("런처 등록 폴더", defaultRoot ? null : Path.GetDirectoryName(_physicalConfigPath))],
            source);
        var proposal = new ShortInstall(plan, key, location, target, manifest);
        return proposal with { Space = ValidateShortInstall(proposal, probe: true) };
    }

    internal ShortInstall? TryPrepareRememberedShortInstall(LauncherConfig source, ManifestDocument manifest)
    {
        try
        {
            var root = RememberedShortInstallRoot(source);
            return root is null ? null : PrepareShortInstall(source, manifest, root);
        }
        catch (Exception error) when (IsShortInstallError(error))
        { return null; }
    }

    private static string? RememberedShortInstallRoot(LauncherConfig source)
    {
        if (source.SelectedRelease is not { } release || source.PortableInstallLocations is not { } locations)
            return null;
        var prefix = $"{release.ProjectId}/{release.Environment}/{release.Channel}/";
        foreach (var key in locations.Keys.Reverse())
        {
            if (!key.StartsWith(prefix, SafePath.FileSystemComparison) ||
                !key.EndsWith("/" + release.Platform, SafePath.FileSystemComparison) ||
                SafePath.FileSystemComparer.Equals(key, release.ReleaseId)) continue;
            if (PortableInstallLocations.Find(source, key, release.Platform) is { NewInstallOnly: true } previous &&
                PortableInstallLocations.VersionedRoot(key, previous.InstallDirectory) is { } root)
                return root;
        }
        return null;
    }

    internal async Task ConfirmShortInstallAsync(ShortInstall proposal, CancellationToken token)
    {
        // Re-read authorization with the user's selection policy before touching configuration.
        var source = ReadConfiguration(confirmRecommendation: true);
        using var http = SecureHttpClientFactory.Create(source);
        await CatalogResolver.ResolveAsync(source, http, cancellationToken: token);
        if (source.SelectedRelease != proposal.Destination.ExistingConfiguration.SelectedRelease)
            throw new InvalidOperationException("권장 배포가 바뀌었습니다. 새로고침 후 다시 설치해 주세요.");
        var manifest = await ManifestDownloader.DownloadAsync(source, http, cancellationToken: token);
        if (!manifest.SignatureVerified || ResumeCache.Digest(manifest.Json) != ResumeCache.Digest(proposal.Manifest.Json))
            throw new InvalidOperationException("배포 파일이 바뀌었습니다. 새로고침 후 다시 설치해 주세요.");

        WithConfigurationSaveLock(() =>
        {
            token.ThrowIfCancellationRequested();
            EnsureUnchanged();
            RequireNewInstall(source, manifest);
            using var lease = InstallationMutationLease.AcquireMaintenance(source);
            ValidateShortInstall(proposal, probe: true);
            var updated = (JsonObject)_document.DeepClone();
            UpdateMap(updated, "portableInstallLocations", proposal.Key, JsonSerializer.SerializeToNode(proposal.Location, JsonFiles.Options)!);
            SaveConfiguration(updated, () =>
            {
                token.ThrowIfCancellationRequested();
                lease.Validate(source);
                RequireNewInstall(source, manifest);
                ValidateShortInstall(proposal, probe: false);
            });
        });
    }

    private static void RequireNewInstall(LauncherConfig source, ManifestDocument manifest)
    {
        if (!manifest.SignatureVerified)
            throw new InvalidOperationException("서명된 배포의 설치 위치만 제안할 수 있습니다.");
        if (source.SimpleLayout is { } simple)
        {
            if (!File.Exists(simple.JournalPath) && simple.ReadInstallation(simple.Root)?.Release != source.SelectedRelease &&
                simple.ReadInstallation(simple.Previous)?.Release != source.SelectedRelease &&
                source.SelectedRelease is { } selection && IsEmptyOrAbsent(VersionedReleasePaths.InstallDirectory(source, selection)) &&
                !File.Exists(Path.Combine(VersionedReleasePaths.StateDirectory(source, selection), "install-state.json")))
                return;
        }
        else if (!File.Exists(source.InstallStatePath) && !File.Exists(source.InstalledManifestPath) &&
                 !File.Exists(UpdateTransactionManager.JournalPath(source)) &&
                 IsEmptyOrAbsent(source.InstallDir))
            return;

        throw new InvalidOperationException("기존 설치 또는 복구 기록이 있습니다. 현재 위치를 유지합니다.");
    }

    private static bool IsEmptyOrAbsent(string path) => ExistingAttributes(path) switch
    {
        null => true,
        { } kind when (kind & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == FileAttributes.Directory =>
            !Directory.EnumerateFileSystemEntries(path).Any(),
        _ => false
    };

    private static IReadOnlyList<DestinationSpace> ValidateShortInstall(ShortInstall proposal, bool probe)
    {
        var plan = proposal.Destination;
        if (!SafePath.FileSystemComparer.Equals(plan.Root, plan.ExistingConfiguration.PortableShortInstallRoot) &&
            !SafePath.FileSystemComparer.Equals(plan.Root, RememberedShortInstallRoot(plan.ExistingConfiguration)) &&
            !IsEmptyOrAbsent(plan.Root))
            throw new IOException("선택한 폴더에 기존 파일이 있습니다. 빈 폴더를 선택해 주세요.");
        InstallPathLength.CheckBeforeDownload(proposal.Target, proposal.Manifest);
        var space = ValidateDestination(plan, DiskSpace.AvailableBytes, allowNewRoot: true);
        if (plan.ExistingConfiguration.SelectedRelease is { } release)
            PortableInstallTopology.Check(proposal.Target, plan.InstallDirectory, InstallRootKind.Versioned,
                basePath: null, release, release.ReleaseId);

        if (!probe) return space;
        ProbeFromExistingAncestor(plan.InstallDirectory);
        ProbeFromExistingAncestor(plan.StagingDirectory);
        // The probe's temporary directories have been removed. Reject changes made during it.
        return ValidateDestination(plan, DiskSpace.AvailableBytes, allowNewRoot: true);
    }

    private static void ProbeFromExistingAncestor(string directory)
    {
        var parent = directory;
        while (!Directory.Exists(parent))
            parent = Path.GetDirectoryName(parent) ?? throw new IOException("로컬 고정 드라이브를 찾을 수 없습니다.");
        ProbeInstallDirectory(parent, directory);
    }

    internal static string ShortInstallError(Exception error) => error switch
    {
        UnauthorizedAccessException => "폴더에 쓸 수 없습니다.",
        InstallPathLengthException => "설치 경로가 여전히 깁니다.",
        _ => DiagnosticRedactor.Redact(error.Message)
    };

    internal static bool IsShortInstallError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException;
}
