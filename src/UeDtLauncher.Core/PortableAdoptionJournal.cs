using System.ComponentModel;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

// Only a public pending status requires the private recovery lock. Ordinary readers
// compare status snapshots around opening an immutable configuration generation.
[SupportedOSPlatform("linux")]
internal sealed class PortableAdoptionJournal : IDisposable
{
    private const int StatusRecordBytes = 34;
    private const int MaxConfigBytes = 8 * 1024 * 1024;
    private const int MaxJournalBytes = 12 * 1024 * 1024;
    private readonly string logicalPath, physicalPath, parentPath, configName, directoryPath;
    private readonly SafeFileHandle parent, directory;

    private sealed record Transition(int SchemaVersion, string Phase, string Id, string Configuration,
        byte[] Original, string OriginalSha256, string ReplacementSha256, LinuxFileAccess.Identity OriginalFile,
        LinuxFileAccess.Identity ReplacementFile, string Target, LinuxFileAccess.Identity TargetDirectory);

    internal readonly record struct Status(long Length, string? Pending);

    private PortableAdoptionJournal(string logicalPath, string physicalPath, SafeFileHandle parent, SafeFileHandle directory)
    {
        this.logicalPath = logicalPath;
        this.physicalPath = physicalPath;
        parentPath = Path.GetDirectoryName(physicalPath)!;
        configName = Path.GetFileName(physicalPath);
        directoryPath = ProtectedDirectory(physicalPath);
        this.parent = parent;
        this.directory = directory;
    }

    private string AnchoredConfig => Path.Combine(LinuxFileAccess.DirectoryHandlePath(parent), configName);
    private string AnchoredDirectory => LinuxFileAccess.DirectoryHandlePath(directory);
    private string Entry(string name) => Path.Combine(AnchoredDirectory, name);
    private static string Swap(Transition state) => "settings-" + state.Id;
    private static string Journal(string id) => "transition-" + id + ".json";
    private static string Completed(Transition state) => "completed-" + state.Id;
    private static string StatusName(string configName) => ".uedt-transition-state-" + PortableInstallLocations.PathIdentity(configName);
    internal static string ProtectedDirectory(string physicalPath) => Path.Combine(Path.GetDirectoryName(physicalPath)!,
        ".uedt-config-adoption-" + PortableInstallLocations.PathIdentity(Path.GetFileName(physicalPath)));

    internal static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    internal static Status ReadStatus(string physical)
    {
        var path = Path.Combine(Path.GetDirectoryName(physical)!, StatusName(Path.GetFileName(physical)));
        if (!Exists(path)) return default;
        using var input = LinuxFileAccess.OpenRegularRead(path);
        var length = input.Length;
        if (length == 0) return default;
        if (length % StatusRecordBytes != 0)
            throw new IOException("공유 전환 상태 기록이 불완전합니다. 설정과 기록을 보존했습니다.");
        Span<byte> record = stackalloc byte[StatusRecordBytes];
        input.Position = length - record.Length;
        input.ReadExactly(record);
        var id = Encoding.ASCII.GetString(record[1..^1]);
        if (record[^1] != (byte)'\n' || record[0] is not ((byte)'P' or (byte)'D') ||
            !Guid.TryParseExact(id, "N", out _))
            throw new IOException("공유 전환 상태 기록을 확인할 수 없습니다. 설정과 기록을 보존했습니다.");
        return new(length, record[0] == (byte)'P' ? id : null);
    }

    internal static PortableAdoptionJournal Open(string logical, string physical, bool create)
    {
        var path = ProtectedDirectory(physical);
        LauncherSlotPaths.WritableTree(path);
        SafePath.EnsureNoReparsePoints("/", Path.GetDirectoryName(physical)!);
        var parent = LinuxFileAccess.OpenDirectory(Path.GetDirectoryName(physical)!);
        try
        {
            if (create)
            {
                try { LinuxFileAccess.CreateDirectory(parent, Path.GetFileName(path), 0x1c0); }
                catch (IOException error) when (error.InnerException is Win32Exception { NativeErrorCode: 17 }) { }
            }
            var directory = LinuxFileAccess.OpenDirectory(parent, Path.GetFileName(path));
            try
            {
                var identity = LinuxFileAccess.Inspect(directory);
                if (identity.Uid != LinuxFileAccess.EffectiveUserId || (identity.Mode & 0x3f) != 0)
                    throw new IOException("설치 전환 기록 폴더의 소유자와 권한을 확인해 주세요.");
                LinuxFileAccess.LockConfiguration(directory, exclusive: true);
                var result = new PortableAdoptionJournal(logical, physical, parent, directory);
                result.RequireDirectories();
                return result;
            }
            catch { directory.Dispose(); throw; }
        }
        catch { parent.Dispose(); throw; }
    }

