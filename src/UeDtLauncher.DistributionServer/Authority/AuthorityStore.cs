using System.Diagnostics;
using System.Text.Json;

namespace UeDtLauncher.Distribution.Authority;

internal sealed partial class AuthorityStore
{
    internal const int ReadRetries = 3;
    internal const int PriorGenerationsToKeep = 8;
    internal static readonly AsyncLocal<Action<long>?> AfterReadHead = new();
    internal static readonly AsyncLocal<Action?> BeforeAcquireWriter = new();
    private const string WriterContention = "AuthorityWriterContention";

    internal static bool IsWriterContention(Exception error) => error.Data[WriterContention] is true;

    private readonly AuthorityAreaCache cache = new();
    private readonly AuthorityAreaCache catalogCache = new(catalog: true);
    private readonly AuthorityAuditProjection projection;
    private readonly AuthorityLayout layout;
    private readonly DistributionMaintenanceLease? inspectionLease;
    private readonly string[] generationDirectories;
    private readonly string[] dataDirectories;
    private readonly object requestGenerationGate = new();
    private AuthorityHead? validatedRequestGeneration;
    private (byte[] Bytes, AuthorityHead Head)? cachedHead;
    private readonly object headGate = new();
    private RequestArea? requestAuth;
    private RequestArea? requestCatalog;
    private string Root { get; }
    internal string DirectoryPath { get; }
    internal string ReleaseMetadataPath => DataPath(layout.ReleaseMetadataDirectory);
    internal string ProgressPath => DataPath(layout.ProgressDirectory);
    internal Exception? OpenMaintenanceError { get; private set; }

