using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

public sealed record HttpUploadSettings(bool Enabled = false, long MaxSessionBytes = 20L * 1024 * 1024 * 1024,
    int MaxActivePerKey = 2, int MaxActiveSessions = 16, int IdleHours = 24);

internal sealed class SignedUploadSessions
{
    private const string PrivateArea = ".http-uploads";
    private const string ReservationEvent = "upload-id-reserved";
    private readonly IntakeStore store;
    private readonly IAccessPolicyProvider policy;
    private readonly DistributionDeviceKeys keys;
    private readonly HttpUploadSettings settings;
    private readonly SemaphoreSlim admission = new(1, 1);
    private readonly SemaphoreSlim[] sessions = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly SemaphoreSlim bodySlots = new(8, 8);
    private readonly string area;
    private readonly string active;
    private readonly string preparation;
    private readonly string receipts;
    private readonly Action<string>? boundary;
    private long maximumBytes => Math.Min(store.Settings.Limits.MaxZipBytes, settings.MaxSessionBytes);

    private sealed record Session(string Id, string ClientId, string KeyId, ReleaseSidecar Release,
        string SidecarHash, string State, DateTimeOffset UpdatedAt, string SessionIdentity,
        string? Address = null, string? Identity = null);

    internal SignedUploadSessions(IntakeStore store, IAccessPolicyProvider policy, Action<string>? boundary = null, TimeProvider? clock = null)
    {
        this.store = store;
        this.policy = policy;
        this.boundary = boundary;
        keys = new DistributionDeviceKeys(store, clock);
        settings = store.Settings.HttpUploads;
        if (settings.MaxSessionBytes is <= 0 or > UploadProtocol.MaxPackageBytes ||
            settings.MaxActiveSessions is < 1 or > 128 || settings.MaxActivePerKey < 1 ||
            settings.MaxActivePerKey > settings.MaxActiveSessions || settings.IdleHours is < 1 or > 720)
            throw new InvalidDataException("Invalid HTTP upload limits.");
        area = SafePath.ResolveInsideChecked(store.Root, PrivateArea);
        active = SafePath.ResolveInsideChecked(store.Root, PrivateArea + "/active");
        preparation = SafePath.ResolveInsideChecked(store.Root, PrivateArea + "/preparing");
        receipts = SafePath.ResolveInsideChecked(store.Root, PrivateArea + "/receipts");
    }

    internal static void RequireNoActiveSessions(string root)
    {
        foreach (var folder in new[] { "active", "preparing" })
        {
            var path = SafePath.ResolveInsideChecked(root, PrivateArea + "/" + folder);
            if (Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any())
                throw new InvalidOperationException("Resolve active HTTP upload sessions before offline backup or restore.");
        }
    }

