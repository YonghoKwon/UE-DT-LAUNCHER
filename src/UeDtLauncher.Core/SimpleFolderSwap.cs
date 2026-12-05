using System.Text.Json;
using System.Text.Json.Serialization;

namespace UeDtLauncher;

internal static class SimpleFolderSwap
{
    internal static readonly AsyncLocal<Action<string>?> Fault = new();

    private sealed record Journal(
        [property: JsonRequired] string Attempt,
        [property: JsonRequired] string Incoming,
        [property: JsonRequired] bool HadLive,
        string? Live,
        [property: JsonRequired] bool HadPrevious,
        string? Previous,
        [property: JsonRequired] bool Rollback,
        [property: JsonRequired] bool Committed);

    internal static string Stage(string root, string attempt) => root + ".stage-" + attempt;
    private static string Retired(string root, string attempt) => root + ".previous-" + attempt;
    private static string Preserved(string root, string attempt) => root + ".preserved-" + attempt;

    internal static bool IsWorkPath(string root, string path)
    {
        foreach (var prefix in new[] { Stage(root, ""), Retired(root, ""), Preserved(root, "") })
        {
            if (!path.StartsWith(prefix, SafePath.FileSystemComparison)) continue;
            var suffix = path.AsSpan(prefix.Length);
            var separator = suffix.IndexOf(Path.DirectorySeparatorChar);
            if (Guid.TryParseExact(separator < 0 ? suffix : suffix[..separator], "N", out _)) return true;
        }
        return false;
    }

    internal static void ValidatePaths(string root)
    {
        var attempt = Guid.Empty.ToString("N"); // Every generated attempt uses 32 characters.
        InstallPathLength.Check(Preserved(root, attempt), preparation: true, purpose: "보존 임시 폴더");
        InstallPathLength.Check(Retired(root, attempt), preparation: true, purpose: "직전 보관 임시 폴더");
        InstallPathLength.Check(Stage(root, attempt), preparation: true, purpose: "설치 교체 준비 폴더");
        InstallPathLength.Check(SimpleInstallLayout.PreviousPath(root), preparation: true, purpose: "직전 보관 폴더");
        InstallPathLength.Check(SingleInstanceLock.LockPathFor(root), preparation: true, purpose: "설치 잠금 파일");
    }

    internal static void Apply(SimpleInstallLayout layout, string attempt, string incoming, bool rollback, CancellationToken token,
        Action<string>? notice = null, LauncherConfig? config = null)
    {
        ValidatePaths(layout.Root);
        CheckSwapPaths(config, layout, attempt);
        var live = layout.ReadInstallation(layout.Root);
        var previous = layout.ReadInstallation(layout.Previous);
        var journal = new Journal(attempt, incoming, Directory.Exists(layout.Root), live?.Stamp,
            Directory.Exists(layout.Previous), previous?.Stamp, rollback, false);
        Validate(journal);
        if (journal.HadLive) RequireIdentity(layout, layout.Root, journal.Live);
        if (journal.HadPrevious) RequireIdentity(layout, layout.Previous, journal.Previous);
        var stage = Stage(layout.Root, attempt);
        var retired = Retired(layout.Root, attempt);
        RequireAbsent(retired);
        if (rollback)
        {
            RequireAbsent(stage);
            RequireIdentity(layout, layout.Previous, incoming);
        }
        else RequireIdentity(layout, stage, incoming);

        token.ThrowIfCancellationRequested();
        CheckMoveContents(layout, layout.Root, config);
        CheckMoveContents(layout, layout.Previous, config);
        if (!rollback) CheckMoveContents(layout, stage, config);
        token.ThrowIfCancellationRequested();
        if (File.Exists(layout.JournalPath)) throw new IOException("이전 단순 폴더 교체를 먼저 복구해 주세요.");
        RuntimeStatePersistence.WriteSnapshot(layout.JournalPath, journal);
        try
        {
            CheckSwapPaths(config, layout, attempt);
            if (rollback) Move(layout, layout.Previous, stage, config);
            else if (journal.HadPrevious) Move(layout, layout.Previous, retired, config);
            Fault.Value?.Invoke("previous-displaced");
            CheckSwapPaths(config, layout, attempt);
            if (journal.HadLive) Move(layout, layout.Root, layout.Previous, config);
            Fault.Value?.Invoke("live-preserved");
            if (token.IsCancellationRequested) token.ThrowIfCancellationRequested();
            CheckSwapPaths(config, layout, attempt);
            Move(layout, stage, layout.Root, config);
            Fault.Value?.Invoke("incoming-active");
            RuntimeStatePersistence.WriteSnapshot(layout.JournalPath, journal with { Committed = true });
        }
        catch
        {
            if (Recover(layout, notice, config)) return;
            throw;
        }
        _ = Recover(layout, notice, config);
    }

