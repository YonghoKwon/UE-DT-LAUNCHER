using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher;

internal enum SimpleInstallSourceMatch { Default, SameTrack, ExactIfInstalled, Exact }

internal sealed partial record SimpleInstallLayout(string Root, string Generation, string StateDirectory)
{
    internal bool IsShort { get; init; }
    internal bool IsTrackScoped { get; init; }
    internal const string Metadata = ".uedt-simple";
    internal string Previous => PreviousPath(Root);
    internal string LockPath => SingleInstanceLock.LockPathFor(Root);
    internal string JournalPath => Path.Combine(StateDirectory, "swap.json");

    internal static string PreviousPath(string root) => root + ".previous";

    internal static void RequireExactRelease(ReleaseSelection? actual, ReleaseSelection? expected)
    {
        if (expected is null || actual != expected)
            throw new InvalidDataException("현재 단순 폴더에 설치한 배포가 작업 대상과 일치하지 않습니다.");
    }

    internal sealed record Installation(string Stamp, string Generation, ReleaseSelection Release, string CreatedAtUtc,
        string? ManifestSha256 = null, string? StateSha256 = null);
    internal sealed record FolderEntry(string Name, long Length, long LastWriteUtc);
    internal sealed record FolderInventory(FolderEntry[] Entries, string[] Unmanaged)
    {
        internal string Fingerprint => Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(Entries, JsonFiles.Options)));
    }

    internal static SimpleInstallLayout? Find(LauncherConfig config, string project, string platform,
        string? environment = null, string? channel = null, string? configPath = null)
    {
        if (config.IsManagedDeployment || !PortableInstallLocations.SupportsPlatform(platform)) return null;
        environment ??= config.Environment;
        channel ??= config.Channel;
        var shortKey = PortableInstallLocations.ShortKey(project, environment, channel, platform);
        if (PortableInstallLocations.VersionedTrackRoot(config, shortKey) is not null) return null;
        var key = shortKey;
        var location = PortableInstallLocations.Find(config, shortKey, platform);
        var shortLayout = true;
        var trackScoped = true;
        if (location is null)
        {
            key = PortableInstallLocations.TrackSimpleKey(project, environment, channel, platform);
            location = PortableInstallLocations.Find(config, key, platform);
            shortLayout = false;
        }
        var stateRoot = configPath is null ? config.StateRootDir : LauncherPaths.ResolveConfigRelative(configPath, config.StateRootDir);
        if (location is null && !string.IsNullOrWhiteSpace(config.DistributionServerUrl) &&
            config.PortableShortInstallRoot is { } root)
        {
            if (configPath is not null) root = LauncherPaths.ResolveConfigRelative(configPath, root);
            if (!Path.IsPathFullyQualified(root))
                throw new InvalidDataException("짧은 설치 구조의 기본 폴더를 확인할 수 없습니다.");
            var path = PortableInstallLocations.ShortPath(root, project, environment, channel, platform);
            key = shortKey;
            location = new(path, PortableInstallLocations.PathIdentity($"{path}\n{stateRoot}\n{config.DistributionServerUrl}"));
            shortLayout = true;
        }
        if (location is null)
        {
            key = PortableInstallLocations.SimpleKey(project, platform);
            location = PortableInstallLocations.Find(config, key, platform);
            trackScoped = false;
        }
        if (location is null) return null;
        if (string.IsNullOrWhiteSpace(config.DistributionServerUrl))
            throw new InvalidDataException("단순 폴더는 서명된 배포 서버 설정에서 사용합니다.");
        var state = SafePath.ResolveInsideChecked(stateRoot, $"{key}/loc/{location.Generation}");
        return new SimpleInstallLayout(location.InstallDirectory, location.Generation, state)
            { IsShort = shortLayout, IsTrackScoped = trackScoped };
    }

    internal void Bind(LauncherConfig config, bool forLocationEdit)
    {
        var selected = config.SelectedRelease!;
        if (!forLocationEdit) CheckSavedPaths(Root, OtherSavedPaths(config, LocationKey(selected)));
        ValidateSeparation(config, Root, shortBase: IsShort
            ? PortableInstallLocations.ShortRoot(Root, selected.Environment, selected.Channel) : null);
        config.InstallDir = Root;
        config.StagingDir = Path.Combine(StateDirectory, "staging");
        config.BackupDir = Path.Combine(StateDirectory, "backups");
        config.InstalledManifestPath = ManifestPath(Root);
        config.InstallStatePath = StatePath(Root);
        config.AppPidPath = Path.Combine(StateDirectory, "app.pid");
    }

    internal string LocationKey(ReleaseSelection selection) => IsShort
        ? PortableInstallLocations.ShortKey(selection.ProjectId, selection.Environment, selection.Channel, selection.Platform)
        : IsTrackScoped
            ? PortableInstallLocations.TrackSimpleKey(selection.ProjectId, selection.Environment, selection.Channel, selection.Platform)
            : PortableInstallLocations.SimpleKey(selection.ProjectId, selection.Platform);

    internal static IEnumerable<ProtectedInstallPath> OtherSavedPaths(LauncherConfig config, params string[] excludedKeys)
    {
        foreach (var (key, _) in config.PortableInstallLocations ?? [])
        {
            if (excludedKeys.Contains(key, SafePath.FileSystemComparer) ||
                PortableInstallLocations.Find(config, key, config.TargetPlatform) is not { } location) continue;
            yield return new("다른 배포에 저장된 설치 폴더", location.InstallDirectory);
            if (key.StartsWith("simple/", SafePath.FileSystemComparison) || key.StartsWith("short/track/", SafePath.FileSystemComparison))
            {
                yield return new("다른 배포의 직전 보관 폴더", PreviousPath(location.InstallDirectory));
                yield return new("다른 배포의 설치 잠금 파일", SingleInstanceLock.LockPathFor(location.InstallDirectory));
            }
        }
    }

    internal static void CheckSavedPaths(string directory, IEnumerable<ProtectedInstallPath> paths)
    {
        var protectedPaths = paths.ToArray();
        ProtectedInstallPath.Check(directory, previous: false, protectedPaths);
        ProtectedInstallPath.Check(PreviousPath(directory), previous: true, protectedPaths);
        ProtectedInstallPath.Check(SingleInstanceLock.LockPathFor(directory), previous: false, protectedPaths);
    }

    internal static void ValidateSeparation(LauncherConfig config, string directory,
        IEnumerable<ProtectedInstallPath>? additionalPaths = null, string? shortBase = null)
    {
        if (!Path.IsPathFullyQualified(directory) || Path.GetDirectoryName(directory) is null)
            throw new IOException("드라이브 루트 아래의 로컬 폴더를 선택해 주세요.");
        var protectedPaths = new ProtectedInstallPath[]
        {
            new("버전별 설치 루트", SafePath.FileSystemComparer.Equals(shortBase, config.VersionedInstallRoot)
                ? null : config.VersionedInstallRoot),
            new("상태 폴더", config.StateRootDir),
            new("로그 폴더", config.LogDir),
            new("CA 인증서 파일", config.Security.CustomCaCertificatePath),
            new("런처 업데이트 폴더", config.SelfUpdate?.InstallDir),
            new("사용자 데이터 폴더", config.RuntimeData?.RootDirectory),
            new("설정 파일", config.PortableConfigGeneration?.ConfigurationPath),
            new("설정 저장 파일", config.PortableConfigGeneration?.StoragePath),
            new("런처 실행 파일", Environment.ProcessPath),
            new("자격 증명 폴더", (DeviceCredentials.StorageLayout(config) ?? ManagedLauncherPathLayout.Current()).CredentialRoot)
        }.Concat(config.Security.TrustedSigningKeys.Select(key => new ProtectedInstallPath("서명 공개 키 파일", key.PublicKeyPath)))
            .Concat(additionalPaths ?? []);
        ProtectedInstallPath.Check(directory, previous: false, protectedPaths);
        ProtectedInstallPath.Check(PreviousPath(directory), previous: true, protectedPaths);
        try
        {
            SafePath.EnsureNoReparsePoints(Path.GetPathRoot(directory)!, directory);
            SafePath.EnsureNoReparsePoints(Path.GetPathRoot(directory)!, PreviousPath(directory));
            SafePath.EnsureNoReparsePoints(Path.GetPathRoot(directory)!, SingleInstanceLock.LockPathFor(directory));
        }
        catch (InvalidOperationException error)
        { throw new IOException("선택한 폴더 또는 연결된 보관·잠금 경로에 링크가 있습니다. 실제 폴더를 선택해 주세요.", error); }
    }

    internal (string State, string Install, string Staging) DetachedStagePaths(string attempt)
    {
        var state = SafePath.ResolveInside(StateDirectory, "work/" + attempt);
        return (state, SimpleFolderSwap.Stage(Root, attempt), Path.Combine(state, "staging"));
    }

    internal LauncherConfig CreateDetachedStage(LauncherConfig config, string attempt)
    {
        var (state, install, staging) = DetachedStagePaths(attempt);
        SafePath.EnsureNoReparsePoints(Path.GetFullPath(StateDirectory), state);
        var copy = config.CopyForSimpleWork();
        copy.SimpleLayout = null;
        copy.SimpleResumeCacheDirectory = Path.Combine(StateDirectory, "resume-cache");
        copy.InstallDir = install;
        copy.StagingDir = staging;
        copy.BackupDir = Path.Combine(state, "backups");
        copy.InstalledManifestPath = Path.Combine(state, "installed-manifest.json");
        copy.InstallStatePath = Path.Combine(state, "install-state.json");
        copy.AppPidPath = Path.Combine(state, "app.pid");
        copy.RuntimeData = null;
        return copy;
    }

    internal static string ManifestPath(string folder) => Path.Combine(folder, Metadata, "installed-manifest.json");
    internal static string StatePath(string folder) => Path.Combine(folder, Metadata, "install-state.json");
    private static string MarkerPath(string folder) => Path.Combine(folder, Metadata, "identity.json");

    internal Installation? ReadInstallation(string folder)
    {
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(folder)!, folder);
        var metadata = Path.Combine(folder, Metadata);
        if (!Directory.Exists(metadata) && !File.Exists(metadata)) return null;
        var marker = SafePath.ResolveInsideChecked(folder, $"{Metadata}/identity.json");
        if (!File.Exists(marker) || new FileInfo(marker).Length > 8192)
            throw new InvalidDataException("단순 폴더의 설치 기록을 확인할 수 없습니다.");
        var expected = new HashSet<string>(["identity.json", "installed-manifest.json", "install-state.json"],
            SafePath.FileSystemComparer);
        foreach (var path in Directory.EnumerateFileSystemEntries(metadata))
            if (!expected.Remove(Path.GetFileName(path)) ||
                (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException("단순 폴더의 설치 기록에 예상하지 않은 파일이 있습니다.");
        if (expected.Count != 0) throw new InvalidDataException("단순 폴더의 설치 기록 일부가 없습니다.");
        var installation = JsonFiles.ReadAsync<Installation>(marker).GetAwaiter().GetResult();
        if (!Guid.TryParseExact(installation.Stamp, "N", out _) || installation.Generation != Generation ||
            installation.Release is null || !DateTimeOffset.TryParse(installation.CreatedAtUtc, out _))
            throw new InvalidDataException("단순 폴더의 설치 세대를 확인할 수 없습니다.");
        installation.Release.Validate();
        return installation;
    }

    internal void MarkStage(LauncherConfig staged, string attempt, string signedManifest, InstallState state,
        Dictionary<string, string> ownedFiles)
    {
        var directory = Path.Combine(staged.InstallDir, Metadata);
        SimpleFolderSwap.RequireAbsent(directory);
        Directory.CreateDirectory(directory);
        var manifestFile = WriteMetadata("installed-manifest.json", System.Text.Encoding.UTF8.GetBytes(signedManifest));
        var stateFile = WriteMetadata("install-state.json", JsonSerializer.SerializeToUtf8Bytes(state, JsonFiles.Options));
        var installation = new Installation(attempt, Generation, staged.SelectedRelease!, DateTimeOffset.UtcNow.ToString("O"),
            manifestFile, stateFile);
        WriteMetadata("identity.json", JsonSerializer.SerializeToUtf8Bytes(installation, JsonFiles.Options));
        if (OperatingSystem.IsLinux())
        {
            RuntimeStatePersistence.FlushLinuxDirectory(directory);
            RuntimeStatePersistence.FlushLinuxDirectory(staged.InstallDir);
        }

        string WriteMetadata(string name, byte[] bytes)
        {
            var relative = $"{Metadata}/{name}";
            var path = SafePath.ResolveInsideChecked(staged.InstallDir, relative);
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            output.Write(bytes);
            output.Flush(flushToDisk: true);
            var sha = Convert.ToHexString(SHA256.HashData(bytes));
            ownedFiles.Add(relative, sha);
            return sha;
        }
    }

    internal bool TryRemoveRetired(string folder)
    {
        if (!Directory.Exists(folder)) return true;
        var installed = ReadInstallation(folder);
        if (installed is null) return RemoveOwnedFiles(folder, new Dictionary<string, string>());
        var manifestPath = ManifestPath(folder);
        var statePath = StatePath(folder);
        if (installed.ManifestSha256 is not { } manifestHash || installed.StateSha256 is not { } stateHash ||
            !Matches(manifestPath, manifestHash) || !Matches(statePath, stateHash)) return false;
        var manifest = JsonFiles.ReadAsync<LauncherManifest>(manifestPath).GetAwaiter().GetResult();
        LauncherEngine.ValidateManifest(manifest);
        if (manifest.Version != installed.Release.Version || manifest.Platform != installed.Release.Platform ||
            Inventory(folder, installed, 100_000).Unmanaged.Length != 0) return false;
        var owned = manifest.Files.ToDictionary(file => file.Path, file => file.Sha256, SafePath.FileSystemComparer);
        if (owned.Any(file => !Matches(SafePath.ResolveInsideChecked(folder, file.Key), file.Value))) return false;
        owned.Add($"{Metadata}/installed-manifest.json", manifestHash);
        owned.Add($"{Metadata}/install-state.json", stateHash);
        owned.Add($"{Metadata}/identity.json", Hashing.Sha256FileAsync(MarkerPath(folder)).GetAwaiter().GetResult());
        return RemoveOwnedFiles(folder, owned);
    }

    internal static bool RemoveOwnedFiles(string root, IReadOnlyDictionary<string, string> files, params string[] emptyDirectories)
    {
        try
        {
            SafePath.EnsureNoReparsePoints(Path.GetPathRoot(root)!, root);
            if (!Directory.Exists(root)) return true;
            var directories = new HashSet<string>(SafePath.FileSystemComparer) { root };
            foreach (var relative in emptyDirectories) directories.Add(SafePath.ResolveInsideChecked(root, relative));
            foreach (var (relative, hash) in files)
            {
                var path = SafePath.ResolveInsideChecked(root, relative);
                if (Matches(path, hash)) File.Delete(path);
                for (var parent = Path.GetDirectoryName(path)!; directories.Add(parent); parent = Path.GetDirectoryName(parent)!) { }
            }
            foreach (var path in directories.OrderByDescending(path => path.Length))
                if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
                    Directory.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        return !Directory.Exists(root);
    }

    private static bool Matches(string path, string hash) =>
        File.Exists(path) && Hashing.Sha256MatchesAsync(path, hash).GetAwaiter().GetResult();

    internal static void RejectMetadataPaths(LauncherManifest manifest)
    {
        if (manifest.Files.Any(file => SafePath.FileSystemComparer.Equals(file.Path.Split('/', '\\')[0], Metadata)))
            throw new InvalidDataException("배포 파일이 단순 폴더의 런처 기록에 사용하는 이름과 겹칩니다.");
    }

    internal FolderInventory Inventory(string folder, Installation? installed, int maximum)
    {
        if (!Directory.Exists(folder)) return new([], []);
        var entries = new List<FolderEntry>();
        var managed = new HashSet<string>(SafePath.FileSystemComparer);
        if (installed is not null)
        {
            var manifestFile = SafePath.ResolveInsideChecked(folder, $"{Metadata}/installed-manifest.json");
            var manifest = JsonFiles.ReadAsync<LauncherManifest>(manifestFile).GetAwaiter().GetResult();
            LauncherEngine.ValidateManifest(manifest);
            foreach (var file in manifest.Files)
            {
                var relative = file.Path.Replace('\\', '/');
                managed.Add(relative);
                for (var slash = relative.LastIndexOf('/'); slash >= 0; slash = relative.LastIndexOf('/', slash - 1))
                {
                    if (slash == 0) break;
                    managed.Add(relative[..(slash + 1)]);
                }
            }
        }

        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.TryPop(out var directory))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var kind = File.GetAttributes(path);
                if ((kind & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("설치 폴더에 링크가 있습니다. 실제 폴더와 파일을 확인해 주세요.");
                var relative = Path.GetRelativePath(folder, path).Replace('\\', '/');
                if (installed is not null && SafePath.FileSystemComparer.Equals(relative, Metadata)) continue;
                if (entries.Count == maximum)
                    throw new IOException("설치 폴더의 파일 목록이 한도를 넘었습니다. 폴더를 확인해 주세요.");
                var isDirectory = (kind & FileAttributes.Directory) != 0;
                if (isDirectory) pending.Push(path);
                entries.Add(new(isDirectory ? relative + "/" : relative, isDirectory ? 0 : new FileInfo(path).Length,
                    File.GetLastWriteTimeUtc(path).Ticks));
            }
        }
        var ordered = entries.OrderBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
        return new(ordered, ordered.Select(entry => entry.Name).Where(name => !managed.Contains(name)).ToArray());
    }

    internal async Task<FolderInventory> ReviewFilesAsync(LauncherConfig config, Installation? installed, CancellationToken token)
    {
        var inventory = Inventory(Root, installed, config.Security.MaxManifestFiles);
        if (inventory.Unmanaged.Length != 0 &&
            (config.ConfirmSimpleFiles is null || !await config.ConfirmSimpleFiles(inventory.Unmanaged, token)))
            throw new OperationCanceledException("별도 파일 목록의 확인이 필요합니다.");
        token.ThrowIfCancellationRequested();
        return inventory;
    }
}