    internal async Task<(int Code, UploadStatusReceipt? Receipt)> HandleAsync(UploadRoute route, string clientId, string keyId,
        IPAddress address, CompiledClientAccess client, Stream body, long? length, string? digest, CancellationToken token)
    {
        if (!client.MightUpload) return (403, null);
        var lease = Shard(route.Id);
        if (!await lease.WaitAsync(0, token)) return (429, null);
        try
        {
            if (route.Operation == "start")
            {
                if (length is null or < 1 or > UploadProtocol.MaxSidecarBytes) return (413, null);
                if (!await bodySlots.WaitAsync(0, token)) return (429, null);
                try
                {
                    var bytes = await ReadBodyAsync(body, (int)length.Value, digest!, token);
                    var release = ParseSidecar(bytes);
                    if (!client.AllowsUpload(release)) return (403, null);
                    if (release.PackageSize > maximumBytes) return (413, null);
                    return await StartAsync(route.Id, clientId, keyId, release, bytes, token);
                }
                finally { bodySlots.Release(); }
            }

            var record = ReadSession(route.Id);
            if (record is null) return (404, null);
            if (record.ClientId != clientId || record.KeyId != keyId || !client.AllowsUpload(record.Release))
                return (403, null);
            if (route.Operation == "status") return (200, View(record, includeChunks: true));
            if (route.Operation == "complete")
            {
                if (length != 0 || digest != UploadProtocol.Digest([])) return (400, null);
                if (record.State == "submitted") return (200, View(record));
                if (record.State is "verifying" or "moving") return (202, View(record));
                if (record.State != "receiving" || Received(record).Count != ChunkCount(record)) return (409, null);
                record = record with { State = "verifying", Address = address.ToString(), UpdatedAt = DateTimeOffset.UtcNow };
                WriteState(record);
                return (202, View(record));
            }

            if (record.State != "receiving") return (409, null);
            if (route.Index >= ChunkCount(record)) return (400, null);
            if (route.Index > 0 && !Path.Exists(Marker(route.Id, route.Index - 1))) return (409, null);
            var offset = (long)route.Index * UploadProtocol.ChunkBytes;
            var expected = (int)Math.Min(UploadProtocol.ChunkBytes, record.Release.PackageSize - offset);
            if (length is null or > UploadProtocol.ChunkBytes) return (413, null);
            if (length != expected) return (400, null);
            if (!await bodySlots.WaitAsync(0, token)) return (429, null);
            try
            {
                var bytes = await ReadBodyAsync(body, expected, digest!, token);
                var marker = Marker(route.Id, route.Index);
                if (Path.Exists(marker))
                    return (Read<string>(marker, 256) == digest ? 200 : 409, View(record));
                using var spool = new FileStream(Package(record), FileMode.Open, FileAccess.Write, FileShare.Read,
                    1, FileOptions.Asynchronous);
                await RandomAccess.WriteAsync(spool.SafeFileHandle, bytes, offset, token);
                spool.Flush(flushToDisk: true);
                Write(marker, digest);
                WriteState(record with { UpdatedAt = DateTimeOffset.UtcNow });
                return (200, View(record));
            }
            finally { bodySlots.Release(); }
        }
        finally { lease.Release(); }
    }

