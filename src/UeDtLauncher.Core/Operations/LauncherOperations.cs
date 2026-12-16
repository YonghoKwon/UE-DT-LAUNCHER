using System.Collections.Concurrent;
using System.Text.Json;

namespace UeDtLauncher;

public sealed record OperationStatus(int SchemaVersion, string Id, string Owner, string Session,
    ReleaseSelection? Selection, string Phase, bool CancellationRequested, string UpdatedAtUtc,
    string? ManifestSha256 = null, string Command = "update");

internal enum RelocationBlock { Running, Interrupted, Failed, Transaction }

internal sealed class RelocationBlockedException(RelocationBlock reason, OperationStatus? operation = null, string? recordedPhase = null)
    : InvalidOperationException(reason switch
    {
        RelocationBlock.Running => "설치 작업이 진행 중입니다. 끝난 뒤 위치를 변경해 주세요.",
        RelocationBlock.Interrupted => "중단된 설치 작업이 있습니다. 작업을 이어서 진행하거나 기록을 정리해 주세요.",
        RelocationBlock.Failed => "이전에 실패한 설치 작업이 있습니다. 작업을 다시 진행하거나 기록을 정리해 주세요.",
        _ => "복구가 필요한 설치 또는 복원 기록이 있습니다. 기존 위치에서 설치 상태를 확인해 주세요."
    })
{
    internal RelocationBlock Reason { get; } = reason;
    internal OperationStatus? Operation { get; } = operation;
    internal string? RecordedPhase { get; } = recordedPhase;
}

/// <summary>Local authenticated ownership, independent of the lifetime of an IPC connection.</summary>
public sealed class OperationRegistry(string root)
{
    public const string Capability = "cancellable-operations-v1";
    private readonly object gate = new();
    private readonly object recordGate = new();
    private readonly Dictionary<string, OperationHandle> active = new(StringComparer.Ordinal);
    private string PathFor(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("Invalid operation ID.");
        LauncherSlotPaths.CheckWrite(root);
        return SafePath.ResolveInsideChecked(root, id + ".json");
    }
    private static bool CanInspect(OperationStatus record, RuntimeIdentity peer) =>
        peer.Administrator || (record.Owner == peer.Owner && record.Session == peer.Session);
    private static void Authorize(OperationStatus record, RuntimeIdentity peer)
    {
        if (!CanInspect(record, peer))
            throw new UnauthorizedAccessException("Operation belongs to another OS user/session.");
    }
    internal void Save(OperationStatus record)
    {
        lock(recordGate)
        {
        var path = PathFor(record.Id);
        EnsureDirectory(root);
        using var writer = AcquireWriter(path + ".write.lock");
        if (File.Exists(path))
        {
            if(new FileInfo(path).Length>64*1024)throw new InvalidDataException("Operation record exceeds limit.");
            var prior = ReadRecord(path);
            if (prior.CancellationRequested) record = record with { CancellationRequested = true };
        }
        else if (File.Exists(Archived(record.Id)))
            throw new InvalidOperationException("Operation is already archived.");
        for(var attempt=0;;attempt++)
        {
            try{RuntimeStatePersistence.Write(path,record);break;}
            catch(Exception error)when(attempt<4 && error is IOException or UnauthorizedAccessException){Thread.Sleep(20);}
        }
        }
    }
    private static void EnsureDirectory(string path)
    {
        if (OperatingSystem.IsLinux()) LinuxFileAccess.CreatePrivateDirectory(path);
        else Directory.CreateDirectory(path);
    }