    internal static bool Recover(SimpleInstallLayout layout, Action<string>? notice = null, LauncherConfig? config = null)
    {
        if (!File.Exists(layout.JournalPath)) return false;
        if (new FileInfo(layout.JournalPath).Length > 8192)
            throw new InvalidDataException("단순 폴더 기록을 확인할 수 없습니다.");
        var journal = JsonFiles.ReadAsync<Journal>(layout.JournalPath).GetAwaiter().GetResult();
        Validate(journal);
        CheckSwapPaths(config, layout, journal.Attempt);
        var stage = Stage(layout.Root, journal.Attempt);
        var retired = Retired(layout.Root, journal.Attempt);
        if (journal.Committed)
        {
            RequireIdentity(layout, layout.Root, journal.Incoming);
            if (journal.HadLive) RequireIdentity(layout, layout.Previous, journal.Live);
            else RequireAbsent(layout.Previous);
            if (!journal.Rollback && journal.HadPrevious)
                Retire(layout, journal, retired, notice, config);
            // The durable record remains authoritative when an external reader delays its removal.
            try { File.Delete(layout.JournalPath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return true;
        }

        if (layout.ReadInstallation(layout.Root)?.Stamp == journal.Incoming)
        {
            RequireAbsent(stage);
            Move(layout, layout.Root, stage, config);
        }
        if (journal.HadLive)
        {
            if (!Directory.Exists(layout.Root))
            {
                RequireAbsent(layout.Root);
                RequireIdentity(layout, layout.Previous, journal.Live);
                Move(layout, layout.Previous, layout.Root, config);
            }
            RequireIdentity(layout, layout.Root, journal.Live);
        }
        else RequireAbsent(layout.Root);

        if (journal.HadPrevious)
        {
            if (!Directory.Exists(layout.Previous))
            {
                RequireAbsent(layout.Previous);
                var hold = journal.Rollback ? stage : retired;
                RequireIdentity(layout, hold, journal.Previous);
                Move(layout, hold, layout.Previous, config);
            }
            RequireIdentity(layout, layout.Previous, journal.Previous);
        }
        else RequireAbsent(layout.Previous);
        File.Delete(layout.JournalPath);
        return false;
    }

    private static void CheckSwapPaths(LauncherConfig? config, SimpleInstallLayout layout, string attempt)
    {
        if (config is not null)
            PortableInstallTopology.CheckBound(config, layout,
                Stage(layout.Root, attempt), Retired(layout.Root, attempt), Preserved(layout.Root, attempt));
    }

    private static void Retire(SimpleInstallLayout layout, Journal journal, string retired, Action<string>? notice, LauncherConfig? config)
    {
        if (!Directory.Exists(retired)) return;
        CheckMoveContents(layout, retired, config);
        try
        {
            if (layout.ReadInstallation(retired)?.Stamp == journal.Previous && layout.TryRemoveRetired(retired)) return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or InvalidOperationException or System.Text.Json.JsonException) { }
        var preserved = Preserved(layout.Root, journal.Attempt);
        try { Move(layout, retired, preserved, config); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { preserved = retired; }
        notice?.Invoke($"직전보다 오래된 폴더에 별도 파일이나 변경된 기록이 있어 보존했습니다. {preserved}");
    }

    private static void Validate(Journal journal)
    {
        static bool Stamp(string? value) => Guid.TryParseExact(value, "N", out _);
        if (!Stamp(journal.Attempt) || !Stamp(journal.Incoming) ||
            (journal.Live is not null && (!journal.HadLive || !Stamp(journal.Live))) ||
            (journal.Previous is not null && (!journal.HadPrevious || !Stamp(journal.Previous))) ||
            journal.Live == journal.Incoming || journal.Live is not null && journal.Live == journal.Previous ||
            (journal.Rollback ? (!journal.HadLive || journal.Previous != journal.Incoming)
                : journal.Previous == journal.Incoming || journal.Attempt != journal.Incoming))
            throw new InvalidDataException("단순 폴더의 교체 기록이 예상 설치와 일치하지 않습니다.");
    }

    private static void RequireIdentity(SimpleInstallLayout layout, string path, string? stamp)
    {
        if (!Directory.Exists(path) || layout.ReadInstallation(path)?.Stamp != stamp ||
            stamp is null && Directory.EnumerateFileSystemEntries(path).Any())
            throw new IOException("교체할 폴더에 예상한 설치 기록이 없습니다. 기존 파일을 확인해 주세요.");
    }

    internal static void RequireAbsent(string path)
    {
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(path)!, path);
        if (Directory.Exists(path) || File.Exists(path))
            throw new IOException("단순 폴더 교체에 필요한 위치가 이미 사용 중입니다.");
    }

    private static void Move(SimpleInstallLayout layout, string from, string to, LauncherConfig? config)
    {
        RequireAbsent(to);
        CheckMoveContents(layout, from, config);
        Directory.Move(from, to);
        if (OperatingSystem.IsLinux()) RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(to)!);
    }

    // The contents can change after placement checks, including while a previous folder
    // is being moved. Never use the selected layout map as evidence of what is on disk.
    private static void CheckMoveContents(SimpleInstallLayout layout, string source, LauncherConfig? config)
    {
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(source)!, source);
        try
        {
            if ((File.GetAttributes(source) & FileAttributes.Directory) == 0)
                throw new IOException("교체할 위치가 폴더가 아닙니다.");
        }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        var own = layout.ReadInstallation(source)?.Release;
        var expected = config?.SelectedRelease ?? own;
        if (own is not null && !SameTrack(own, expected!)) throw Conflict(source, own);

        var pending = new Stack<DirectoryInfo>();
        pending.Push(new(source));
        while (pending.TryPop(out var directory))
        {
            var atRoot = SafePath.FileSystemComparer.Equals(source, directory.FullName);
            if (config is not null && FindVersionedState(config.StateRootDir, directory) is { } versioned &&
                (expected is null || !SameTrack(versioned, expected)))
                throw Conflict(directory.FullName, versioned);
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("교체할 폴더에 링크가 있습니다. 실제 폴더와 파일을 확인해 주세요.");
                if (SafePath.FileSystemComparer.Equals(entry.Name, SimpleInstallLayout.Metadata))
                {
                    if (atRoot && own is not null) continue;
                    ReleaseSelection? release;
                    try { release = SimpleInstallLayout.ReadInstallation(directory.FullName, expectedGeneration: null)?.Release; }
                    catch (Exception error) when (error is InvalidDataException or JsonException or ArgumentException)
                    { throw Conflict(directory.FullName); }
                    if (release is null || expected is null || !SameTrack(release, expected))
                        throw Conflict(directory.FullName, release);
                    continue;
                }
                if (entry is DirectoryInfo child) pending.Push(child);
                else if (SafePath.FileSystemComparer.Equals(entry.Name, "install-state.json") && IsReleaseState((FileInfo)entry))
                    throw Conflict(directory.FullName);
            }
        }