    internal void Recover()
    {
        if (ReadStatus(physicalPath).Pending is not { } pending) return;
        using var journal = OpenPrivate(Journal(pending));
        var journalBytes = Read(journal, MaxJournalBytes);
        var state = JsonSerializer.Deserialize<Transition>(journalBytes, JsonFiles.Options);
        if (state is not { SchemaVersion: 1, Phase: "pending", Original.Length: > 0 and <= MaxConfigBytes } ||
            state.Configuration != physicalPath || state.Id != pending ||
            Hash(state.Original) != state.OriginalSha256 || !ValidDigest(state.ReplacementSha256) ||
            !Path.IsPathFullyQualified(state.Target) || (state.TargetDirectory.Mode & 0xf000) != 0x4000)
            throw new IOException("설치 전환 기록을 확인할 수 없습니다. 설정과 기록을 보존했습니다.");

        if (Exists(Entry(Completed(state))))
        {
            using var completed = OpenPrivate(Completed(state));
            if (!Read(completed, 64).AsSpan().SequenceEqual(Encoding.ASCII.GetBytes(Hash(journalBytes))))
                throw new IOException("설치 전환 완료 기록이 일치하지 않습니다. 설정과 기록을 보존했습니다.");
            Console.Error.WriteLine(Finish(state, journal, journalBytes, committed: true));
            return;
        }

        using var active = PortableConfigGeneration.OpenLinux(AnchoredConfig, exclusive: true);
        Restore(state, active);
        var log = RecordRecovery(state);
        var retained = Finish(state, journal, journalBytes, committed: false);
        Console.Error.WriteLine($"RECOVERED · 미완료 설치 전환의 원래 설정을 복원했습니다. log={SafeLine(log)} · {retained}");
    }

    internal string Replace(byte[] originalBytes, byte[] candidateBytes, string target, LinuxFileAccess.Identity targetDirectory,
        FileStream original, Action<byte[]> verify, Action<string>? boundary)
    {
        if (originalBytes.Length > MaxConfigBytes || candidateBytes.Length > MaxConfigBytes)
            throw new IOException("설치 전환 설정 파일 크기가 한도를 넘었습니다.");
        if (ReadStatus(physicalPath).Pending is not null)
            throw new IOException("이전 설치 전환 기록을 먼저 복구해 주세요.");
        var originalHash = Hash(originalBytes);
        var candidateHash = Hash(candidateBytes); // Authored bytes are the authority, even if the file is edited.
        var id = Guid.NewGuid().ToString("N");
        var swap = "settings-" + id;
        var replacementFile = WriteNew(swap, candidateBytes, LinuxFileAccess.ReadMetadata(original.SafeFileHandle));
        boundary?.Invoke("candidate-written");
        using var candidate = PortableConfigGeneration.OpenLinux(Entry(swap), exclusive: true);
        var state = new Transition(1, "pending", id, physicalPath, originalBytes, originalHash, candidateHash,
            LinuxFileAccess.Inspect(original.SafeFileHandle), replacementFile, target, targetDirectory);
        RequireMatch(Entry(swap), candidate, state.ReplacementFile, candidateHash);
        RequireMatch(AnchoredConfig, original, state.OriginalFile, originalHash);
        RequireDirectories();
        var journalBytes = JsonSerializer.SerializeToUtf8Bytes(state, JsonFiles.Options);
        using var journal = Publish(Journal(id), journalBytes);
        WriteStatus('P', id);
        Flush();

        try
        {
            boundary?.Invoke("journal-pending");
            RequireDirectories();
            RequireJournal(state, journal, journalBytes);
            RequireMatch(AnchoredConfig, original, state.OriginalFile, originalHash);
            RequireMatch(Entry(swap), candidate, state.ReplacementFile, candidateHash);
            Exchange(state);
            Flush();
            boundary?.Invoke("after-config-replace");
            var actual = RequireMatch(AnchoredConfig, candidate, state.ReplacementFile, candidateHash);
            RequireDirectories();
            verify(actual);
            RequireDirectories();
            RequireMatch(AnchoredConfig, candidate, state.ReplacementFile, candidateHash);
            RequireTarget(state);
            boundary?.Invoke("before-journal-complete");
        }
        catch (Exception verificationError)
        {
            string retained;
            try
            {
                Restore(state, original, candidate);
                _ = RecordRecovery(state);
                retained = Finish(state, journal, journalBytes, committed: false);
            }
            catch (Exception restoreError)
            {
                throw new IOException($"설정 전환 후 검증 실패 · 설정 되돌림 실패 · 작업 기록 {directoryPath} · {restoreError.Message}",
                    new AggregateException(verificationError, restoreError));
            }
            throw new IOException($"설정 전환 검증 실패 · 원래 설정으로 되돌렸습니다. {verificationError.Message} · {retained}",
                verificationError);
        }

        // A separate immutable marker commits only this journal's exact bytes.
        // Once published, recovery either observes completion or rolls back a pre-commit interruption.
        using var complete = Publish(Completed(state), Encoding.ASCII.GetBytes(Hash(journalBytes)));
        boundary?.Invoke("before-journal-cleanup");
        return Finish(state, journal, journalBytes, committed: true);
    }

