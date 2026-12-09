using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    private readonly string _configPath;
    private readonly string _physicalConfigPath;
    private readonly byte[] _original;
    private readonly JsonObject _document;
    private readonly LauncherUiOperationContext _context;
    private readonly string _clientProfile;
    private readonly bool _legacyOverride;
    private readonly bool _trackOverride;
    private readonly string _oldRoot;

    private PortableInstallLocation(string configPath, string physicalConfigPath, byte[] original, JsonObject document, LauncherConfig config,
        LauncherUiOperationContext context, string clientProfile)
    {
        (_configPath, _original, _document, _context) = (configPath, original, document, context);
        _physicalConfigPath = physicalConfigPath;
        _clientProfile = clientProfile;
        _legacyOverride = LegacyOverride(config, context.ProjectId) is not null;
        var trackRoot = ConfiguredTrackRoot(config, context);
        _trackOverride = trackRoot is not null;
        _oldRoot = trackRoot ?? ConfiguredRoot(config, configPath, context.ProjectId);
    }

    internal sealed record Destination(string Root, string InstallDirectory, string StateRoot, string StagingDirectory,
        long PayloadBytes, IReadOnlyList<string> Files, IReadOnlyList<ProtectedInstallPath> ProtectedPaths,
        LauncherConfig ExistingConfiguration, string? MaterializationDirectory = null)
    {
        internal Destination WithDetachedStage(SimpleInstallLayout layout)
        {
            var (_, install, staging) = layout.DetachedStagePaths(Guid.Empty.ToString("N"));
            return this with { StagingDirectory = staging, MaterializationDirectory = install };
        }
    }

    private IEnumerable<ProtectedInstallPath> ConfigurationPaths(LauncherConfig config) =>
    [
        new("설정 파일", _configPath),
        new("설정 저장 파일", _physicalConfigPath),
        new("상태 폴더", config.StateRootDir),
        new("로그 폴더", config.LogDir),
        new("자격 증명 폴더", (DeviceCredentials.StorageLayout(config) ?? ManagedLauncherPathLayout.Current()).CredentialRoot),
        new("런처 버전 폴더", Path.Combine(LauncherUpdateStartup.BaseDirectory, PortableLauncherUpdate.VersionsDirectory))
    ];

    internal bool ChangesProjectOverride => _legacyOverride || _trackOverride;

    private static string? LegacyOverride(LauncherConfig config, string projectId) =>
        string.IsNullOrWhiteSpace(config.DistributionServerUrl)
            ? config.Projects.FirstOrDefault(project =>
                string.Equals(project.ProjectId, projectId, StringComparison.OrdinalIgnoreCase))?.InstallPath
            : null;

    internal static string ConfiguredRoot(LauncherConfig config, string path, string projectId) =>
        LauncherPaths.ResolveConfigRelative(path, LegacyOverride(config, projectId) ?? config.InstallDir);

    internal static async Task<PortableInstallLocation> ReadAsync(string configPath, LauncherConfig displayed,
        LauncherUiOperationContext context, CancellationToken token)
    {
        var path = Path.GetFullPath(configPath);
        var physical = OperatingSystem.IsLinux() ? LinuxFileAccess.ResolveRealPath(path) : path;
        EnsureConfigFile(physical);
        var original = await File.ReadAllBytesAsync(physical, token);
        var offset = original.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var document = JsonNode.Parse(original.AsSpan(offset)) as JsonObject
            ?? throw new InvalidDataException("런처 설정을 확인해 주세요.");
        var config = document.Deserialize<LauncherConfig>(JsonFiles.Options)
            ?? throw new InvalidDataException("런처 설정을 확인해 주세요.");
        if (context.Managed || displayed.IsManagedDeployment || config.IsManagedDeployment ||
            displayed.DistributionServerUrl != config.DistributionServerUrl || displayed.CatalogUrl != config.CatalogUrl ||
            displayed.ManifestUrl != config.ManifestUrl ||
            !SamePath(displayed.StateRootDir, config.StateRootDir, path) || !SamePath(displayed.LogDir, config.LogDir, path) ||
            SimpleInstallLayout.Find(displayed, context.ProjectId, context.Platform, context.Environment, context.Channel, path) !=
                SimpleInstallLayout.Find(config, context.ProjectId, context.Platform, context.Environment, context.Channel, path) ||
            !SafePath.FileSystemComparer.Equals(ConfiguredTrackRoot(displayed, context), ConfiguredTrackRoot(config, context)) ||
            (context.Selection is { } selected &&
                PortableInstallLocations.Find(displayed, selected.ReleaseId, selected.Platform) !=
                PortableInstallLocations.Find(config, selected.ReleaseId, selected.Platform)) ||
            !SafePath.FileSystemComparer.Equals(ConfiguredRoot(displayed, path, context.ProjectId), ConfiguredRoot(config, path, context.ProjectId)))
            throw new InvalidOperationException("설정이 바뀌었습니다. 설정을 다시 읽은 뒤 선택해 주세요.");
        return new(path, physical, original, document, config, context, displayed.ClientProfile);
    }

    private static bool SamePath(string first, string second, string configPath) =>
        SafePath.FileSystemComparer.Equals(LauncherPaths.ResolveConfigRelative(configPath, first),
            LauncherPaths.ResolveConfigRelative(configPath, second));

    internal static string? ConfiguredTrackRoot(LauncherConfig config, LauncherUiOperationContext context) =>
        PortableInstallLocations.VersionedTrackRoot(config, PortableInstallLocations.ShortKey(
            context.ProjectId, context.Environment, context.Channel, context.Platform));

    internal void PreflightVersionedFolder(string root)
    {
        EnsureUnchanged();
        var config = ReadConfiguration();
        var target = ResolveDestination(root, _context.Selection).Directory;
        ProtectedInstallPath.Check(target, previous: false, VersionedPaths(config));
        EnsureDestinationHasNoLinks(target);
        if (_context.Selection is { } release)
            PortableInstallTopology.Check(config, target, InstallRootKind.Versioned, Path.GetFullPath(root), release, release.ReleaseId);
    }

    private ProtectedInstallPath[] VersionedPaths(LauncherConfig config) =>
        [.. ConfigurationPaths(config), new("런처 업데이트 폴더", config.SelfUpdate?.InstallDir)];

    private static (string Root, string Directory) ResolveDestination(string root, ReleaseSelection? selection)
    {
        LauncherSlotPaths.WritableTree(root);
        if (!Path.IsPathFullyQualified(root)) throw new IOException("로컬 설치 폴더를 선택해 주세요.");
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return (normalized, selection is null ? normalized : SafePath.ResolveInside(normalized, selection.ReleaseId));
    }

    internal async Task<Destination> PrepareAsync(string root, CancellationToken token)
    {
        var config = _document.Deserialize<LauncherConfig>(JsonFiles.Options)!;
        config.ProjectId = _context.ProjectId;
        config.ClientProfile = _clientProfile;
        _context.Pin(config);
        LauncherPaths.ResolveValidatedInPlace(config, _configPath, readOnly: true);
        EnsurePreinstall(_oldRoot, config.StateRootDir);

        using var http = SecureHttpClientFactory.Create(config);
        await CatalogResolver.ResolveAsync(config, http, log: null, token, forLocationEdit: true);
        if (_context.Selection is not null && _context.Selection != config.SelectedRelease)
            throw new InvalidDataException("선택한 배포를 확인하지 못했습니다.");
        var manifest = await ManifestDownloader.DownloadAsync(config, http, cancellationToken: token);
        var (destinationRoot, target) = ResolveDestination(root, config.SelectedRelease);
        var staging = config.StagingDir;
        if (config.SelectedRelease is { } release)
        {
            if (PortableInstallLocations.Find(config, release.ReleaseId, release.Platform) is not null)
                throw new InvalidOperationException("이 배포의 설치 위치를 바꾸려면 새 위치에 다시 설치해 주세요.");
            PortableInstallTopology.Check(config, target, InstallRootKind.Versioned, destinationRoot, release, release.ReleaseId);
            if (VersionedReleasePaths.TrackRoot(config, release) is not null)
            {
                var proposed = config.CopyForSimpleWork();
                proposed.PortableInstallLayouts = new(SafePath.FileSystemComparer)
                {
                    [PortableInstallLocations.ShortKey(release.ProjectId, release.Environment, release.Channel, release.Platform)] = destinationRoot
                };
                staging = Path.Combine(VersionedReleasePaths.StateDirectory(proposed, release), "staging");
            }
            else PortableInstallTopology.CheckDefaultVersionedChange(config, destinationRoot, release);
        }
        var payloadBytes = checked(manifest.Manifest.Files.Sum(file => file.Size) +
            config.Packages.Sum(package => Math.Max(0, package.Size)));
        if (config.SelectedRelease is null) config.InstallDir = _oldRoot;
        var plan = new Destination(destinationRoot, target, config.StateRootDir, staging, payloadBytes,
            manifest.Manifest.Files.Select(file => file.Path).ToArray(),
            VersionedPaths(config), config);
        ValidateDestination(plan, DiskSpace.AvailableBytes);
        return plan;
    }

    internal void Apply(Destination plan, CancellationToken token)
    {
        WithConfigurationSaveLock(() => ApplyWithConfigurationLock(plan, token));
    }

    private void WithConfigurationSaveLock(Action save)
    {
        using var configuration = OpenConfigurationSaveMutex(_physicalConfigPath);
        bool acquired;
        try { acquired = configuration.WaitOne(0); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new IOException("같은 설정 파일의 설치 위치를 변경 중입니다. 잠시 뒤 다시 시도해 주세요.");
        try { save(); }
        finally { configuration.ReleaseMutex(); }
    }

    internal static Mutex OpenConfigurationSaveMutex(string configPath)
    {
        var key = Path.GetFullPath(configPath);
        if (OperatingSystem.IsWindows()) key = key.ToUpperInvariant();
        var lockId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return new Mutex(false, "UeDtLauncher.InstallLocation." + lockId);
    }

    private void ApplyWithConfigurationLock(Destination plan, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        EnsureUnchanged();
        EnsurePreinstall(_oldRoot, plan.StateRoot);
        using var installation = InstallationMutationLease.AcquireMaintenance(plan.ExistingConfiguration);
        EnsureUnchanged();
        EnsurePreinstall(_oldRoot, plan.StateRoot);
        ValidateDestination(plan, DiskSpace.AvailableBytes);
        CheckVersionedDestination(plan);
        ProbeInstallDirectory(plan.Root, plan.InstallDirectory);

        var updated = (JsonObject)_document.DeepClone();
        if (plan.ExistingConfiguration.SelectedRelease is { } release &&
            VersionedReleasePaths.TrackRoot(plan.ExistingConfiguration, release) is not null)
            UpdateMap(updated, "portableInstallLayouts",
                PortableInstallLocations.ShortKey(release.ProjectId, release.Environment, release.Channel, release.Platform),
                JsonValue.Create(plan.Root)!);
        else UpdateJson(updated, _context.ProjectId, plan.Root, _legacyOverride);
        SaveConfiguration(updated, () =>
        {
            token.ThrowIfCancellationRequested();
            installation.Validate(plan.ExistingConfiguration);
            EnsurePreinstall(_oldRoot, plan.StateRoot);
            ValidateDestination(plan, DiskSpace.AvailableBytes);
            CheckVersionedDestination(plan);
        });
    }

    private static void CheckVersionedDestination(Destination plan)
    {
        if (plan.ExistingConfiguration.SelectedRelease is { } release)
        {
            PortableInstallTopology.Check(plan.ExistingConfiguration, plan.InstallDirectory, InstallRootKind.Versioned,
                plan.Root, release, release.ReleaseId);
            if (VersionedReleasePaths.TrackRoot(plan.ExistingConfiguration, release) is null)
                PortableInstallTopology.CheckDefaultVersionedChange(plan.ExistingConfiguration, plan.Root, release);
        }
    }

    private void SaveConfiguration(JsonObject updated, Action validate, Action? beforeReplace = null,
        Action? afterReplace = null)
    {
        LauncherSlotPaths.Writable(_physicalConfigPath);
        using var original = OperatingSystem.IsLinux() ? PortableConfigGeneration.OpenLinux(_physicalConfigPath, exclusive: true) : null;
        var directory = Path.GetDirectoryName(_physicalConfigPath)!;
        var temporary = Path.Combine(directory, $".uedt-location-{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
            Share = FileShare.None, BufferSize = 4096, Options = FileOptions.WriteThrough };
        if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var created = false;
        try
        {
            using (var output = new FileStream(temporary, options))
            {
                created = true;
                JsonSerializer.Serialize(output, updated, JsonFiles.Options);
                if (OperatingSystem.IsLinux())
                    LinuxFileAccess.PreserveAccess(output.SafeFileHandle, LinuxFileAccess.ReadMetadata(original!.SafeFileHandle));
                output.Flush(flushToDisk: true);
            }
            EnsureUnchanged(original);
            validate();
            if (beforeReplace is not null)
            {
                beforeReplace();
                EnsureUnchanged(original);
            }
            if (OperatingSystem.IsLinux())
                PortableConfigGeneration.RequireCurrentLinuxFile(LinuxFileAccess.ResolveRealPath(_configPath), original!);
            if (OperatingSystem.IsLinux() && afterReplace is not null)
                ReplaceAndVerifyLinux(temporary, original!, afterReplace, ref created);
            else
            {
                File.Replace(temporary, _physicalConfigPath, destinationBackupFileName: null);
                if (OperatingSystem.IsLinux()) RuntimeStatePersistence.FlushLinuxDirectory(directory);
            }
        }
        finally { if (created && File.Exists(temporary)) File.Delete(temporary); }
    }

    [SupportedOSPlatform("linux")]
    private void ReplaceAndVerifyLinux(string temporary, FileStream original, Action verify, ref bool cleanByPath)
    {
        using var replacement = PortableConfigGeneration.OpenLinux(temporary, exclusive: true);
        var replacementDigest = ReadDigest(replacement);
        var originalDigest = SHA256.HashData(_original);
        using var parent = LinuxFileAccess.OpenDirectory(Path.GetDirectoryName(_physicalConfigPath)!);
        var anchored = $"/proc/self/fd/{parent.DangerousGetHandle().ToInt64()}";
        var configName = Path.GetFileName(_physicalConfigPath);
        var temporaryName = Path.GetFileName(temporary);
        var config = Path.Combine(anchored, configName);
        var backup = Path.Combine(anchored, temporaryName);
        PortableConfigGeneration.RequireCurrentLinuxFile(config, original);
        PortableConfigGeneration.RequireCurrentLinuxFile(backup, replacement);
        // Keep both inode locks held while the new configuration is visible but unverified.
        cleanByPath = false;
        FileStream? removable = replacement;
        try
        {
            Exchange();
            removable = null;
            try
            {
                RuntimeStatePersistence.FlushLinuxDirectory(anchored);
                verify();
                RequireUnmodified(config, replacement, replacementDigest);
                PortableConfigGeneration.RequireCurrentLinuxFile(LinuxFileAccess.ResolveRealPath(_configPath), replacement);
                removable = original;
            }
            catch (Exception verificationError)
            {
                try
                {
                    RequireUnmodified(config, replacement, replacementDigest);
                    RequireUnmodified(backup, original, originalDigest);
                    Exchange();
                    RuntimeStatePersistence.FlushLinuxDirectory(anchored);
                    removable = replacement;
                }
                catch (Exception restoreError)
                {
                    throw new IOException($"설정 전환 후 검증 실패 · 설정 되돌림 실패 · 작업 파일 {temporary} · {restoreError.Message}",
                        new AggregateException(verificationError, restoreError));
                }
                throw new IOException($"설정 전환 후 검증 실패 · 원래 설정으로 되돌렸습니다. {verificationError.Message}",
                    verificationError);
            }
        }
        finally
        {
            if (removable is not null)
            {
                // Keep either file if an external writer replaced its name.
                try
                {
                    RequireUnmodified(backup, removable, removable == original ? originalDigest : replacementDigest);
                    File.Delete(backup);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }

        void Exchange() => LinuxFileAccess.ExchangeEntries(parent, temporaryName, configName);

        static void RequireUnmodified(string path, FileStream locked, byte[] digest)
        {
            PortableConfigGeneration.RequireCurrentLinuxFile(path, locked);
            if (!ReadDigest(locked).AsSpan().SequenceEqual(digest))
                throw new IOException("다른 작업에서 런처 설정 내용이 바뀌었습니다.");
        }

        static byte[] ReadDigest(FileStream file)
        {
            file.Position = 0;
            return SHA256.HashData(file);
        }
    }

    private void EnsureUnchanged(FileStream? locked = null)
    {
        if (OperatingSystem.IsLinux() &&
            !SafePath.FileSystemComparer.Equals(LinuxFileAccess.ResolveRealPath(_configPath), _physicalConfigPath))
            throw new InvalidOperationException("설정 링크 대상이 바뀌었습니다. 다시 읽은 뒤 작업해 주세요.");
        EnsureConfigFile(_physicalConfigPath);
        // Another managed open would request a shared flock against our exclusive Linux handle.
        if (locked is not null) locked.Position = 0;
        var matches = locked is null
            ? File.ReadAllBytes(_physicalConfigPath).AsSpan().SequenceEqual(_original)
            : SHA256.HashData(locked).AsSpan().SequenceEqual(SHA256.HashData(_original));
        if (!matches)
            throw new InvalidOperationException("다른 곳에서 설정을 저장했습니다. 설정을 다시 읽은 뒤 선택해 주세요.");
    }

    private static void EnsureConfigFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new InvalidOperationException("일반 로컬 설정 파일에서 설치 위치를 변경해 주세요.");
        if (OperatingSystem.IsLinux()) using (LinuxFileAccess.OpenRegularRead(path)) { }
    }

    internal static void UpdateJson(JsonObject document, string projectId, string root, bool legacyOverride)
    {
        if (!legacyOverride)
        {
            var key = PropertyName(document, "installDir");
            document[key] = root;
            return;
        }
        if (document[PropertyName(document, "projects")] is not JsonArray projects)
            throw new InvalidDataException("프로젝트 설치 위치 설정을 확인해 주세요.");
        var matches = projects.OfType<JsonObject>().Where(project => string.Equals(
            (string?)project[PropertyName(project, "projectId")], projectId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1) throw new InvalidDataException("변경할 프로젝트 설정을 정확히 찾을 수 없습니다.");
        var target = matches[0];
        target[PropertyName(target, "installPath")] = root;
    }

    private static string PropertyName(JsonObject obj, string expected, StringComparer? comparer = null)
    {
        comparer ??= StringComparer.OrdinalIgnoreCase;
        var names = obj.Select(pair => pair.Key).Where(key => comparer.Equals(key, expected)).ToArray();
        if (names.Length > 1) throw new InvalidDataException("설정 파일의 중복 항목을 확인해 주세요.");
        return names.SingleOrDefault() ?? expected;
    }

    internal static void EnsurePreinstall(string oldRoot, string stateRoot)
    {
        var old = ExistingAttributes(oldRoot);
        if ((old is not null && ((old & FileAttributes.Directory) == 0 || (old & FileAttributes.ReparsePoint) != 0 ||
              Directory.EnumerateFileSystemEntries(oldRoot).Any())) || HasInstallationRecords(stateRoot, depth: 6))
            throw new InvalidOperationException("설치 또는 작업 기록이 있습니다. 상태를 확인하고 기존 설치 위치를 유지해 주세요.");
    }

    private static bool HasInstallationRecords(string directory, int depth)
    {
        if (ExistingAttributes(directory) is not { } attributes) return false;
        if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0) return true;
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var name = Path.GetFileName(entry).ToLowerInvariant();
            var kind = File.GetAttributes(entry);
            if ((kind & FileAttributes.ReparsePoint) != 0) return true;
            if ((kind & FileAttributes.Directory) != 0)
            {
                if (name is "staging" or "backups" or "resume-cache" or "operations")
                {
                    if (Directory.EnumerateFileSystemEntries(entry).Any()) return true;
                }
                else if (depth > 0 && HasInstallationRecords(entry, depth - 1)) return true;
            }
            else if (name is "install-state.json" or "installed-manifest.json" or "runtime-state.json" or "transaction.json")
                return true;
        }
        return false;
    }

    internal static void ValidateDestination(Destination plan, Func<string, long?> available, bool resuming = false)
    {
        ProtectedInstallPath.Check(plan.InstallDirectory, previous: false, plan.ProtectedPaths);
        if (!Directory.Exists(plan.Root) || !IsLocalDisk(plan.Root))
            throw new IOException("로컬 고정 드라이브의 폴더를 선택해 주세요.");
        EnsureDestinationHasNoLinks(plan.InstallDirectory);
        var target = ExistingAttributes(plan.InstallDirectory);
        if (target is not null && ((target & FileAttributes.Directory) == 0 ||
            (!resuming && Directory.EnumerateFileSystemEntries(plan.InstallDirectory).Any())))
            throw new IOException("선택한 설치 경로에 기존 파일이 있습니다. 다른 폴더를 선택해 주세요.");
        foreach (var file in plan.Files)
        {
            InstallPathLength.Check(SafePath.ResolveInside(plan.InstallDirectory, file), preparation: false, fileName: file);
            if (plan.MaterializationDirectory is { } materialization)
                InstallPathLength.Check(SafePath.ResolveInside(materialization, file), preparation: true, fileName: file);
            var staging = SafePath.ResolveInside(plan.StagingDirectory, file);
            InstallPathLength.Check(LauncherEngine.DownloadScratchPath(staging, Guid.Empty), preparation: true, fileName: file);
        }

        var bytes = checked(plan.PayloadBytes + plan.PayloadBytes / 10);
        var stageVolume = Path.GetPathRoot(plan.StagingDirectory)!;
        if (!IsLocalDisk(plan.StagingDirectory))
            throw new IOException("설치 준비 경로에 로컬 고정 드라이브가 필요합니다.");
        SafePath.EnsureNoReparsePoints(stageVolume, plan.StagingDirectory);
        if (bytes == 0) return;
        if (SafePath.FileSystemComparer.Equals(VolumeIdentity(plan.Root), VolumeIdentity(plan.StagingDirectory)))
            EnsureSpace(plan.Root, checked(bytes * 2), available);
        else
        {
            EnsureSpace(plan.Root, bytes, available);
            EnsureSpace(plan.StagingDirectory, bytes, available);
        }
    }

    private static void EnsureDestinationHasNoLinks(string directory)
    {
        try { SafePath.EnsureNoReparsePoints(Path.GetPathRoot(directory)!, directory); }
        catch (InvalidOperationException error)
        { throw new IOException("선택한 설치 경로에 링크가 있습니다. 실제 폴더를 선택해 주세요.", error); }
    }

    private static void EnsureSpace(string path, long required, Func<string, long?> available)
    {
        if (available(path) is not { } free)
            throw new IOException("디스크 여유 공간을 확인할 수 없습니다.");
        if (free < required)
            throw new IOException($"디스크 여유 공간이 부족합니다. 약 {DiskSpace.FormatBytes(required)} 필요, {DiskSpace.FormatBytes(free)} 사용 가능.");
    }

    private static bool IsLocalDisk(string path) => OperatingSystem.IsLinux()
        ? DiskSpace.DriveFor(path)?.DriveType == DriveType.Fixed
        : new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Fixed;

    private static string VolumeIdentity(string path)
    {
        if (OperatingSystem.IsLinux())
        {
            // The selected staging directory may not exist on a first installation.
            while (!Directory.Exists(path))
                path = Path.GetDirectoryName(path) ?? throw new IOException("실제 로컬 볼륨을 확인할 수 없습니다.");
            return LinuxFileAccess.DirectoryDevice(path).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        var identity = new StringBuilder(50);
        if (!OperatingSystem.IsWindows() || !GetVolumeNameForVolumeMountPoint(Path.GetPathRoot(path)!, identity, identity.Capacity))
            throw new IOException("실제 로컬 볼륨을 확인할 수 없습니다.");
        return identity.ToString();
    }

    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder volumeName, int capacity);

    internal static void ProbeWrite(string path)
    {
        var marker = Path.Combine(path, $".uedt-location-{Guid.NewGuid():N}.tmp");
        using var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 1,
            FileOptions.DeleteOnClose | FileOptions.WriteThrough);
        stream.WriteByte(0);
        stream.Flush(flushToDisk: true);
    }

    internal static void ProbeInstallDirectory(string root, string installDirectory)
    {
        if (!Directory.Exists(root) || !SafePath.IsInside(root, installDirectory, SafePath.FileSystemComparison))
            throw new IOException("선택한 폴더 안의 설치 경로를 확인할 수 없습니다.");
        var missing = new Stack<string>();
        for (var parent = installDirectory; !SafePath.FileSystemComparer.Equals(root, parent) &&
            ExistingAttributes(parent) is null; parent = Path.GetDirectoryName(parent)!)
            missing.Push(parent);
        var created = new Stack<string>();
        try
        {
            while (missing.TryPop(out var directory))
            {
                var success = OperatingSystem.IsLinux() ? MkDir(directory, 0x1c0) == 0 : CreateDirectory(directory, IntPtr.Zero);
                if (success) { created.Push(directory); continue; }
                var error = Marshal.GetLastPInvokeError();
                var linux = OperatingSystem.IsLinux();
                if (linux ? error is 1 or 13 : error == 5)
                    throw new UnauthorizedAccessException("설치 하위 폴더를 만들 권한이 없습니다.");
                if (error != (linux ? 17 : 183)) throw new IOException("설치 하위 폴더를 만들 수 없습니다.",
                    new System.ComponentModel.Win32Exception(error));
                SafePath.EnsureNoReparsePoints(root, directory);
            }
            ProbeWrite(installDirectory);
        }
        finally
        {
            while (created.TryPop(out var directory))
                if (ExistingAttributes(directory) is { } attributes && (attributes & FileAttributes.Directory) != 0 &&
                    (attributes & FileAttributes.ReparsePoint) == 0 && !Directory.EnumerateFileSystemEntries(directory).Any())
                    Directory.Delete(directory);
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateDirectory(string path, IntPtr securityAttributes);
    [DllImport("libc", EntryPoint = "mkdir", SetLastError = true)]
    private static extern int MkDir(string path, uint mode);

    private static FileAttributes? ExistingAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }
}
