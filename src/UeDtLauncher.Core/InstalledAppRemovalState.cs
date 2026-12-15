using System.Text.Json;

namespace UeDtLauncher;

internal static class InstalledAppRemovalState
{
    internal sealed record Record(string Path, ReleaseSelection Release, string DirectoryIdentity,
        UninstallFile[]? Records = null, bool Complete = false);

    internal static string Marker(string app, string metadata, string? swap, bool previous)
    {
        var directory = swap is not null ? Path.GetDirectoryName(swap)!
            : previous ? Path.GetDirectoryName(app)! : metadata;
        var name = previous || swap is not null ? PortableInstallLocations.PathIdentity(app.ToUpperInvariant()) : null;
        return Path.Combine(directory, name is null ? "app-removal.json" : $"app-removal-{name}.json");
    }

    internal static string Marker(InstalledAppFolder app) => Marker(app.Path, app.Metadata!, app.SwapJournal, app.Previous);

    internal static Record? Read(string marker, string app)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try { _ = File.GetAttributes(marker); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        if (PortableUninstallFiles.Attributes(marker) is null) return null;
        using var input = File.OpenRead(marker);
        if (input.Length > 128 * 1024) throw new InvalidDataException("삭제 기록이 너무 큽니다.");
        var record = JsonSerializer.Deserialize<Record>(input, JsonFiles.Options);
        if (record is null || !SafePath.FileSystemComparer.Equals(record.Path, app) ||
            record.Release is null || string.IsNullOrEmpty(record.DirectoryIdentity) || record.Records?.Length > 12)
            throw new InvalidDataException("앱 삭제 기록을 확인할 수 없습니다.");
        record.Release.Validate();
        return record;
    }

    internal static Record? ForInstallation(LauncherConfig config) => !OperatingSystem.IsWindows() || config.IsManagedDeployment ? null : Read(
        Marker(config.InstallDir, Path.GetDirectoryName(config.InstallStatePath)!, config.SimpleLayout?.JournalPath, false), config.InstallDir);

    internal static bool Pending(LauncherConfig config) => ForInstallation(config) is { Complete: false };

    internal static bool Reinstalling(LauncherConfig config) => ForInstallation(config) is { Complete: true } &&
        (!File.Exists(config.InstallStatePath) || !File.Exists(config.InstalledManifestPath));

    internal static void RequireFinished(LauncherConfig config)
    {
        if (Pending(config)) throw new InvalidOperationException("3D 앱 삭제가 남아 있습니다. 프로젝트 상세에서 삭제를 먼저 끝내 주세요.");
    }

    internal static async Task CheckReinstallFilesAsync(LauncherConfig config, LauncherManifest manifest, CancellationToken token)
    {
        if (!Reinstalling(config)) return;
        var conflicts = new List<string>();
        var count = 0;
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            var path = SafePath.ResolveInside(config.InstallDir, file.Path);
            try
            {
                for (var directory = Path.GetDirectoryName(path); directory is not null &&
                    SafePath.IsInside(config.InstallDir, directory, SafePath.FileSystemComparison); directory = Path.GetDirectoryName(directory))
                    if (PortableUninstallFiles.Attributes(directory) is { } ancestor && (ancestor & FileAttributes.Directory) == 0)
                        throw new IOException("폴더 위치에 기존 파일이 있습니다.");
                if (PortableUninstallFiles.Attributes(path) is not { } attributes) continue;
                if ((attributes & (FileAttributes.Directory | FileAttributes.Device)) == 0 && new FileInfo(path).Length == file.Size &&
                    await Hashing.Sha256MatchesAsync(path, file.Sha256, token)) continue;
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
            count++;
            if (conflicts.Count < 5) conflicts.Add(path);
        }
        if (count > 0) throw new RetainedAppFilesConflict(config.InstallDir, conflicts, count);
    }

    internal static bool RetiredBackup(string directory)
    {
        if (!OperatingSystem.IsWindows()) return false;
        var marker = Marker(directory, Path.Combine(directory, BackupManager.MetaDirName), null, true);
        return File.Exists(marker) && Read(marker, directory) is { } record &&
            record.DirectoryIdentity == PortableUninstallFiles.DirectoryIdentity(directory, appDataRoot: directory);
    }
}

internal sealed class RetainedAppFilesConflict(string folder, IReadOnlyList<string> paths, int count)
    : IOException($"새 설치 파일과 경로가 겹치는 파일이 {count}개 있습니다. 표시된 파일을 다른 곳으로 옮기거나 지운 뒤 다시 설치해 주세요.")
{
    internal string Folder { get; } = folder;
    internal IReadOnlyList<string> Paths { get; } = paths;
    internal int Count { get; } = count;
}