    private AuthorityStore(string root, AuthorityLayout layout, DistributionMaintenanceLease? inspectionLease = null)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        this.inspectionLease = inspectionLease;
        this.layout = layout with
        {
            ExistingDistributionMarkers = layout.ExistingDistributionMarkers?.ToArray()
        };
        this.layout.Validate();
        DirectoryPath = Path.Combine(Root, layout.AuthorityDirectory);
        generationDirectories = AuthorityDocuments.Areas.Select(area => layout.DirectoryFor(AuthorityDocuments.Name(area)))
            .Append(layout.EventsDirectory).ToArray();
        dataDirectories = [.. generationDirectories, layout.ReleaseMetadataDirectory, layout.ProgressDirectory];
        projection = new(this);
    }

    internal static AuthorityStore Open(string root, AuthorityLayout? layout = null,
        Action<AuthoritySnapshot>? validate = null, Action? prepareStore = null) =>
        OpenCore(new(root, layout ?? AuthorityLayout.Default), validate, prepareStore);

    private static AuthorityStore OpenCore(AuthorityStore store, Action<AuthoritySnapshot>? validate, Action? prepareStore)
    {
        // Validation precedes creation of even the maintenance/writer locks.
        var rootAttributes = Attributes(store.Root);
        if (rootAttributes is null)
            throw new AuthorityRootException(AuthorityRootKind.MissingRoot,
                "The configured store root is missing. Create the empty root and grant the service account write access before starting the server.");
        if ((rootAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new AuthorityRootException(AuthorityRootKind.Damaged, "Authority root must be an ordinary directory.");
        if (Attributes(store.DirectoryPath) is null && store.Initialize(validate, prepareStore)) return store;
        store.CheckInitializationMounts();
        var previous = store.RequireOpenSnapshot(validateHistory: true);
        validate?.Invoke(previous);
        using var writer = store.AcquireWriter(exclusiveMaintenance: false, opening: true);
        var current = store.RequireOpenSnapshot(validateHistory: false);
        if (previous.Head.HeadSha256 != current.Head.HeadSha256) validate?.Invoke(current);
        store.CompleteOpen(writer, prepareStore);
        return store;
    }

    private AuthoritySnapshot RequireOpenSnapshot(bool validateHistory) =>
        AuthorityDisk.RetryWindowsStartupSharing("authority-open", () => CheckRoot(validateHistory, out var snapshot)
            ? snapshot!
            : throw new AuthorityRootException(AuthorityRootKind.Damaged, "Authority HEAD is missing."));

    private void CompleteOpen(WriterLease writer, Action? prepareStore)
    {
        OpenMaintenanceError = Recover(writer);
        prepareStore?.Invoke();
    }

    internal static AuthorityStore OpenReadOnly(string root, DistributionMaintenanceLease exclusiveLease, AuthorityLayout? layout = null)
    {
        ArgumentNullException.ThrowIfNull(exclusiveLease);
        var store = new AuthorityStore(root, layout ?? AuthorityLayout.Default, exclusiveLease);
        return exclusiveLease.UseExclusive(store.Root, () =>
        {
            store.CheckInitializationMounts(includeStaging: true);
            if (!store.CheckRoot(validateHistory: true))
                throw new AuthorityRootException(AuthorityRootKind.Damaged, "Authority HEAD is missing.");
            return store;
        });
    }

    // CLI inspection must reject old, mixed, and damaged roots without writing any filesystem entry.
    internal static AuthoritySnapshot InspectExisting(string root, bool validateHistory = true)
    {
        var store = new AuthorityStore(root, AuthorityLayout.Default);
        // Wait before probing a pending stage's mount. Inspecting an established store
        // takes no bootstrap gate, and inspection never enumerates the staging tree.
        using var bootstrap = Attributes(store.DirectoryPath) is null && IsOrdinaryDirectory(store.Root) &&
            Attributes(store.InitializationPath) is not null
            ? AuthorityDisk.LockInitialization(store.Root) : null;
        store.CheckInitializationMounts(includeStaging: bootstrap is not null);
        return store.CheckRoot(validateHistory, out var snapshot)
            ? snapshot!
            : throw new AuthorityRootException(AuthorityRootKind.Damaged, "Authority HEAD is missing.");
    }

    internal AuthoritySnapshot ReadSnapshot() => inspectionLease is null
        ? ReadSnapshotCore(request: false, includeCatalog: true)
        : inspectionLease.UseExclusive(Root, () => ReadSnapshotCore(request: false, includeCatalog: true));

    internal AuthoritySnapshot ReadRequestSnapshot(bool includeCatalog, bool verifyCatalogBytes = true) =>
        ReadSnapshotCore(request: true, includeCatalog, verifyCatalogBytes);

    private AuthoritySnapshot ReadSnapshotCore(bool request, bool includeCatalog, bool verifyCatalogBytes = true)
    {
        using var measurement = DistributionPerformance.MeasureAuthorityRead();
        for (var attempt = 0; ; attempt++)
        {
            try { return LoadSnapshot(request, includeCatalog, verifyCatalogBytes); }
            catch (Exception error) when (IsReadError(error))
            {
                if (attempt == ReadRetries)
                    throw new AuthorityStoreException("Could not read a valid authority snapshot after three retries.", error);
                DistributionPerformance.RecordAuthorityReadRetry();
                if (error is FileNotFoundException or DirectoryNotFoundException ||
                    OperatingSystem.IsWindows() && (error.HResult & 0xFFFF) is 32 or 33)
                {
                    // Missing or sharing-conflicted entries can become visible after a concurrent
                    // rename or cleanup. Space out the same three HEAD re-reads.
                    Thread.Sleep(4 << attempt);
                }
                else Thread.Yield();
            }
        }
    }

    internal WriterLease Lock(bool exclusiveMaintenance = false)
    {
        RequireWritableRoot();
        return AcquireWriter(exclusiveMaintenance);
    }

    internal WriterLease LockProgress()
    {
        RequireWritableRoot();
        return AcquireWriter(exclusiveMaintenance: false, waitForWriter: false);
    }

    private void RequireWritableRoot()
    {
        if (inspectionLease is not null) throw new InvalidOperationException("This authority store was opened for read-only inspection.");
        if (!AuthorityDisk.RetryWindowsStartupSharing("authority-commit-root", () => CheckRoot()))
            throw new AuthorityRootException(AuthorityRootKind.Damaged, "Authority HEAD is missing.");
    }

    internal AuthorityCommitResult Commit(Func<AuthoritySnapshot, CommitPlan> makePlan)
    {
        using var writer = Lock();
        return CommitUnderHeldLock(writer, makePlan);
    }

    internal AuthorityCommitResult CommitSequence(Func<AuthoritySnapshot, JsonElement> reserve)
    {
        using var writer = Lock();
        return CommitUnderHeldLock(writer, snapshot => new(
            new Dictionary<AuthorityArea, JsonElement> { [AuthorityArea.Sequence] = reserve(snapshot) }, []),
            sweepReleaseMetadata: false);
    }

    internal AuthorityCommitResult CommitOffline(DistributionMaintenanceLease maintenance, Func<AuthoritySnapshot, CommitPlan> makePlan) =>
        maintenance.UseExclusive(Root, () =>
        {
            using var writer = new WriterLease(this, OpenWriterFile(Root), null);
            return CommitUnderHeldLock(writer, makePlan);
        });

    internal AuthorityCommitResult CommitUnderHeldLock(WriterLease writer, Func<AuthoritySnapshot, CommitPlan> makePlan,
        bool sweepReleaseMetadata = true) =>
        writer.Use<AuthorityCommitResult>(this, () =>
        {
            using var measurement = DistributionPerformance.MeasureAuthorityCommit();
            var snapshot = ReadSnapshot();
            PrepareCleanup(snapshot, sweepReleaseMetadata);
            var plan = makePlan(snapshot);
            if (plan.Areas.Count == 0 && plan.Events.Count == 0)
                return new(snapshot.Generation, false, RunMaintenance(snapshot));

            var generation = checked(snapshot.Generation + 1);
            var batch = AuthorityDocuments.MakeBatch(generation, plan.Events);
            var changes = plan.Areas.ToDictionary(pair => pair.Key,
                pair => AuthorityDocuments.ValidateArea(pair.Value, pair.Key == AuthorityArea.Catalog).Clone());
            var updates = changes.ToDictionary(pair => pair.Key, pair => AuthorityDocuments.Encode(pair.Value));
            var schema = changes.TryGetValue(AuthorityArea.Catalog, out var catalog)
                ? catalog.GetProperty("schemaVersion").GetInt32() : snapshot.Head.Schema;
            if (schema < snapshot.Head.Schema)
                throw new InvalidDataException("Authority Catalog format cannot be downgraded.");
            foreach (var area in updates.Keys) AuthorityDocuments.Name(area);
            var nextAreas = AuthorityDocuments.Areas.ToDictionary(area => area,
                area => changes.TryGetValue(area, out var updated) ? updated : snapshot.Get(area));
            var next = Publish(DirectoryPath, snapshot.Head, generation, schema, updates, batch);
            var catalogSourceBytes = updates.TryGetValue(AuthorityArea.Catalog, out var catalogBytes)
                ? catalogBytes.Length : snapshot.CatalogSourceBytes;
            var nextSnapshot = new AuthoritySnapshot(this, next, nextAreas, catalogSourceBytes);
            return new(generation, true, RunMaintenance(nextSnapshot));
        });

    internal Exception? Recover(WriterLease writer) => writer.Use(this, () =>
    {
        try
        {
            var snapshot = ReadSnapshot();
            PrepareCleanup(snapshot);
            RemoveEmptyInitializationDirectory();
            return RunMaintenance(snapshot);
        }
        catch (Exception error) when (IsReadError(error)) { return error; }
    });

    internal IEnumerable<StoredAuthorityEvent> ReadAudit(AuthoritySnapshot snapshot)
    {
        ValidateSnapshotOwner(snapshot);
        for (long generation = 0; ; generation++)
        {
            foreach (var entry in ReadBatch(snapshot, generation).Events) yield return entry;
            if (generation == snapshot.Generation) yield break;
        }
    }

    internal bool HasAudit(AuthoritySnapshot snapshot, string action, string job) =>
        ReadAudit(snapshot).Any(entry => entry.Action == action && entry.Job == job);

    internal AuthorityEventBatch ReadBatch(AuthoritySnapshot snapshot, long generation) => inspectionLease is null
        ? ReadBatchCore(snapshot, generation)
        : inspectionLease.UseExclusive(Root, () => ReadBatchCore(snapshot, generation));

    private AuthorityEventBatch ReadBatchCore(AuthoritySnapshot snapshot, long generation)
    {
        ValidateSnapshotOwner(snapshot);
        if (generation < 0 || generation > snapshot.Generation) throw new ArgumentOutOfRangeException(nameof(generation));
        var relative = AuthorityDocuments.RelativeFile(layout.EventsDirectory, generation);
        try
        {
            var bytes = ReadCommittedFile(relative);
            if (generation == snapshot.Generation)
                VerifyHash(bytes, snapshot.Head.Sha256[AuthorityDocuments.Events]);
            return DecodeBatch(bytes, generation);
        }
        catch (Exception error) when (IsReadError(error))
        {
            throw new AuthorityStoreException($"Could not read authority event generation {generation}.", error);
        }
    }

    internal string DataPath(string relative) => SafePath.ResolveInsideChecked(DirectoryPath, relative);

    private void ValidateSnapshotOwner(AuthoritySnapshot snapshot)
    {
        if (snapshot.Store != this) throw new ArgumentException("Snapshot belongs to another authority store.", nameof(snapshot));
    }

    private AuthoritySnapshot LoadSnapshot(bool request, bool includeCatalog, bool verifyCatalogBytes)
    {
        var head = ReadHead();
        AfterReadHead.Value?.Invoke(head.Generation);
        var catalogSourceBytes = 0;
        if (request)
        {
            var requested = new Dictionary<AuthorityArea, JsonElement>
            {
                [AuthorityArea.Auth] = ReadRequestArea(head, AuthorityArea.Auth, ref requestAuth, verifyBytes: false, out _)
            };
            if (includeCatalog)
                requested.Add(AuthorityArea.Catalog,
                    ReadRequestArea(head, AuthorityArea.Catalog, ref requestCatalog, verifyCatalogBytes, out catalogSourceBytes));
            ValidateRequestGeneration(head, includeCatalog);
            return new(this, head, requested, catalogSourceBytes);
        }

        var areas = new Dictionary<AuthorityArea, JsonElement>();
        foreach (var area in AuthorityDocuments.Areas)
        {
            areas.Add(area, ReadArea(head, area, out var size));
            if (area == AuthorityArea.Catalog) catalogSourceBytes = size;
        }
        VerifyCurrentEvents(head);
        return new(this, head, areas, catalogSourceBytes);
    }

    private AuthorityHead ReadHead()
    {
        var bytes = ReadCommittedFile("HEAD", maxBytes: 64 * 1024);
        lock (headGate)
        {
            if (cachedHead is { } cached && bytes.AsSpan().SequenceEqual(cached.Bytes)) return cached.Head;
            var head = AuthorityDocuments.Decode<AuthorityHead>(bytes);
            AuthorityDocuments.Validate(head, layout);
            if (!bytes.AsSpan().SequenceEqual(AuthorityDocuments.Encode(head)))
                throw new InvalidDataException("Authority HEAD is not in its canonical format.");
            var frozen = AuthorityDocuments.Freeze(head);
            cachedHead = (bytes, frozen);
            return frozen;
        }
    }

    private JsonElement ReadArea(AuthorityHead head, AuthorityArea area)
        => ReadArea(head, area, out _);

    private JsonElement ReadArea(AuthorityHead head, AuthorityArea area, out int size)
    {
        var name = AuthorityDocuments.Name(area);
        var relative = head.Files[name];
        var digest = head.Sha256[name];
        var content = ReadCommittedFile(relative);
        size = content.Length;
        VerifyHash(content, digest);
        var document = (area == AuthorityArea.Catalog ? catalogCache : cache).Parse(relative, digest, content);
        return ValidateCatalogFormat(head, area, document);
    }

    private JsonElement ReadRequestArea(AuthorityHead head, AuthorityArea area, ref RequestArea? slot, bool verifyBytes, out int size)
    {
        var name = AuthorityDocuments.Name(area);
        var key = (head.Files[name], head.Sha256[name]);
        try
        {
            if (!verifyBytes && Volatile.Read(ref slot) is { } current && current.Key == key)
            {
                // Only the authenticated HEAD reference identifies the verified content.
                // Continue checking that the selected file exists and its path is regular.
                _ = ResolveCommittedFile(key.Item1, requireFile: true);
                size = current.SourceBytes;
                return ValidateCatalogFormat(head, area, current.Document);
            }
            var document = ReadArea(head, area, out size);
            Volatile.Write(ref slot, size <= AuthorityAreaCache.ByteLimit ? new RequestArea(key, document, size) : null);
            return document;
        }
        catch { Volatile.Write(ref slot, null); throw; }
    }

    private static JsonElement ValidateCatalogFormat(AuthorityHead head, AuthorityArea area, JsonElement document)
    {
        if (area == AuthorityArea.Catalog && document.GetProperty("schemaVersion").GetInt32() != head.Schema)
            throw new InvalidDataException("Authority HEAD and Catalog formats differ.");
        return document;
    }

    private sealed record RequestArea((string Path, string Digest) Key, JsonElement Document, int SourceBytes);

    private void ValidateRequestGeneration(AuthorityHead head, bool catalogRead)
    {
        if (Volatile.Read(ref validatedRequestGeneration)?.HeadSha256 == head.HeadSha256) return;
        lock (requestGenerationGate)
        {
            if (validatedRequestGeneration?.HeadSha256 == head.HeadSha256) return;
            _ = ReadArea(head, AuthorityArea.Jobs);
            _ = ReadArea(head, AuthorityArea.Sequence);
            if (!catalogRead) _ = ReadArea(head, AuthorityArea.Catalog);
            VerifyCurrentEvents(head);
            if (validatedRequestGeneration is null || validatedRequestGeneration.Generation <= head.Generation)
                Volatile.Write(ref validatedRequestGeneration, head);
        }
    }

    private void VerifyCurrentEvents(AuthorityHead head)
    {
        var events = ReadCommittedFile(head.Files[AuthorityDocuments.Events]);
        VerifyHash(events, head.Sha256[AuthorityDocuments.Events]);
        DecodeBatch(events, head.Generation);
    }

    private static AuthorityEventBatch DecodeBatch(byte[] bytes, long generation)
    {
        var batch = AuthorityDocuments.ValidateBatch(AuthorityDocuments.Decode<AuthorityEventBatch>(bytes), generation);
        if (!bytes.AsSpan().SequenceEqual(AuthorityDocuments.Encode(batch)))
            throw new InvalidDataException("Authority event generation is not in its canonical format.");
        return batch;
    }

    private static void VerifyHash(byte[] bytes, string digest)
    {
        if (AuthorityDocuments.Hash(bytes) != digest)
            throw new InvalidDataException("Authority generation checksum is invalid.");
    }

    private byte[] ReadCommittedFile(string relative, int maxBytes = int.MaxValue)
        => ReadFile(ResolveCommittedFile(relative, requireFile: false), maxBytes);

    private string ResolveCommittedFile(string relative, bool requireFile)
    {
        var path = SafePath.ResolveInside(DirectoryPath, relative);
        // A single attribute lookup checks each component. File.Exists followed by GetAttributes
        // performs the same probe twice and suppresses access errors on the first probe.
        for (var component = path; component.Length > DirectoryPath.Length; component = Path.GetDirectoryName(component)!)
        {
            var attributes = Attributes(component);
            if ((attributes & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint)
                throw new IOException("Authority storage refuses linked directories.");
            if (requireFile && component == path &&
                (attributes is null || (attributes & FileAttributes.Directory) != 0))
                throw new FileNotFoundException("Referenced authority file is unavailable.", path);
        }
        return path;
    }

    private static byte[] ReadFile(string path, int maxBytes = int.MaxValue)
    {
        using var stream = AuthorityDisk.OpenReader(path);
        if (stream.Length > maxBytes) throw new InvalidDataException("Authority document exceeds its size limit.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("Authority file length changed while reading.");
        return bytes;
    }

    private bool CheckRoot(bool validateHistory = false) => CheckRoot(validateHistory, out _);

    private bool CheckRoot(bool validateHistory, out AuthoritySnapshot? validatedSnapshot, bool validatePending = false)
    {
        validatedSnapshot = null;
        try
        {
            var existingDirectory = Root;
            while (!Directory.Exists(existingDirectory))
            {
                if (Attributes(existingDirectory) is not null) throw new IOException("Authority root must be a directory.");
                existingDirectory = Path.GetDirectoryName(existingDirectory)
                    ?? throw new IOException("No existing parent for the authority root.");
            }
            RejectLink(existingDirectory);
            AuthorityDisk.EnsureSupportedFileSystem(existingDirectory);
            if (existingDirectory != Root) return false;

            var hasAuthority = Attributes(DirectoryPath) is not null;
            var names = Directory.EnumerateFileSystemEntries(Root).Select(path => Path.GetFileName(path)!).ToArray();
            foreach (var file in names)
                if (file.Equals("distribution.db", StringComparison.OrdinalIgnoreCase) ||
                    (file.Equals("distribution.db-shm", StringComparison.OrdinalIgnoreCase) ||
                        file.Equals("distribution.db-journal", StringComparison.OrdinalIgnoreCase)) ||
                    file.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase) ||
                    file.StartsWith("distribution.pre-v6-", StringComparison.OrdinalIgnoreCase) &&
                    file.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                    throw new AuthorityRootException(AuthorityRootKind.LegacyDatabase, "Legacy distribution database detected.");

            if (!hasAuthority)
            {
                // Read-only callers may observe publication after their first probe.
                if (Attributes(DirectoryPath) is not null) return CheckRoot(validateHistory, out validatedSnapshot);
                foreach (var marker in layout.ExistingDistributionMarkers ?? AuthorityLayout.Default.ExistingDistributionMarkers!)
                    if (Attributes(SafePath.ResolveInsideChecked(Root, marker)) is not null)
                    {
                        if (Attributes(DirectoryPath) is not null) return CheckRoot(validateHistory, out validatedSnapshot);
                        throw new AuthorityRootException(AuthorityRootKind.ExistingDistribution, "Distribution files exist without an authority HEAD.");
                    }
                if (names.Length == 0 || HasInitializationLayout(names) &&
                    (!validatePending || IsPendingInitialization(names))) return false;
                throw new AuthorityRootException(AuthorityRootKind.UnrecognizedLayout, "Existing files use an unrecognized distribution layout.");
            }
            RejectLink(DirectoryPath);
            AuthorityDisk.EnsureSupportedFileSystem(DirectoryPath);
            foreach (var name in dataDirectories)
            {
                var directory = DataPath(name);
                // Directory.Exists collapses sharing, access and missing-path errors into false.
                if (!File.GetAttributes(directory).HasFlag(FileAttributes.Directory))
                    throw new IOException($"Authority data path must be a directory: {name}.");
                AuthorityDisk.EnsureSupportedFileSystem(directory);
            }
            var snapshot = ReadSnapshot();
            if (validateHistory)
                for (long generation = 0; generation < snapshot.Generation; generation++)
                    ReadBatch(snapshot, generation);
            validatedSnapshot = snapshot;
            return true;
        }
        catch (AuthorityRootException) { throw; }
        catch (Exception error) when (error is AuthorityFileSystemException or PlatformNotSupportedException)
        {
            throw new AuthorityRootException(AuthorityRootKind.UnsupportedFileSystem, error.Message, error);
        }
        catch (Exception error) when (IsReadError(error))
        {
            throw new AuthorityRootException(AuthorityRootKind.Damaged, "Distribution authority root is damaged or inaccessible.", error);
        }
    }

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static void RejectLink(string path)
    {
        if ((Attributes(path) & FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint)
            throw new IOException("Authority storage refuses linked directories.");
    }

    private static bool IsReadError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException or OverflowException;

    private WriterLease AcquireWriter(bool exclusiveMaintenance, bool waitForWriter = true, bool opening = false)
    {
        BeforeAcquireWriter.Value?.Invoke();
        var maintenance = opening
            ? AuthorityDisk.RetryWindowsStartupSharing("authority-maintenance-open",
                () => DistributionMaintenanceLease.Acquire(Root, exclusiveMaintenance, create: false))
            : DistributionMaintenanceLease.Acquire(Root, exclusiveMaintenance, create: false);
        try { return new(this, OpenWriterFile(Root, waitForWriter), maintenance); }
        catch { maintenance.Dispose(); throw; }
    }

    private static FileStream OpenWriterFile(string root, bool waitForWriter = true)
    {
        var path = SafePath.ResolveInsideChecked(root, ".writer.lock");
        using var wait = DistributionPerformance.MeasurePhase("authority-writer-wait");
        if (!waitForWriter) return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(30)) { Thread.Sleep(20); }
            catch (IOException error)
            {
                // Recognize lock-specific native errors only at the writer lock acquisition site.
                if (OperatingSystem.IsWindows() && error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021) ||
                    OperatingSystem.IsLinux() && error.HResult == 11)
                    error.Data[WriterContention] = true;
                throw;
            }
        }
    }

    private AuthorityHead Publish(string directory, AuthorityHead previous, long generation, int schema,
        IReadOnlyDictionary<AuthorityArea, byte[]> updates, AuthorityEventBatch batch)
    {
        var files = new Dictionary<string, string>(previous.Files);
        var hashes = new Dictionary<string, string>(previous.Sha256);
        foreach (var (area, bytes) in updates) WriteGeneration(AuthorityDocuments.Name(area), bytes);
        WriteGeneration(AuthorityDocuments.Events, AuthorityDocuments.Encode(batch));

        var head = AuthorityDocuments.Seal(new(schema, generation, files, hashes, previous.Generation, ""));
        AuthorityDisk.Write(Path.Combine(directory, "HEAD"), AuthorityDocuments.Encode(head), head: true);
        AuthorityDisk.CompleteHeadPublication(directory, generation);
        return AuthorityDocuments.Freeze(head);

        void WriteGeneration(string area, byte[] bytes)
        {
            var relative = AuthorityDocuments.RelativeFile(layout.DirectoryFor(area), generation);
            AuthorityDisk.Write(SafePath.ResolveInsideChecked(directory, relative), bytes);
            files[area] = relative;
            hashes[area] = AuthorityDocuments.Hash(bytes);
        }
    }

    private void PrepareCleanup(AuthoritySnapshot snapshot, bool sweepReleaseMetadata = true)
    {
        // A preceding writer may have died after rename but before flushing the directory.
        // Keep every old reference and orphan until the currently visible HEAD is durable.
        AuthorityDisk.FlushDirectory(Root);
        AuthorityDisk.Reach(AuthorityBoundary.BeforeCleanupDirectoryFlush);
        AuthorityDisk.FlushDirectory(DirectoryPath);
        CleanOrphans(snapshot, sweepReleaseMetadata);
    }

    private void CleanOrphans(AuthoritySnapshot snapshot, bool sweepReleaseMetadata)
    {
        foreach (var area in generationDirectories)
        {
            var directory = DataPath(area);
            foreach (var file in Directory.EnumerateFiles(directory))
                if (IsTemporary(file) || AuthorityDocuments.TryGeneration(area, area + "/" + Path.GetFileName(file), out var generation) &&
                    generation > snapshot.Generation)
                    AuthorityDisk.TryDelete(file);
        }
        foreach (var file in Directory.EnumerateFiles(DirectoryPath))
            if (IsTemporary(file)) AuthorityDisk.TryDelete(file);
        // A sequence reservation does not publish release paths. Startup recovery and
        // publication still sweep metadata before a new publication can use its path.
        if (sweepReleaseMetadata) CleanMetadataOrphans(snapshot);
    }

    private void CleanMetadataOrphans(AuthoritySnapshot snapshot)
    {
        var catalog = snapshot.Get(AuthorityArea.Catalog);
        if (!catalog.TryGetProperty("releases", out var releases) || releases.ValueKind != JsonValueKind.Array) return;
        var live = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var release in releases.EnumerateArray())
        {
            // Integration owns the business schema. If it cannot be interpreted, preserve metadata.
            if (release.ValueKind != JsonValueKind.Object || !release.TryGetProperty("id", out var id) ||
                id.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(id.GetString())) return;
            live.Add(id.GetString()! + ".json");
        }
        var files = Directory.EnumerateFiles(ReleaseMetadataPath, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        });
        foreach (var file in files)
            if (IsTemporary(file) || file.EndsWith(".json", StringComparison.Ordinal) &&
                !live.Contains(Path.GetRelativePath(ReleaseMetadataPath, file).Replace(Path.DirectorySeparatorChar, '/')))
                AuthorityDisk.TryDelete(file);
    }

    private static bool IsTemporary(string path)
    {
        var name = Path.GetFileName(path);
        var marker = name.LastIndexOf(".tmp-", StringComparison.Ordinal);
        return marker > 0 && Guid.TryParseExact(name.AsSpan(marker + 5), "N", out _);
    }

    private Exception? RunMaintenance(AuthoritySnapshot snapshot)
    {
        try
        {
            projection.Update(snapshot);
            foreach (var area in AuthorityDocuments.Areas.Select(AuthorityDocuments.Name))
            {
                var retained = snapshot.Head.Files[area];
                var directory = layout.DirectoryFor(area);
                foreach (var file in Directory.EnumerateFiles(DataPath(directory)))
                {
                    var relative = directory + "/" + Path.GetFileName(file);
                    if (relative != retained && AuthorityDocuments.TryGeneration(directory, relative, out var generation) &&
                        generation < snapshot.Generation - PriorGenerationsToKeep)
                        AuthorityDisk.TryDelete(file);
                }
            }
            return null;
        }
        catch (Exception error) when (IsReadError(error)) { return error; }
    }

    internal sealed class WriterLease(AuthorityStore owner, FileStream writer, IDisposable? maintenance) : IDisposable
    {
        private readonly object gate = new();
        private bool disposed;
        private bool inUse;

        internal T Use<T>(AuthorityStore store, Func<T> operation)
        {
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (store != owner || inUse) throw new InvalidOperationException("Authority writer lease is mismatched or already in use.");
                inUse = true;
                try { return operation(); }
                finally { inUse = false; }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return;
                if (inUse) throw new InvalidOperationException("Cannot release an active authority writer lease.");
                disposed = true;
                try { writer.Dispose(); }
                finally { maintenance?.Dispose(); }
            }
        }
    }
}