    private void Restore(Transition state, FileStream first, FileStream? second = null)
    {
        RequireDirectories();
        using var active = LinuxFileAccess.OpenRegularRead(AnchoredConfig);
        var actual = LinuxFileAccess.Inspect(active.SafeFileHandle);
        if (actual == state.OriginalFile &&
            (actual == LinuxFileAccess.Inspect(first.SafeFileHandle) ||
             second is not null && actual == LinuxFileAccess.Inspect(second.SafeFileHandle)))
        {
            RequireMatch(AnchoredConfig, active, state.OriginalFile, state.OriginalSha256);
            Flush();
            return;
        }
        var locked = second ?? first;
        RequireMatch(AnchoredConfig, locked, state.ReplacementFile, state.ReplacementSha256);
        using var retained = second is null ? PortableConfigGeneration.OpenLinux(Entry(Swap(state)), exclusive: true) : null;
        var original = retained ?? first;
        RequireMatch(Entry(Swap(state)), original, state.OriginalFile, state.OriginalSha256);
        Exchange(state);
        Flush();
        RequireMatch(AnchoredConfig, original, state.OriginalFile, state.OriginalSha256);
    }

    private string RecordRecovery(Transition state)
    {
        var name = "recovered-" + state.Id + ".log";
        var line = Encoding.UTF8.GetBytes("RECOVERED · 미완료 설치 전환의 원래 설정을 복원했습니다.\n");
        using var receipt = Exists(Entry(name)) ? OpenPrivate(name) : Publish(name, line);
        if (!Read(receipt, 4096).AsSpan().SequenceEqual(line))
            throw new IOException("설치 전환 복원 로그를 확인할 수 없습니다.");
        return Path.Combine(directoryPath, name);
    }

    private string Finish(Transition state, FileStream journal, byte[] journalBytes, bool committed)
    {
        var swap = Swap(state);
        RequireJournal(state, journal, journalBytes);
        WriteStatus('D', state.Id);
        var path = Path.Combine(directoryPath, swap);
        var records = committed ? Completed(state) : "recovered-" + state.Id + ".log";
        var notice = $"설치 전환 작업 파일 보존 · path={SafeLine(path)} · 기록 {Journal(state.Id)}, {records}";
        try
        {
            using var previous = LinuxFileAccess.OpenRegularRead(Entry(swap));
            RequireMatch(Entry(swap), previous, committed ? state.OriginalFile : state.ReplacementFile,
                committed ? state.OriginalSha256 : state.ReplacementSha256);
            if (SafeLine(path) == path)
                notice += $" · 이 파일이 필요 없으면 경로를 확인하세요. 직접 삭제 명령 rm -i -- '{path.Replace("'", "'\\''", StringComparison.Ordinal)}'";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A changed file is identified for inspection without proposing its removal.
        }
        return notice;
    }

    private void WriteStatus(char phase, string id)
    {
        var pending = ReadStatus(physicalPath).Pending;
        if (phase == 'P' ? pending is not null : pending != id)
            throw new IOException("공유 전환 상태가 바뀌었습니다. 설정과 기록을 보존했습니다.");
        using var status = LinuxFileAccess.OpenStatusAppend(parent, StatusName(configName), directory);
        var path = Path.Combine(LinuxFileAccess.DirectoryHandlePath(parent), StatusName(configName));
        PortableConfigGeneration.RequireCurrentLinuxFile(path, status);
        status.Write(Encoding.ASCII.GetBytes($"{phase}{id}\n"));
        status.Flush(flushToDisk: true);
        PortableConfigGeneration.RequireCurrentLinuxFile(path, status);
        Flush();
    }

    private void RequireJournal(Transition state, FileStream journal, byte[] expected)
    {
        PortableConfigGeneration.RequireCurrentLinuxFile(Entry(Journal(state.Id)), journal);
        if (!Read(journal, MaxJournalBytes).AsSpan().SequenceEqual(expected))
            throw new IOException("설치 전환 기록이 바뀌었습니다. 파일을 보존했습니다.");
    }

