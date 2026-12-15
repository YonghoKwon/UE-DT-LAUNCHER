namespace UeDtLauncher;

internal static class SavedNewInstall
{
    internal static async Task<IReadOnlyList<string>> ReadVerifiedRemovalsAsync(string directory,
        UpdateTransactionJournal journal, CancellationToken token)
    {
        var expected = (journal.FirstInstallFiles ?? []).ToDictionary(item => SafePath.ResolveInside(directory, item.Path),
            SafePath.FileSystemComparer);
        var removals = new List<string>();
        var conflicts = new List<string>();
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(directory)!, directory);
        foreach (var relative in journal.AddedPaths)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var path = SafePath.ResolveInsideChecked(directory, relative);
                var attributes = File.GetAttributes(path);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0 &&
                    expected.TryGetValue(path, out var file) && new FileInfo(path).Length == file.Size &&
                    string.Equals(await Hashing.Sha256FileAsync(path, token), file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    removals.Add(relative);
                    continue;
                }
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { continue; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            conflicts.Add(Path.GetFileName(relative));
        }

        if (conflicts.Count > 0)
        {
            var names = string.Join(", ", conflicts.Take(4)) + (conflicts.Count > 4 ? $" 외 {conflicts.Count - 4}개" : "");
            throw new InstallPathConflictException($"복구할 파일 ({names})", directory, directory, previous: false,
                "표시된 파일을 다른 폴더로 옮긴 뒤 다시 설치해 주세요.", displayPath: directory);
        }
        return removals;
    }

    internal static void CheckPath(LauncherConfig config, PortableInstallLocationOverride location)
    {
        var directory = location.InstallDirectory;
        if (!SafePath.FileSystemComparer.Equals(directory, config.InstallDir))
            throw new IOException("저장한 새 설치 위치가 바뀌었습니다. 설치 위치를 다시 확인해 주세요.");
        var drive = Path.GetPathRoot(directory)!;
        if (OperatingSystem.IsWindows() && new DriveInfo(drive).DriveType != DriveType.Fixed)
            throw new IOException("저장한 설치 위치에 로컬 고정 드라이브가 필요합니다.");
        var root = config.SelectedRelease is { } release
            ? PortableInstallLocations.VersionedRoot(release.ReleaseId, directory)
            : directory;
        var configPath = config.OriginalStatePaths?.ConfigPath;
        var inDefaultRoot = SafePath.FileSystemComparer.Equals(root, config.PortableShortInstallRoot);
        ProtectedInstallPath.Check(directory, previous: false,
        [
            new("설정 파일", configPath),
            new("런처 등록 폴더", inDefaultRoot || configPath is null ? null : Path.GetDirectoryName(configPath)),
            new("상태 폴더", config.StateRootDir), new("로그 폴더", config.LogDir),
            new("런처 업데이트 폴더", config.SelfUpdate?.InstallDir),
            new("자격 증명 폴더", (DeviceCredentials.StorageLayout(config) ?? ManagedLauncherPathLayout.Current()).CredentialRoot)
        ]);
        SafePath.EnsureNoReparsePoints(drive, directory);
        var state = Path.GetDirectoryName(config.InstallStatePath)!;
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(state)!, state);
        foreach (var path in new[] { config.InstallStatePath, config.InstalledManifestPath, UpdateTransactionManager.JournalPath(config),
                     config.StagingDir, config.BackupDir })
            SafePath.EnsureNoReparsePoints(state, path);
    }

    internal static async Task RequireEmptyUntilCommittedAsync(LauncherConfig config, CancellationToken token)
    {
        if (InstalledAppRemovalState.Reinstalling(config)) return;
        if (File.Exists(config.InstallStatePath) || File.Exists(config.InstalledManifestPath))
        {
            var state = await JsonFiles.ReadAsync<InstallState>(config.InstallStatePath, token);
            var manifest = await JsonFiles.ReadAsync<LauncherManifest>(config.InstalledManifestPath, token);
            LauncherEngine.ValidateManifest(manifest);
            if (state.Version != manifest.Version || state.Environment != config.Environment ||
                state.Channel != manifest.Channel || state.Platform != manifest.Platform ||
                (config.SelectedRelease is { } release && (manifest.Version != release.Version || manifest.Channel != release.Channel ||
                    manifest.Platform != release.Platform || !string.Equals(manifest.AppId, release.ProjectId, StringComparison.OrdinalIgnoreCase))) ||
                state.ManifestSha256 is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit))
                throw new InvalidDataException("새 위치의 설치 완료 기록을 확인할 수 없습니다.");
            return;
        }

        if (File.Exists(config.InstallDir))
            throw new IOException("새 설치 위치에 기존 파일이 있습니다. 빈 폴더를 선택해 주세요.");
        if (!Directory.Exists(config.InstallDir)) return;
        var pending = new Stack<string>();
        pending.Push(config.InstallDir);
        while (pending.TryPop(out var directory))
        {
            SafePath.EnsureNoReparsePoints(config.InstallDir, directory);
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
            {
                token.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(entry);
                if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new IOException("새 설치 위치에 기존 파일이나 링크가 있습니다. 빈 폴더를 선택해 주세요.");
                pending.Push(entry);
            }
        }
    }
}
