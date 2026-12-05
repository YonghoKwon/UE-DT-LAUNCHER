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
        if (File.Exists(layout.JournalPath)) throw new IOException("이전 단순 폴더 교체를 먼저 복구해 주세요.");
        RuntimeStatePersistence.WriteSnapshot(layout.JournalPath, journal);
        try
        {
            CheckSwapPaths(config, layout, attempt);
            if (rollback) Move(layout.Previous, stage);
            else if (journal.HadPrevious) Move(layout.Previous, retired);
            Fault.Value?.Invoke("previous-displaced");
            CheckSwapPaths(config, layout, attempt);
            if (journal.HadLive) Move(layout.Root, layout.Previous);
            Fault.Value?.Invoke("live-preserved");
            if (token.IsCancellationRequested) token.ThrowIfCancellationRequested();
            CheckSwapPaths(config, layout, attempt);
            Move(stage, layout.Root);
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
                Retire(layout, journal, retired, notice);
            // The durable record remains authoritative when an external reader delays its removal.
            try { File.Delete(layout.JournalPath); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            return true;
        }

        if (layout.ReadInstallation(layout.Root)?.Stamp == journal.Incoming)
        {
            RequireAbsent(stage);
            Move(layout.Root, stage);
        }
        if (journal.HadLive)
        {
            if (!Directory.Exists(layout.Root))
            {
                RequireAbsent(layout.Root);
                RequireIdentity(layout, layout.Previous, journal.Live);
                Move(layout.Previous, layout.Root);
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
                Move(hold, layout.Previous);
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

    private static void Retire(SimpleInstallLayout layout, Journal journal, string retired, Action<string>? notice)
    {
        if (!Directory.Exists(retired)) return;
        try
        {
            if (layout.ReadInstallation(retired)?.Stamp == journal.Previous && layout.TryRemoveRetired(retired)) return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or InvalidOperationException or System.Text.Json.JsonException) { }
        var preserved = Preserved(layout.Root, journal.Attempt);
        try { Move(retired, preserved); }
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

    private static void Move(string from, string to)
    {
        RequireAbsent(to);
        Directory.Move(from, to);
        if (OperatingSystem.IsLinux()) RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(to)!);
    }
}