    private async Task<(int, UploadStatusReceipt?)> StartAsync(string id, string client, string key, ReleaseSidecar release, byte[] sidecar,
        CancellationToken token)
    {
        if (!await admission.WaitAsync(0, token)) return (429, null);
        try
        {
            var directory = Inside(preparation, id);
            if (Path.Exists(directory) || Path.Exists(DirectoryFor(id)) || Path.Exists(ReceiptPath(id)) ||
                store.Authority.HasAudit(store.Authority.ReadSnapshot(), ReservationEvent, id))
                return (409, null);
            var pending = ActiveIds(active).Select(id => Inside(active, id))
                .Concat(ActiveIds(preparation).Select(id => Inside(preparation, id))).ToArray();
            var records = pending.Select(TryReadReservation).ToArray();
            var reservation = checked(release.PackageSize * 3 + records.Sum(row => (row?.Release.PackageSize ?? maximumBytes) * 3));
            var largestZip = Math.Max(release.PackageSize, StorageMaintenance.LargestZip(store.Catalog.Snapshot().Releases));
            var capacity = DiskCapacity.Read(store.Root, largestZip, store.Settings.DiskWarning);
            if (pending.Length >= settings.MaxActiveSessions || records.Count(row => row?.KeyId == key) >= settings.MaxActivePerKey ||
                capacity.Status == "critical" || capacity.FreeBytes < IntakeDiskSpace.Estimate(reservation))
                return (429, null);
            MaintenanceStorage.PrivateDirectory(area);
            MaintenanceStorage.PrivateDirectory(active);
            MaintenanceStorage.PrivateDirectory(preparation);
            MaintenanceStorage.PrivateDirectory(receipts);
            if (AuthorityDisk.DirectoryMountId(active) != AuthorityDisk.DirectoryMountId(Path.Combine(store.Root, "incoming")))
                throw new IOException("Upload and incoming must be on the same mount.");
            AuthorityDisk.ReserveInitializationDirectory(directory);
            boundary?.Invoke("prepare-directory");
            var record = new Session(id, client, key, release, UploadProtocol.Digest(sidecar), "preparing",
                DateTimeOffset.UtcNow, MaintenanceStorage.DirectoryIdentity(directory));
            Write(Inside(directory, "session.json"), record);
            var pair = Inside(directory, "pair");
            AuthorityDisk.ReserveInitializationDirectory(pair);
            AuthorityDisk.ReserveInitializationDirectory(Inside(directory, "chunks"));
            AuthorityDisk.Write(Inside(pair, "release.json"), sidecar);
            using (var file = new FileStream(Inside(pair, release.PackageFile), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Flush(flushToDisk: true);
            AuthorityDisk.FlushDirectory(pair);
            AuthorityDisk.FlushDirectory(directory);
            AuthorityDisk.FlushDirectory(preparation);
            store.Authority.Commit(snapshot => store.Authority.HasAudit(snapshot, ReservationEvent, id)
                ? throw new InvalidOperationException("Upload ID was already reserved.")
                : CommitPlan.Audit(new AuthorityEvent(DateTimeOffset.UtcNow, ReservationEvent, id)));
            boundary?.Invoke("reserved");
            record = PublishPrepared(directory, record);
            return (201, View(record));
        }
        finally { admission.Release(); }
    }

    internal async Task RecoverAsync(Action<Exception> logFailure, CancellationToken token)
    {
        foreach (var id in ActiveIds(preparation))
        {
            token.ThrowIfCancellationRequested();
            var lease = Shard(id);
            if (!await lease.WaitAsync(0, token)) continue;
            try
            {
                if (!await admission.WaitAsync(0, token)) continue;
                try { RecoverPrepared(id); }
                finally { admission.Release(); }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or JsonException)
            { logFailure(error); }
            finally { lease.Release(); }
        }
        foreach (var id in ActiveIds(active))
        {
            token.ThrowIfCancellationRequested();
            var lease = Shard(id);
            if (!await lease.WaitAsync(0, token)) continue;
            try
            {
                var receiptPath = ReceiptPath(id);
                if (Path.Exists(receiptPath))
                {
                    Clean(DirectoryFor(id), ReadReceipt(id));
                    continue;
                }
                var record = ReadActive(id);
                switch (record.State)
                {
                    case "receiving" when Expired(record):
                        Close(record, "expired");
                        break;
                    case "verifying":
                    case "moving":
                        await FinishAsync(record, token);
                        break;
                }
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or JsonException)
            { logFailure(error); }
            finally { lease.Release(); }
        }
    }

    private Session? TryReadReservation(string directory)
    {
        try
        {
            var record = Read<Session>(Inside(directory, "session.json"));
            ValidateReservation(record, Path.GetFileName(directory));
            if (record.SessionIdentity != MaintenanceStorage.DirectoryIdentity(directory))
                throw new InvalidDataException("Upload reservation identity changed.");
            return record;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        { return null; }
    }

    private void ValidateReservation(Session record, string id)
    {
        if (record.Id != id || string.IsNullOrEmpty(record.ClientId) || string.IsNullOrEmpty(record.KeyId) ||
            string.IsNullOrEmpty(record.SessionIdentity) || record.Release is null ||
            record.Release.PackageSize <= 0 || record.Release.PackageSize > UploadProtocol.MaxPackageBytes)
            throw new InvalidDataException("Upload reservation fields are invalid.");
        ReleaseSidecar.Segment(record.ClientId);
        ReleaseSidecar.Segment(record.KeyId);
    }

    private void RecoverPrepared(string id)
    {
        var directory = Inside(preparation, id);
        var state = Inside(directory, "session.json");
        if (!Path.Exists(state))
        {
            // A pre-journal directory is owned by this private, nonpublic namespace. Unknown contents stay fenced.
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
                if (IsTemporary(Path.GetFileName(path), "session.json")) DeleteFile(Inside(directory, Path.GetFileName(path)));
            Directory.Delete(directory, recursive: false);
            AuthorityDisk.FlushDirectory(preparation);
            return;
        }
        var record = Read<Session>(state);
        ValidateReservation(record, id);
        if (record.Id != id || record.State is not ("preparing" or "receiving") ||
            MaintenanceStorage.DirectoryIdentity(directory) != record.SessionIdentity)
            throw new InvalidDataException("Unexpected upload preparation data.");
        if (!store.Authority.HasAudit(store.Authority.ReadSnapshot(), ReservationEvent, id))
        {
            Clean(directory, record);
            AuthorityDisk.FlushDirectory(preparation);
            return;
        }
        var pair = Inside(directory, "pair");
        byte[] metadata;
        using (var input = AuthorityDisk.OpenReader(Inside(pair, "release.json")))
        {
            if (input.Length is < 1 or > UploadProtocol.MaxSidecarBytes) throw new InvalidDataException("Invalid prepared upload sidecar length.");
            metadata = new byte[(int)input.Length];
            input.ReadExactly(metadata);
        }
        if (UploadProtocol.Digest(metadata) != record.SidecarHash ||
            new FileInfo(Inside(pair, record.Release.PackageFile)).Length != 0 ||
            Directory.EnumerateFileSystemEntries(Inside(directory, "chunks")).Any())
            throw new InvalidDataException("Reserved upload preparation is incomplete.");
        _ = PublishPrepared(directory, record);
    }

    private Session PublishPrepared(string directory, Session record)
    {
        record = record with { State = "receiving" };
        Write(Inside(directory, "session.json"), record);
        AuthorityDisk.Rename(directory, DirectoryFor(record.Id), directory: true);
        AuthorityDisk.FlushDirectory(preparation);
        AuthorityDisk.FlushDirectory(active);
        return record;
    }

    private async Task FinishAsync(Session record, CancellationToken token)
    {
        var pair = Pair(record.Id);
        var destination = SafePath.ResolveInsideChecked(store.Root, "incoming/http-" + record.Id);
        if (record.State == "moving" && !Path.Exists(pair))
        {
            if (!Directory.Exists(destination) || MaintenanceStorage.DirectoryIdentity(destination) != record.Identity)
                throw new InvalidDataException("Upload publication identity is unresolved.");
            Close(record, "submitted");
            return;
        }
        var metadata = await SidecarPackageValidator.ReadDocumentAsync(Inside(pair, "release.json"), token);
        var package = Package(record);
        if (UploadProtocol.Digest(metadata) != record.SidecarHash || new FileInfo(package).Length != record.Release.PackageSize ||
            !await Hashing.Sha256MatchesAsync(package, record.Release.PackageSha256, token))
        {
            Close(record, "failed");
            return;
        }
        if (Path.Exists(destination)) throw new InvalidDataException("Upload destination already exists.");
        var identity = MaintenanceStorage.DirectoryIdentity(pair);
        if (record.State == "moving" && identity != record.Identity) throw new InvalidDataException("Upload staging identity changed.");
        record = record with { State = "moving", Identity = identity };
        WriteState(record);
        boundary?.Invoke("before-handoff");
        var moved = false;
        using (var writer = store.LockWriter())
        {
            // The same writer serializes supported credential and policy mutations. The hash and intent flush are outside it.
            var client = (await policy.LoadCompiledAsync(token)).FindClient(record.ClientId);
            var current = keys.FindForHandoff(writer, record.KeyId);
            if (await ClientEnrollment.PendingClientStatusAsync(store.Root, record.ClientId) is null &&
                current is not null && current.ClientId == record.ClientId && client is not null &&
                IPAddress.TryParse(record.Address, out var address) && client.AllowsAddress(address) && client.AllowsUpload(record.Release))
            {
                AuthorityDisk.Rename(pair, destination, directory: true);
                moved = true;
            }
        }
        if (!moved) { Close(record, "denied"); return; }
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(destination)!);
        AuthorityDisk.FlushDirectory(DirectoryFor(record.Id));
        Close(record, "submitted");
    }

    private void Close(Session record, string state)
    {
        var receipt = record with { State = state };
        Write(ReceiptPath(record.Id), receipt);
        Clean(DirectoryFor(record.Id), receipt);
    }

    private void Clean(string directory, Session record)
    {
        if (MaintenanceStorage.DirectoryIdentity(directory) != record.SessionIdentity)
            throw new InvalidDataException("Upload session directory identity changed.");
        var chunks = Inside(directory, "chunks");
        if (Directory.Exists(chunks))
        {
            foreach (var marker in Directory.EnumerateFileSystemEntries(chunks))
            {
                var name = Path.GetFileName(marker);
                var markerName = name.Split(".tmp-", StringSplitOptions.None)[0];
                if (!markerName.EndsWith(".json", StringComparison.Ordinal) ||
                    !int.TryParse(markerName.AsSpan(0, markerName.Length - 5), NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                    index < 0 || index >= ChunkCount(record) || markerName != MarkerName(index) ||
                    (name != markerName && !IsTemporary(name, markerName)))
                    throw new InvalidDataException("Unexpected upload chunk record.");
                DeleteFile(Inside(chunks, name));
            }
            Directory.Delete(chunks, recursive: false);
        }
        var pair = Inside(directory, "pair");
        if (Directory.Exists(pair))
        {
            DeleteFile(Inside(pair, record.Release.PackageFile));
            DeleteFile(Inside(pair, "release.json"));
            foreach (var path in Directory.EnumerateFileSystemEntries(pair))
                if (IsTemporary(Path.GetFileName(path), "release.json")) DeleteFile(Inside(pair, Path.GetFileName(path)));
            Directory.Delete(pair, recursive: false);
        }
        // Keep the state until the cleanup layout is otherwise empty.
        var state = Inside(directory, "session.json");
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            if (IsTemporary(Path.GetFileName(path), "session.json")) DeleteFile(Inside(directory, Path.GetFileName(path)));
        if (Directory.EnumerateFileSystemEntries(directory).Any(path => !IntakeJobs.PathComparer.Equals(path, state)))
            throw new InvalidDataException("Unexpected upload staging data.");
        DeleteFile(state);
        Directory.Delete(directory, recursive: false);
        AuthorityDisk.FlushDirectory(active);
    }

    private static bool IsTemporary(string name, string target)
    {
        var prefix = target + ".tmp-";
        return name.StartsWith(prefix, StringComparison.Ordinal) && Guid.TryParseExact(name[prefix.Length..], "N", out _);
    }

    private static void DeleteFile(string path)
    {
        if (Path.Exists(path)) File.Delete(path);
    }

    private UploadStatusReceipt View(Session record, bool includeChunks = false)
    {
        var ranges = new List<UploadChunkRange>();
        if (includeChunks && record.State is "receiving" or "verifying" or "moving")
        {
            foreach (var index in Received(record).Order())
            {
                if (ranges.Count > 0 && ranges[^1].End + 1 == index) ranges[^1] = ranges[^1] with { End = index };
                else ranges.Add(new(index, index));
            }
        }
        var job = record.State == "submitted"
            ? IntakeStore.JobId(SafePath.ResolveInsideChecked(store.Root, "incoming/http-" + record.Id)) : null;
        return new(record.Id, record.State, ranges, job, record.SidecarHash,
            job is not null && includeChunks ? store.Find(job)?.State : null);
    }

    private List<int> Received(Session record)
    {
        var chunks = Inside(DirectoryFor(record.Id), "chunks");
        var result = new List<int>();
        foreach (var path in Directory.EnumerateFiles(chunks, "*.json").Take(ChunkCount(record) + 1))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
                index < 0 || index >= ChunkCount(record) || Path.GetFileName(path) != MarkerName(index))
                throw new InvalidDataException("Invalid upload chunk record.");
            UploadProtocol.ValidateDigest(Read<string>(Inside(chunks, Path.GetFileName(path)), 256));
            result.Add(index);
        }
        return result;
    }

    private static IEnumerable<string> ActiveIds(string directory) => Directory.Exists(directory)
        ? Directory.EnumerateDirectories(directory).Select(Path.GetFileName).OfType<string>()
            .Where(id => UploadProtocol.Parse("GET", UploadProtocol.Prefix + id + "/status") is not null).ToArray()
        : [];

    private bool Expired(Session record) => DateTimeOffset.UtcNow - record.UpdatedAt >= TimeSpan.FromHours(settings.IdleHours);
    private static int ChunkCount(Session record) => checked((int)((record.Release.PackageSize + UploadProtocol.ChunkBytes - 1) / UploadProtocol.ChunkBytes));
    private SemaphoreSlim Shard(string id) => sessions[Convert.ToInt32(id[..2], 16) % sessions.Length];
    private string DirectoryFor(string id) => Inside(active, id);
    private string Pair(string id) => Inside(DirectoryFor(id), "pair");
    private string Package(Session record) => Inside(Pair(record.Id), record.Release.PackageFile);
    private string StatePath(string id) => Inside(DirectoryFor(id), "session.json");
    private string ReceiptPath(string id) => Inside(receipts, id + ".json");
    private string Marker(string id, int index) => Inside(DirectoryFor(id), "chunks/" + MarkerName(index));
    private static string MarkerName(int index) => index.ToString(CultureInfo.InvariantCulture) + ".json";
    private static string Inside(string directory, string child) => SafePath.ResolveInsideChecked(directory, child);
    private Session? ReadSession(string id)
    {
        var receipt = ReceiptPath(id);
        var state = StatePath(id);
        if (Path.Exists(receipt)) return ReadReceipt(id);
        if (Path.Exists(state)) return ReadActive(id);
        var pending = Inside(preparation, id);
        if (!Path.Exists(Inside(pending, "session.json")) ||
            !store.Authority.HasAudit(store.Authority.ReadSnapshot(), ReservationEvent, id)) return null;
        var record = Read<Session>(Inside(pending, "session.json"));
        ValidateReservation(record, id);
        if (record.Id != id || record.SessionIdentity != MaintenanceStorage.DirectoryIdentity(pending))
            throw new InvalidDataException("Prepared upload identity changed.");
        return record with { State = "preparing" };
    }
    private Session ReadReceipt(string id)
    {
        var record = Read<Session>(ReceiptPath(id));
        ValidateReservation(record, id);
        if (record.Id != id) throw new InvalidDataException("Upload receipt identity changed.");
        return record;
    }
    private Session ReadActive(string id)
    {
        var record = Read<Session>(StatePath(id));
        ValidateReservation(record, id);
        if (record.Id != id || MaintenanceStorage.DirectoryIdentity(DirectoryFor(id)) != record.SessionIdentity)
            throw new InvalidDataException("Upload session identity changed.");
        return record;
    }
    private static T Read<T>(string path, int limit = 2 * UploadProtocol.MaxSidecarBytes)
    {
        using var stream = AuthorityDisk.OpenReader(path);
        if (stream.Length is < 1 || stream.Length > limit) throw new InvalidDataException("Invalid upload record length.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return JsonSerializer.Deserialize<T>(bytes, JsonFiles.Options) ?? throw new InvalidDataException("Missing upload record.");
    }
    private void WriteState(Session record) => Write(StatePath(record.Id), record);
    private static void Write<T>(string path, T data)
    {
        AuthorityDisk.Write(path, JsonSerializer.SerializeToUtf8Bytes(data, JsonFiles.Options), head: File.Exists(path));
        AuthorityDisk.FlushDirectory(Path.GetDirectoryName(path)!);
    }

    private static async Task<byte[]> ReadBodyAsync(Stream stream, int length, string digest, CancellationToken token)
    {
        var bytes = new byte[length];
        try { await stream.ReadExactlyAsync(bytes, token); }
        catch (EndOfStreamException) { throw new InvalidDataException("Incomplete upload body."); }
        if (UploadProtocol.Digest(bytes) != digest) throw new InvalidDataException("Upload body digest does not match.");
        return bytes;
    }

    private static ReleaseSidecar ParseSidecar(byte[] bytes)
    {
        using var json = JsonDocument.Parse(bytes);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            json.RootElement.EnumerateObject().Any(property => !names.Add(property.Name)))
            throw new InvalidDataException("Upload sidecar contains invalid or duplicate properties.");
        foreach (var field in new[] { "schemaVersion", "projectId", "environment", "channel", "platform", "version", "entryPoint",
                     "packageFile", "packageSize", "packageSha256" })
            if (!names.Contains(field)) throw new InvalidDataException("Upload sidecar is missing a required wire field.");
        var release = SidecarPackageValidator.Parse(bytes);
        if (ReleaseSidecar.Relative(release.PackageFile) != release.PackageFile)
            throw new InvalidDataException("Upload ZIP name is invalid.");
        return release;
    }
}

internal sealed class SignedUploadRecovery(SignedUploadSessions uploads, ILogger<SignedUploadRecovery> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await uploads.RecoverAsync(Report, stoppingToken); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            { Report(error); }
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }

    private void Report(Exception error) =>
        logger.LogWarning("HTTP upload recovery requires attention ({ErrorType}).", error.GetType().Name);
}