        InstallPathConflictException Conflict(string folder, ReleaseSelection? release = null) => new(
            release is null ? "소유를 확인할 수 없는 설치 기록" : $"{release.ProjectId} ({release.Environment}/{release.Channel}) 설치 위치",
            source, folder, SafePath.FileSystemComparer.Equals(source, layout.Previous), "한쪽 설치 위치를 바꾸세요.");
    }

    private static bool SameTrack(ReleaseSelection left, ReleaseSelection right) =>
        SafePath.FileSystemComparer.Equals(left.ProjectId, right.ProjectId) &&
        StringComparer.OrdinalIgnoreCase.Equals(left.Environment, right.Environment) &&
        StringComparer.OrdinalIgnoreCase.Equals(left.Channel, right.Channel) &&
        StringComparer.OrdinalIgnoreCase.Equals(left.Platform, right.Platform);

    private static ReleaseSelection? FindVersionedState(string stateRoot, DirectoryInfo platform)
    {
        if (!KnownValues.Platforms.Contains(platform.Name, SafePath.FileSystemComparer) || platform.Parent is not { } version ||
            version.Parent is not { } channel || !KnownValues.Channels.Contains(channel.Name, SafePath.FileSystemComparer) ||
            channel.Parent is not { } environment || !KnownValues.Environments.Contains(environment.Name, SafePath.FileSystemComparer) ||
            environment.Parent is not { } project) return null;
        var release = new ReleaseSelection(project.Name, environment.Name, channel.Name, platform.Name, version.Name);
        try { release.Validate(); }
        catch (Exception error) when (error is InvalidDataException or ArgumentException) { return null; }

        var state = SafePath.ResolveInsideChecked(stateRoot, release.ReleaseId);
        if (HasRecords(state)) return release;
        var locations = SafePath.ResolveInsideChecked(state, "loc");
        if (Directory.Exists(locations) && Directory.EnumerateDirectories(locations).Any(path =>
                Guid.TryParseExact(Path.GetFileName(path), "N", out _) && !SafePath.IsReparsePoint(path) && HasRecords(path)))
            return release;
        return null;

        static bool HasRecords(string directory) => File.Exists(Path.Combine(directory, "install-state.json")) ||
            File.Exists(Path.Combine(directory, "installed-manifest.json"));
    }

    private static bool IsReleaseState(FileInfo entry)
    {
        // The state/manifest pair also protects older or partially damaged records.
        if (File.Exists(Path.Combine(entry.DirectoryName!, "installed-manifest.json"))) return true;
        if (entry.Length > 64 * 1024) return false;
        try
        {
            using var record = RuntimeStatePersistence.ReadSnapshot(entry.FullName);
            if (record?.RootElement.Deserialize<InstallState>(JsonFiles.Options) is not { } state) return false;
            return !string.IsNullOrWhiteSpace(state.Version) && state.ManifestSha256 is { Length: 64 } &&
                KnownValues.Platforms.Contains(state.Platform, StringComparer.OrdinalIgnoreCase) &&
                KnownValues.Environments.Contains(state.Environment, StringComparer.OrdinalIgnoreCase) &&
                KnownValues.Channels.Contains(state.Channel, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException) { return false; }
    }
}