    private static FileStream OpenLockStream(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None
        };
        if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    private static FileStream AcquireWriter(string path)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            try { return OpenLockStream(path); }
            catch (IOException) when (System.Diagnostics.Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(5)) { Thread.Sleep(10); }
        }
    }
    private OperationStatus ReadRecord(string path)
    {
        lock(recordGate)
        {
        using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(file.Length>64*1024)throw new InvalidDataException("Operation record exceeds limit.");
        using var document=JsonDocument.Parse(file);
        RuntimeStore.RequireFields(document.RootElement,"schemaVersion","id","owner","session","phase","cancellationRequested","updatedAtUtc","command");
        return document.RootElement.Deserialize<OperationStatus>(JsonFiles.Options)??throw new InvalidDataException("Incomplete operation record.");
        }
    }
    private static bool IsOwned(string path)
    {
        if (!File.Exists(path)) return false;
        try { using var lease = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException) { return true; }
    }
    internal int RecordLimit {get;init;}=4096;

    internal (OperationStatus[] Operations, bool Incomplete) InspectUnfinished(RuntimeIdentity peer)
    {
        string[] paths;
        try { paths = Directory.EnumerateFiles(root, "*.json").Take(RecordLimit + 1).ToArray(); }
        catch (DirectoryNotFoundException) { return ([], false); }

        var incomplete = paths.Length > RecordLimit;
        var visible = new List<OperationStatus>();
        foreach (var path in paths.Take(RecordLimit))
        {
            var id = Path.GetFileNameWithoutExtension(path);
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            try
            {
                var status = Inspect(id, peer, omitOtherOwners: true);
                if (status is not null && status.Phase is not ("Completed" or "Discarded")) visible.Add(status);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                incomplete = true;
            }
        }
        return (visible.OrderBy(status => status.Id, StringComparer.Ordinal).ToArray(), incomplete);
    }

    internal (bool Blocked, OperationStatus? Visible) FindRunningAppOperation(RuntimeIdentity peer, params ReleaseSelection[] selections)
    {
        var blocked = false;
        if (!Directory.Exists(root)) return (false, null);
        foreach (var path in Directory.EnumerateFiles(root, "*.json"))
        {
            if (!IsOwned(path + ".active.lock")) continue;
            var id = Path.GetFileNameWithoutExtension(path);
            var record = ReadRecord(PathFor(id));
            if (record.Selection is { } selection && !selections.Contains(selection)) continue;
            blocked = true;
            if (CanInspect(record, peer) && Inspect(id, peer) == record) return (true, record);
        }
        return (blocked, null);
    }

    internal void RequireRelocationIdle(ReleaseSelection? selection, RuntimeIdentity? peer = null)
    {
        if (!Directory.Exists(root)) return;
        var paths = Directory.EnumerateFiles(root, "*.json").Take(RecordLimit + 1).ToArray();
        if (paths.Length > RecordLimit) throw new IOException("설치 작업 기록을 먼저 확인해 주세요.");
        RelocationBlockedException? inactive = null;
        foreach (var path in paths)
        {
            var record = ReadRecord(SafePath.ResolveInsideChecked(root, Path.GetFileName(path)));
            var active = IsOwned(path + ".active.lock");
            var matches = record.Selection == selection || (record.Selection is null && active);
            if (!matches || !active && (record.Phase is "Completed" or "Discarded")) continue;
            OperationStatus? visible = null;
            var id = Path.GetFileNameWithoutExtension(path);
            if (peer is not null)
            {
                try
                {
                    var authorized = Inspect(id, peer, omitOtherOwners: false, allowStoppedWindowsSession: !active);
                    if (authorized == (active ? record : ObserveInterruption(record))) visible = authorized;
                }
                catch (Exception error) when (error is UnauthorizedAccessException or InvalidDataException or FileNotFoundException)
                { /* Preserve the block without exposing or acting on an unavailable record. */ }
            }
            if (active) throw new RelocationBlockedException(RelocationBlock.Running, visible, visible?.Phase);
            inactive ??= new RelocationBlockedException(record.Phase == "Failed" ? RelocationBlock.Failed : RelocationBlock.Interrupted,
                visible, visible is null ? null : record.Phase);
        }
        if (inactive is not null) throw inactive;
    }

    private static OperationStatus ObserveInterruption(OperationStatus record) =>
        record.Phase is "Pending" or "Downloading" or "Applying" or "Cancelling"
            ? record with { Phase = "Interrupted" } : record;

    private string Archived(string id)=>SafePath.ResolveInsideChecked(root,"archive/"+id+".json");
    public OperationHandle Begin(string id, RuntimeIdentity peer, ReleaseSelection? selection, CancellationToken shutdown = default, string command = "update")
    {
        lock (gate)
        {
            var path = PathFor(id);
            if (File.Exists(path) || File.Exists(Archived(id)) || active.Count >= 8) throw new InvalidOperationException("Operation already exists or capacity reached.");
            EnsureDirectory(root);
            using var index=AcquireWriter(SafePath.ResolveInsideChecked(root,"registry-index.lock"));
            if (Directory.Exists(root) && Directory.EnumerateFiles(root, "*.json").Take(RecordLimit).Count() >= RecordLimit)
                throw new IOException("Operation record limit reached; review and discard old records.");
            selection?.Validate();
            if (command is not ("update" or "repair")) throw new ArgumentException("Unsupported operation kind.");
            EnsureDirectory(root);
            var ownership = OpenLockStream(path + ".active.lock");
            try
            {
                if (File.Exists(path)) throw new InvalidOperationException("Operation already exists.");
                var record = new OperationStatus(1, id, peer.Owner, peer.Session, selection, "Pending", false, DateTimeOffset.UtcNow.ToString("O"), Command: command);
                Save(record);
                var handle = new OperationHandle(this, record, shutdown, ownership); active.Add(id, handle); return handle;
            }
            catch { ownership.Dispose(); throw; }
        }
    }
    public OperationStatus Inspect(string id, RuntimeIdentity peer) => Inspect(id, peer, omitOtherOwners: false)!;

    private static bool CanArchiveFromPreviousSession(OperationStatus record, RuntimeIdentity peer) =>
        OperatingSystem.IsWindows() && record.Owner == peer.Owner;

    private OperationStatus? Inspect(string id, RuntimeIdentity peer, bool omitOtherOwners, bool allowStoppedWindowsSession = false)
    {
        lock (gate)
        {
            var path = PathFor(id);
            var archived = false;
            OperationStatus record;
            try { record = ReadRecord(path); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                try { record = ReadRecord(Archived(id)); }
                catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException)
                { throw new InvalidDataException("Operation record unavailable.", missing); }
                archived = true;
            }
            if (record.SchemaVersion != 1 || record.Id != id || string.IsNullOrWhiteSpace(record.Owner) || string.IsNullOrWhiteSpace(record.Session) ||
                record.Phase is not ("Pending" or "Downloading" or "Applying" or "Cancelling" or "Completed" or "Cancelled" or "Failed" or "Discarded"))
                throw new InvalidDataException("Operation record is incomplete.");
            if(record.Command is not ("update" or "repair") || (record.ManifestSha256 is { } digest && (digest.Length!=64 || !digest.All(Uri.IsHexDigit))))
                throw new InvalidDataException("Operation binding is incomplete.");
            if (!CanInspect(record, peer) && !(allowStoppedWindowsSession && CanArchiveFromPreviousSession(record, peer) &&
                !active.ContainsKey(id) && !IsOwned(path + ".active.lock")))
            {
                if (omitOtherOwners) return null;
                Authorize(record, peer);
            }
            if (archived) return record with { Phase = "Discarded" };
            if (!active.ContainsKey(id) && !IsOwned(path + ".active.lock")) record = ObserveInterruption(record);
            return record;
        }
    }
    public OperationStatus Cancel(string id, RuntimeIdentity peer)
    {
        lock (gate)
        {
            var current = Inspect(id, peer);
            if (active.TryGetValue(id, out var handle)) handle.RequestCancellation();
            else if (current.Phase is "Pending" or "Downloading" or "Applying" or "Cancelling")
                Save(current with { CancellationRequested = true, Phase = "Cancelling" });
            return Inspect(id, peer);
        }
    }
    public OperationStatus Discard(string id, RuntimeIdentity peer)
    {
        lock (gate)
        {
            var current = Inspect(id, peer);
            if (active.ContainsKey(id) || IsOwned(PathFor(id) + ".active.lock")) throw new InvalidOperationException("Cancel and wait before discarding an active operation.");
            if(current.Phase=="Discarded" && File.Exists(Archived(id)))return current;
            using var index=AcquireWriter(SafePath.ResolveInsideChecked(root,"registry-index.lock"));
            var path = PathFor(id);
            using var ownership = new FileStream(path + ".active.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var original = ReadRecord(path);
            if (ObserveInterruption(original) != current)
                throw new InvalidOperationException("Operation record changed; review it again.");
            Archive(original);
            return Inspect(id, peer);
        }
    }

    internal async Task ResolveRelocationRecordAsync(OperationStatus expected, RuntimeIdentity peer, Func<Task>? resume)
    {
        var path = PathFor(expected.Id);
        if (expected.Phase is not ("Interrupted" or "Cancelled" or "Failed") ||
            Inspect(expected.Id, peer, omitOtherOwners: false, allowStoppedWindowsSession: resume is null) != expected)
            throw new InvalidOperationException("설치 작업 기록이 바뀌었습니다. 다시 확인해 주세요.");
        using var ownership = new FileStream(SafePath.ResolveInsideChecked(root, expected.Id + ".json.active.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var current = ReadRecord(path);
        if (resume is not null || !CanArchiveFromPreviousSession(current, peer)) Authorize(current, peer);
        if (ObserveInterruption(current) != expected)
            throw new InvalidOperationException("설치 작업 기록이 바뀌었습니다. 다시 확인해 주세요.");
        if (resume is not null) await resume();
        using var index = AcquireWriter(SafePath.ResolveInsideChecked(root, "registry-index.lock"));
        Archive(current);
    }

    private void Archive(OperationStatus current)
    {
        var path = PathFor(current.Id);
        var archive = Archived(current.Id);
        lock (recordGate)
        {
            using var writer = AcquireWriter(path + ".write.lock");
            if (ReadRecord(path) != current)
                throw new InvalidOperationException("설치 작업 기록이 바뀌었습니다. 다시 확인해 주세요.");
            var discarded = current with { Phase = "Discarded" };
            var createArchive = !File.Exists(archive);
            if (createArchive)
                RuntimeStatePersistence.Write(archive, discarded, overwrite: false);
            else if (ReadRecord(archive) != discarded)
                throw new IOException("기존 보관 기록이 달라 설치 작업을 정리하지 못했습니다.");

            // Readers, including older launchers, use the live record first. Publishing a
            // terminal archive before removing it therefore leaves the live record authoritative on failure.
            try { File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (createArchive)
                {
                    try { File.Delete(archive); }
                    catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                    { /* A retry can finish an unchanged prepared archive. */ }
                }
                throw;
            }
        }
    }
    internal void End(string id) { lock (gate) active.Remove(id); }
}

public sealed class OperationHandle : IDisposable
{
    private readonly OperationRegistry registry;
    private readonly CancellationTokenSource cancellation;
    private readonly object gate = new();
    private readonly FileStream ownership;
    private readonly CancellationTokenSource monitorStop = new();
    private readonly Task monitor;
    private int userCancellationRequested;
    public OperationStatus Status { get; private set; }
    public CancellationToken Token => cancellation.Token;
    internal bool UserCancellationRequested => Volatile.Read(ref userCancellationRequested) != 0;
    internal OperationHandle(OperationRegistry registry, OperationStatus status, CancellationToken shutdown, FileStream ownership)
    {
        this.registry = registry; Status = status; this.ownership = ownership;
        cancellation = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        monitor = Task.Run(async () =>
        {
            try
            {
                while (!monitorStop.IsCancellationRequested)
                {
                    await Task.Delay(100, monitorStop.Token);
                    if (registry.Inspect(status.Id, new(1, "monitor", "", status.Owner, status.Session, false)).CancellationRequested)
                    {
                        Volatile.Write(ref userCancellationRequested, 1);
                        cancellation.Cancel();
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch { cancellation.Cancel(); } // An unreadable operation record cannot authorize continuing changes.
        });
    }
    public void Bind(ReleaseSelection? selection, string? manifestSha256 = null)
    {
        lock (gate)
        {
            if (Status.Selection is not null && Status.Selection != selection) throw new InvalidDataException("Operation release changed.");
            if(Status.ManifestSha256 is not null && manifestSha256 is not null && Status.ManifestSha256!=manifestSha256)
                throw new InvalidDataException("Operation manifest changed.");
            if (Status.Selection == selection && (manifestSha256 is null || Status.ManifestSha256 == manifestSha256)) return;
            Update(Status with { Selection = selection, ManifestSha256 = manifestSha256 ?? Status.ManifestSha256 });
        }
    }
    public void Phase(string phase)
    {
        lock (gate)
        {
            if (Status.Phase == phase || Status.Phase == "Cancelling") return;
            Update(Status with { Phase = phase });
        }
    }
    internal void RequestCancellation()
    {
        lock (gate)
        {
            if (Status.Phase is "Completed" or "Cancelled" or "Failed") return;
            Update(Status with { Phase = "Cancelling", CancellationRequested = true });
            Volatile.Write(ref userCancellationRequested, 1);
            cancellation.Cancel();
        }
    }
    public void Finish(bool committed, bool failed = false)
    {
        lock (gate) Update(Status with { Phase = committed ? "Completed" : failed ? "Failed" : cancellation.IsCancellationRequested ? "Cancelled" : "Completed" });
    }
    private void Update(OperationStatus next)
    { next = next with { UpdatedAtUtc = DateTimeOffset.UtcNow.ToString("O") }; registry.Save(next); Status = next; }
    public void Dispose()
    {
        monitorStop.Cancel(); monitor.GetAwaiter().GetResult();
        registry.End(Status.Id); ownership.Dispose(); cancellation.Dispose(); monitorStop.Dispose();
    }
}
