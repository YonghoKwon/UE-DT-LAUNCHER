namespace UeDtLauncher.Distribution.Authority;

internal sealed partial class AuthorityStore
{
    private const string InitializationDirectory = ".authority-init.v1";
    private const string OwnerMarkerPrefix = ".bootstrap-owner.tmp-";
    private string InitializationPath => Path.Combine(Root, InitializationDirectory);

    internal const string InitializationFailurePhase = "AuthorityInitializationPhase";

    private bool Initialize(Action<AuthoritySnapshot>? validate, Action? prepareStore)
    {
        var phase = "volume";
        try { return InitializeCore(validate, prepareStore, ref phase); }
        catch (Exception error)
        {
            error.Data[InitializationFailurePhase] = phase;
            throw;
        }
    }

    private bool InitializeCore(Action<AuthoritySnapshot>? validate, Action? prepareStore, ref string phase)
    {
        // Bootstrap also needs to serialize the preflight that precedes any on-disk lock.
        // In particular, a contender must not open staged paths while NTFS moves them.
        try { AuthorityDisk.EnsureSupportedFileSystem(Root); }
        catch (AuthorityFileSystemException error)
        {
            throw new AuthorityRootException(AuthorityRootKind.UnsupportedFileSystem, error.Message, error);
        }
        catch (Exception error) when (IsReadError(error))
        {
            throw new AuthorityRootException(AuthorityRootKind.Damaged, "Distribution authority root is damaged or inaccessible.", error);
        }
        phase = "gate";
        using var bootstrap = AuthorityDisk.LockInitialization(Root);
        phase = "preflight-mounts";
        CheckInitializationMounts(includeStaging: true);
        phase = "preflight-layout";
        if (CheckRoot(validateHistory: false, out _, validatePending: true)) return false;

        // Reserve the workspace before creating locks. The directory's name and contents
        // distinguish an interrupted bootstrap from a foreign root with lock files.
        var staging = InitializationPath;
        phase = "reserve";
        AuthorityDisk.ReserveInitializationDirectory(staging);
        AuthorityDisk.FlushDirectory(Root);
        AuthorityDisk.Reach(AuthorityBoundary.InitializationReserved);

        phase = "writer";
        using var writer = AcquireWriter(exclusiveMaintenance: false, opening: true);
        phase = "reserved-layout";
        CheckInitializationMounts(includeStaging: true);
        if (CheckRoot(validateHistory: false, out _, validatePending: true)) return false;

        phase = "owner";
        var owner = InitializationOwner(staging);
        if (owner is null)
        {
            // The empty marker is created atomically. Its nonce identifies exactly
            // which scratch files belong to this initialization across restarts.
            owner = Guid.NewGuid().ToString("N");
            using (File.Open(Path.Combine(staging, OwnerMarkerPrefix + owner), FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { }
            AuthorityDisk.FlushDirectory(staging);
        }
        phase = "documents";
        foreach (var name in dataDirectories) Directory.CreateDirectory(Path.Combine(staging, name));
        var documents = InitialDocuments();
        foreach (var (relative, bytes) in documents)
        {
            if (relative == "HEAD") continue;
            var path = SafePath.ResolveInsideChecked(staging, relative);
            // CheckRoot verified any existing final file against the canonical generation zero.
            if (!File.Exists(path)) AuthorityDisk.Write(path, bytes, initializationOwner: owner);
        }
        // Re-sync directories for resumed files as well as new files before publishing.
        foreach (var name in dataDirectories) AuthorityDisk.FlushDirectory(Path.Combine(staging, name));
        var headPath = Path.Combine(staging, "HEAD");
        if (!File.Exists(headPath)) AuthorityDisk.Write(headPath, documents["HEAD"], head: true, initializationOwner: owner);
        AuthorityDisk.FlushDirectory(staging);
        AuthorityDisk.Reach(AuthorityBoundary.InitializationPrepared);
        phase = "publish";
        AuthorityDisk.PublishInitializationDirectory(staging, DirectoryPath, RevalidatePreparedStage);
        try
        {
            AuthorityDisk.Reach(AuthorityBoundary.InitializationPublished);
            AuthorityDisk.FlushDirectory(Root);
        }
        catch (IOException error) { throw new AuthorityCommitDurabilityException(0, error); }

        // The first open is part of initialization. Reopening the maintenance and
        // writer locks here would expose a gap after generation zero was published.
        phase = "complete-open";
        CheckInitializationMounts();
        var snapshot = RequireOpenSnapshot(validateHistory: true);
        validate?.Invoke(snapshot);
        CompleteOpen(writer, prepareStore);
        return true;

        void RevalidatePreparedStage()
        {
            CheckInitializationMounts(includeStaging: true);
            if (!IsOrdinaryDirectory(staging) || InitializationOwner(staging) != owner ||
                CheckRoot(validateHistory: false, out _, validatePending: true) ||
                dataDirectories.Any(name => !IsOrdinaryDirectory(Path.Combine(staging, name))) ||
                documents.Keys.Any(relative => Attributes(SafePath.ResolveInsideChecked(staging, relative)) is null))
                throw new AuthorityRootException(AuthorityRootKind.UnrecognizedLayout,
                    "The prepared authority layout changed before publication.");
        }
    }

    private void CheckInitializationMounts(bool includeStaging = false)
    {
        if (!IsOrdinaryDirectory(Root)) return;
        if (includeStaging || Attributes(DirectoryPath) is not null)
            CheckInitializationMount(InitializationPath, "initialization staging");
        CheckInitializationMount(DirectoryPath, "authority");
    }

    private void CheckInitializationMount(string path, string component)
    {
        if ((Attributes(path) & FileAttributes.Directory) != FileAttributes.Directory) return;
        var rootMount = AuthorityDisk.DirectoryMountId(Root)
            ?? throw new DirectoryNotFoundException("The configured store root is unavailable for mount identification.");
        var mount = AuthorityDisk.DirectoryMountId(path);
        if (mount is null)
        {
            if (Attributes(path) is null) return;
            throw new IOException($"The {component} directory mount could not be identified.");
        }
        if (mount != rootMount)
            throw new AuthorityRootException(AuthorityRootKind.MountMismatch,
                $"The {component} directory must be on the same mount as the configured store root.");
    }

    private static bool HasInitializationLayout(string[] names) =>
        names.Contains(InitializationDirectory, StringComparer.Ordinal) &&
        names.All(name => name is InitializationDirectory or ".maintenance.lock" or ".writer.lock");

    private bool IsPendingInitialization(string[] names)
    {
        var staging = InitializationPath;
        if (!IsOrdinaryDirectory(staging)) return false;
        var documents = InitialDocuments();
        var entries = Directory.GetFileSystemEntries(staging);
        var owner = InitializationOwner(staging);
        if (owner is null && entries.Length != 0) return false;
        foreach (var path in entries)
        {
            var name = Path.GetFileName(path);
            if (owner is not null && name == OwnerMarkerPrefix + owner) continue;
            if (dataDirectories.Contains(name, StringComparer.Ordinal))
            {
                if (!IsOrdinaryDirectory(path)) return false;
                CheckInitializationMount(path, "initialization data");
                foreach (var file in Directory.EnumerateFileSystemEntries(path))
                    if (!IsInitialFile(file, name + "/" + Path.GetFileName(file), documents, owner)) return false;
            }
            else if (!IsInitialFile(path, name, documents, owner)) return false;
        }
        // These names may exist only as ordinary empty locks created after the reservation.
        return names.Where(name => name != InitializationDirectory).All(name => IsEmptyLock(Path.Combine(Root, name)));
    }

    private static string? InitializationOwner(string staging)
    {
        var markers = Directory.GetFileSystemEntries(staging, OwnerMarkerPrefix + "*");
        if (markers.Length != 1 || !IsEmptyLock(markers[0]) || !AuthorityDisk.MatchesInitializationPrefix(markers[0], [])) return null;
        var name = Path.GetFileName(markers[0]);
        var nonce = name.AsSpan(OwnerMarkerPrefix.Length);
        return name.StartsWith(OwnerMarkerPrefix, StringComparison.Ordinal) && Guid.TryParseExact(nonce, "N", out _)
            ? nonce.ToString() : null;
    }

    private static bool IsInitialFile(string path, string relative, IReadOnlyDictionary<string, byte[]> documents, string? owner)
    {
        if (documents.TryGetValue(relative, out var bytes))
            return Attributes(path) is { } committed && (committed & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 &&
                new FileInfo(path).Length == bytes.Length && ReadFile(path, bytes.Length).AsSpan().SequenceEqual(bytes);

        if (owner is null || !IsTemporary(relative)) return false;
        var stem = relative[..relative.LastIndexOf(".tmp-", StringComparison.Ordinal)];
        var ownershipSuffix = ".init-" + owner;
        if (!stem.EndsWith(ownershipSuffix, StringComparison.Ordinal) ||
            !documents.TryGetValue(stem[..^ownershipSuffix.Length], out bytes)) return false;
        var attributes = Attributes(path);
        return attributes is { } temporary && (temporary & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 &&
            AuthorityDisk.MatchesInitializationPrefix(path, bytes);
    }

    private static bool IsOrdinaryDirectory(string path) => (Attributes(path) &
        (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    private static bool IsEmptyLock(string path) => Attributes(path) is { } attributes &&
        (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 && new FileInfo(path).Length == 0;

    private Dictionary<string, byte[]> InitialDocuments()
    {
        var areas = AuthorityDocuments.Areas.ToDictionary(AuthorityDocuments.Name,
            area => AuthorityDocuments.Encode(AuthorityDocuments.Empty(area)), StringComparer.Ordinal);
        areas.Add(AuthorityDocuments.Events, AuthorityDocuments.Encode(AuthorityDocuments.MakeBatch(0, [])));
        var files = areas.ToDictionary(pair => pair.Key,
            pair => AuthorityDocuments.RelativeFile(layout.DirectoryFor(pair.Key), 0), StringComparer.Ordinal);
        var hashes = areas.ToDictionary(pair => pair.Key, pair => AuthorityDocuments.Hash(pair.Value), StringComparer.Ordinal);
        var head = AuthorityDocuments.Seal(new(AuthorityDocuments.Schema, 0, files, hashes, null, ""));
        var documents = areas.ToDictionary(pair => files[pair.Key], pair => pair.Value, StringComparer.Ordinal);
        documents.Add("HEAD", AuthorityDocuments.Encode(head));
        return documents;
    }

    private void RemoveEmptyInitializationDirectory()
    {
        // Recover an empty workspace left by an older initializer after publication.
        if (!IsOrdinaryDirectory(InitializationPath) || Directory.EnumerateFileSystemEntries(InitializationPath).Any()) return;
        Directory.Delete(InitializationPath);
        AuthorityDisk.FlushDirectory(Root);
    }
}