    private FileStream Publish(string name, byte[] bytes)
    {
        var stage = "stage-" + Guid.NewGuid().ToString("N");
        var authored = WriteNew(stage, bytes);
        var prepared = OpenPrivate(stage);
        try
        {
            if (LinuxFileAccess.Inspect(prepared.SafeFileHandle) != authored ||
                !Read(prepared, MaxJournalBytes).AsSpan().SequenceEqual(bytes))
                throw new IOException("설치 전환 기록 준비 파일이 바뀌었습니다.");
            PortableConfigGeneration.RequireCurrentLinuxFile(Entry(stage), prepared);
            LinuxFileAccess.MoveNoReplace(directory, stage, directory, name);
            RuntimeStatePersistence.FlushLinuxDirectory(AnchoredDirectory);
            PortableConfigGeneration.RequireCurrentLinuxFile(Entry(name), prepared);
            return prepared;
        }
        catch { prepared.Dispose(); throw; }
    }

    private LinuxFileAccess.Identity WriteNew(string name, byte[] bytes, LinuxFileAccess.Metadata? metadata = null)
    {
        using var file = new FileStream(Entry(name), new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
            Options = FileOptions.WriteThrough, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        file.Write(bytes);
        if (metadata is not null) LinuxFileAccess.PreserveAccess(file.SafeFileHandle, metadata);
        file.Flush(flushToDisk: true);
        return LinuxFileAccess.Inspect(file.SafeFileHandle);
    }

    private FileStream OpenPrivate(string name)
    {
        var file = LinuxFileAccess.OpenRegularRead(Entry(name));
        try
        {
            var (identity, links) = LinuxFileAccess.InspectWithLinks(file.SafeFileHandle);
            if (identity.Uid != LinuxFileAccess.EffectiveUserId || (identity.Mode & 0x3f) != 0 || links != 1)
                throw new IOException("설치 전환 기록의 소유자와 권한을 확인해 주세요.");
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private static byte[] RequireMatch(string path, FileStream locked, LinuxFileAccess.Identity identity, string digest)
    {
        PortableConfigGeneration.RequireCurrentLinuxFile(path, locked);
        var bytes = Read(locked, MaxConfigBytes);
        if (LinuxFileAccess.Inspect(locked.SafeFileHandle) != identity || Hash(bytes) != digest)
            throw new IOException("설정이나 전환 파일이 바뀌었습니다. 파일을 보존했습니다.");
        return bytes;
    }

    private void RequireDirectories()
    {
        RequireDirectory(parentPath, parent);
        RequireDirectory(directoryPath, directory);
        if (LinuxFileAccess.ResolveRealPath(logicalPath) != physicalPath)
            throw new IOException("설정 링크 대상이 바뀌었습니다. 설정과 작업 파일을 보존했습니다.");
    }

    private static void RequireDirectory(string path, SafeFileHandle handle)
    {
        SafePath.EnsureNoReparsePoints("/", path);
        var expected = LinuxFileAccess.Inspect(handle);
        var current = LinuxFileAccess.InspectDirectory(path);
        if (expected.Device != current.Device || expected.Inode != current.Inode)
            throw new IOException("설치 전환 기록 경로가 바뀌었습니다. 파일을 보존했습니다.");
    }

    private static void RequireTarget(Transition state)
    {
        SafePath.EnsureNoReparsePoints("/", state.Target);
        var actual = LinuxFileAccess.InspectDirectory(state.Target);
        if (actual.Device != state.TargetDirectory.Device || actual.Inode != state.TargetDirectory.Inode)
            throw new IOException("설치 대상 폴더가 바뀌었습니다. 파일을 보존했습니다.");
    }

    private void Exchange(Transition state) => LinuxFileAccess.ExchangeEntries(directory, Swap(state), parent, configName);

    private void Flush()
    {
        RuntimeStatePersistence.FlushLinuxDirectory(AnchoredDirectory);
        RuntimeStatePersistence.FlushLinuxDirectory(LinuxFileAccess.DirectoryHandlePath(parent));
    }

    private static byte[] Read(FileStream stream, int maximum)
    {
        if (stream.Length > maximum) throw new IOException("설치 전환 파일 크기가 한도를 넘었습니다.");
        stream.Position = 0;
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("설치 전환 파일이 읽는 동안 바뀌었습니다.");
        return bytes;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static bool ValidDigest(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
    private static string SafeLine(string value) => string.Concat(value.Select(character =>
        char.IsControl(character) || char.GetUnicodeCategory(character) == System.Globalization.UnicodeCategory.Format ? ' ' : character));

    public void Dispose()
    {
        directory.Dispose();
        parent.Dispose();
    }
}
