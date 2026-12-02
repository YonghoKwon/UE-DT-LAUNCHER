using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher;

internal sealed record SimpleInstallLayout(string Root, string Generation, string StateDirectory)
{
    internal const string Metadata = ".uedt-simple";
    internal string Previous => Root + ".previous";
    internal string LockPath => Root + ".launcher-lock";
    internal string JournalPath => Path.Combine(StateDirectory, "swap.json");

    internal sealed record Installation(string Stamp, string Generation, ReleaseSelection Release, string CreatedAtUtc);
    internal sealed record FolderEntry(string Name, long Length, long LastWriteUtc);
    internal sealed record FolderInventory(FolderEntry[] Entries, string[] Unmanaged)
    {
        internal string Fingerprint => Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(Entries, JsonFiles.Options)));
    }

    internal static SimpleInstallLayout? Find(LauncherConfig config, string project, string platform)
    {
        var key = PortableInstallLocations.SimpleKey(project, platform);
        if (PortableInstallLocations.Find(config, key, platform) is not { } location) return null;
        if (string.IsNullOrWhiteSpace(config.DistributionServerUrl))
            throw new InvalidDataException("단순 폴더는 서명된 배포 서버 설정에서 사용합니다.");
        var state = SafePath.ResolveInsideChecked(config.StateRootDir, $"{key}/loc/{location.Generation}");
        return new SimpleInstallLayout(location.InstallDirectory, location.Generation, state);
    }

    internal void Bind(LauncherConfig config)
    {
        ValidateSeparation(config, Root);
        config.InstallDir = Root;
        config.StagingDir = Path.Combine(StateDirectory, "staging");
        config.BackupDir = Path.Combine(StateDirectory, "backups");
        config.InstalledManifestPath = ManifestPath(Root);
        config.InstallStatePath = StatePath(Root);
        config.AppPidPath = Path.Combine(StateDirectory, "app.pid");
    }

    internal static void ValidateSeparation(LauncherConfig config, string directory)
    {
        if (!Path.IsPathFullyQualified(directory) || Path.GetDirectoryName(directory) is null)
            throw new IOException("드라이브 루트 아래의 로컬 폴더를 선택해 주세요.");
        var protectedPaths = new[] { config.VersionedInstallRoot, config.StateRootDir, config.LogDir,
            config.Security.CustomCaCertificatePath, config.SelfUpdate?.InstallDir, config.RuntimeData?.RootDirectory,
            config.PortableConfigGeneration?.ConfigurationPath, config.PortableConfigGeneration?.StoragePath,
            Environment.ProcessPath, (DeviceCredentials.StorageLayout(config) ?? ManagedLauncherPathLayout.Current()).CredentialRoot }
            .OfType<string>().Concat(config.Security.TrustedSigningKeys.Select(key => key.PublicKeyPath));
        foreach (var path in protectedPaths)
        foreach (var candidate in new[] { directory, directory + ".previous" })
            if (SafePath.IsInside(candidate, Path.GetFullPath(path), SafePath.FileSystemComparison) ||
                SafePath.IsInside(Path.GetFullPath(path), candidate, SafePath.FileSystemComparison))
                throw new IOException("설정, 버전별 설치 또는 상태 파일과 겹치지 않는 단순 폴더를 선택해 주세요.");
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(directory)!, directory);
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(directory)!, directory + ".previous");
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(directory)!, directory + ".launcher-lock");
    }

    internal LauncherConfig CreateDetachedStage(LauncherConfig config, string attempt)
    {
        var copy = config.CopyForSimpleWork();
        var state = SafePath.ResolveInsideChecked(StateDirectory, "work/" + attempt);
        copy.SimpleLayout = null;
        copy.KeepSimpleStageCache = true;
        copy.InstallDir = Root + ".stage-" + attempt;
        copy.StagingDir = Path.Combine(state, "staging");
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

    internal void MarkStage(LauncherConfig staged, string attempt)
    {
        var directory = Path.Combine(staged.InstallDir, Metadata);
        Directory.CreateDirectory(directory);
        CopyMetadata(staged.InstalledManifestPath, ManifestPath(staged.InstallDir));
        CopyMetadata(staged.InstallStatePath, StatePath(staged.InstallDir));
        RuntimeStatePersistence.WriteSnapshot(MarkerPath(staged.InstallDir), new Installation(attempt, Generation,
            staged.SelectedRelease!, DateTimeOffset.UtcNow.ToString("O")));
        if (OperatingSystem.IsLinux()) RuntimeStatePersistence.FlushLinuxDirectory(staged.InstallDir);

        static void CopyMetadata(string from, string to)
        {
            using var input = File.OpenRead(from);
            using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
            output.Flush(flushToDisk: true);
        }
    }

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
