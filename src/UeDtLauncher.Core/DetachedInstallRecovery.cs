using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher;

internal sealed partial record SimpleInstallLayout
{
    private const string WorkReceipt = "preparation.json";
    private const string WorkReceiptDraft = "preparation.pending";
    private const string WorkManifest = "preparation-manifest.json";
    private const string WorkSignature = "preparation-manifest.sig";
    private const string WorkOwner = "preparation-owner.json";
    private static readonly TimeSpan UnpublishedGrace = TimeSpan.FromMinutes(5);
    private sealed record DetachedWork(string Attempt, string Generation, ReleaseSelection Release, string ManifestHash);
    private sealed record DetachedWorkOwner(string Attempt, string Generation, DateTimeOffset CreatedAtUtc);

    internal ConcurrentDictionary<string, string> BeginDetachedWork(string work, string attempt,
        ReleaseSelection release, ManifestDocument manifest)
    {
        if (OperatingSystem.IsLinux()) LinuxFileAccess.CreatePrivateDirectory(work);
        else Directory.CreateDirectory(work);
        var owned = new ConcurrentDictionary<string, string>(SafePath.FileSystemComparer);
        var signature = manifest.SignatureDocument ?? throw new InvalidDataException("설치 준비에 필요한 배포 서명이 없습니다.");
        try
        {
            WriteProof(WorkOwner, JsonSerializer.Serialize(
                new DetachedWorkOwner(attempt, Generation, DateTimeOffset.UtcNow), JsonFiles.Options));
            WriteProof(WorkManifest, manifest.Json);
            WriteProof(WorkSignature, signature);
            WriteProof(WorkReceiptDraft, JsonSerializer.Serialize(
                new DetachedWork(attempt, Generation, release, ResumeCache.Digest(manifest.Json)), JsonFiles.Options));
            File.Move(SafePath.ResolveInsideChecked(work, WorkReceiptDraft), SafePath.ResolveInsideChecked(work, WorkReceipt));
            owned.TryRemove(WorkReceiptDraft, out var receiptHash);
            owned.TryAdd(WorkReceipt, receiptHash!);
            if (OperatingSystem.IsLinux()) RuntimeStatePersistence.FlushLinuxDirectory(work);
            return owned;
        }
        catch
        {
            RemoveOwnedFiles(work, owned);
            throw;
        }

        void WriteProof(string name, string content)
        {
            var path = SafePath.ResolveInsideChecked(work, name);
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None
            };
            if (OperatingSystem.IsLinux()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var output = new FileStream(path, options);
            output.Write(Encoding.UTF8.GetBytes(content));
            output.Flush(flushToDisk: true);
            owned.TryAdd(name, ResumeCache.Digest(content));
        }
    }

    // The live mutation lease is held. Only paths from this authenticated manifest and
    // metadata tied to the exact detached install identity are eligible for deletion.
    internal async Task RecoverDetachedWorkAsync(LauncherConfig config, ReleaseSelection release, ManifestDocument current,
        HttpClient http, Action<string> notice, CancellationToken token)
    {
        var workRoot = SafePath.ResolveInsideChecked(StateDirectory, "work");
        if (!Directory.Exists(workRoot) || File.Exists(JournalPath)) return;
        var currentHash = ResumeCache.Digest(current.Json);
        var legacyProofs = new Dictionary<ReleaseSelection, ManifestDocument> { [release] = current };
        foreach (var work in Directory.EnumerateDirectories(workRoot))
        {
            token.ThrowIfCancellationRequested();
            var attempt = Path.GetFileName(work);
            if (!Guid.TryParseExact(attempt, "N", out _)) continue;
            try
            {
                SafePath.EnsureNoReparsePoints(StateDirectory, work);
                var receipt = await ReadProofAsync(work, WorkReceipt, 8192, token);
                var ownerJson = await ReadProofAsync(work, WorkOwner, 8192, token);
                var owner = ReadOwner(ownerJson, attempt);
                if (receipt is null)
                {
                    if (owner is not null && DateTimeOffset.UtcNow - owner.CreatedAtUtc >= UnpublishedGrace)
                        await RecoverUnpublishedWorkAsync(config, work, attempt, ResumeCache.Digest(ownerJson!), notice, token);
                    continue;
                }
                var record = JsonSerializer.Deserialize<DetachedWork>(receipt, JsonFiles.Options);
                if (record?.Release is not { } previous || record.Attempt != attempt || record.Generation != Generation ||
                    record.ManifestHash is not { Length: 64 } || !record.ManifestHash.All(Uri.IsHexDigit) ||
                    previous.ProjectId != release.ProjectId || previous.Platform != release.Platform ||
                    IsTrackScoped && (previous.Environment != release.Environment || previous.Channel != release.Channel)) continue;
                previous.Validate();
                var ownedProof = new Dictionary<string, string>(SafePath.FileSystemComparer)
                {
                    [WorkReceipt] = ResumeCache.Digest(receipt)
                };
                if (owner is not null)
                    ownedProof.Add(WorkOwner, ResumeCache.Digest(ownerJson!));
                var previousConfig = config.CopyForSimpleWork();
                previousConfig.SelectedRelease = previous;
                previousConfig.Channel = previous.Channel;
                previousConfig.Environment = previous.Environment;
                previousConfig.ResolvedReleaseVersion = previous.Version;
                var json = await ReadProofAsync(work, WorkManifest, config.Security.MaxManifestBytes, token);
                var signature = await ReadProofAsync(work, WorkSignature, config.Security.MaxSignatureBytes, token);
                LauncherManifest manifest;
                if (json is not null || signature is not null)
                {
                    if (json is null || signature is null || ResumeCache.Digest(json) != record.ManifestHash ||
                        !await DetachedSignatureVerifier.VerifyDocumentAsync(json, signature, config.ManifestPublicKeyPath, previousConfig, token))
                        throw new InvalidDataException("중단된 설치의 배포 서명을 확인할 수 없습니다.");
                    manifest = JsonSerializer.Deserialize<LauncherManifest>(json, JsonFiles.Options)
                        ?? throw new InvalidDataException("중단된 설치의 배포 정보를 확인할 수 없습니다.");
                    LauncherEngine.ValidateManifest(manifest, previousConfig);
                    ownedProof.Add(WorkManifest, record.ManifestHash);
                    ownedProof.Add(WorkSignature, ResumeCache.Digest(signature));
                }
                else if (previous == release && record.ManifestHash == currentHash)
                    manifest = current.Manifest;
                else
                {
                    if (!legacyProofs.TryGetValue(previous, out var proof))
                    {
                        previousConfig.VersionPolicy = "exact";
                        previousConfig.RequestedVersion = previous.Version;
                        var catalog = config.AuthenticatedCatalog ?? throw new InvalidDataException("서명 배포 목록을 확인할 수 없습니다.");
                        var entry = CatalogResolver.SelectRelease(catalog, previousConfig);
                        previousConfig.ManifestUrl = entry.ManifestUrl;
                        previousConfig.ManifestSignatureUrl = entry.ManifestSignatureUrl;
                        proof = await ManifestDownloader.DownloadAsync(previousConfig, http, cancellationToken: token);
                        legacyProofs.Add(previous, proof);
                    }
                    if (!proof.SignatureVerified || ResumeCache.Digest(proof.Json) != record.ManifestHash)
                        throw new InvalidDataException("중단된 설치의 배포 서명을 확인할 수 없습니다.");
                    manifest = proof.Manifest;
                }
                RejectMetadataPaths(manifest);
                var staged = CreateDetachedStage(config, attempt);
                PortableInstallTopology.CheckBound(config, this, staged.InstallDir);
                var runtime = RuntimeStore.Read(staged);
                if (runtime is not null && runtime is not { State: RuntimeState.Quiescent, Origin: "new-install" })
                    continue;
                var stage = staged.InstallDir;
                var marker = ReadInstallation(stage);
                var payload = manifest.Files.ToDictionary(file => file.Path.Replace('\\', '/'), file => file.Sha256, SafePath.FileSystemComparer);
                var stagedPayload = payload.ToDictionary(file => "staging/" + file.Key, file => file.Value, SafePath.FileSystemComparer);
                if (marker is { } installed)
                {
                    if (installed.Stamp != attempt || installed.Release != previous ||
                        !string.Equals(installed.ManifestSha256, record.ManifestHash, StringComparison.OrdinalIgnoreCase) ||
                        !TryRemoveRetired(stage))
                    {
                        notice($"중단된 준비 폴더의 파일을 보존했습니다. {stage}");
                        continue;
                    }
                }
                else if (!RemoveOwnedFiles(stage, payload))
                {
                    notice($"중단된 준비 폴더의 별도 파일을 보존했습니다. {stage}");
                    continue;
                }
                var lockPath = SafePath.ResolveInsideChecked(work, "update.lock");
                if (File.Exists(lockPath) && new FileInfo(lockPath).Length == 0)
                    stagedPayload.Add("update.lock", ResumeCache.Digest(""));
                if (runtime is not null)
                    stagedPayload.Add("runtime-state.json", await Hashing.Sha256FileAsync(RuntimeStore.RecordPath(staged), token));
                RemoveOwnedFiles(work, stagedPayload, "staging", "backups");
                if (Directory.EnumerateFileSystemEntries(work).All(path => ownedProof.ContainsKey(Path.GetFileName(path))) &&
                    RemoveOwnedFiles(work, ownedProof))
                {
                    notice("중단된 설치의 준비 파일과 잠금 기록을 정리했습니다.");
                }
                else notice($"중단된 설치의 별도 준비 파일을 보존했습니다. {work}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                InvalidDataException or InvalidOperationException or JsonException or CryptographicException or
                HttpRequestException or ArgumentException or FormatException)
            {
                notice($"중단된 설치의 준비 기록을 보존했습니다. {work}");
            }
        }
    }

    private DetachedWorkOwner? ReadOwner(string? json, string attempt) =>
        json is not null && JsonSerializer.Deserialize<DetachedWorkOwner>(json, JsonFiles.Options) is { } owner &&
        owner.Attempt == attempt && owner.Generation == Generation && owner.CreatedAtUtc != default ? owner : null;

    private async Task RecoverUnpublishedWorkAsync(LauncherConfig config, string work, string attempt, string ownerHash,
        Action<string> notice, CancellationToken token)
    {
        var (_, stage, _) = DetachedStagePaths(attempt);
        SimpleFolderSwap.RequireAbsent(stage);
        var limits = new Dictionary<string, long>(SafePath.FileSystemComparer)
        {
            [WorkOwner] = 8192, [WorkReceiptDraft] = 8192,
            [WorkManifest] = config.Security.MaxManifestBytes, [WorkSignature] = config.Security.MaxSignatureBytes
        };
        // A detached engine starts only after the receipt is published. The private owner
        // record can authorize these regular proof files, even if a write was interrupted.
        var owned = new Dictionary<string, string>(SafePath.FileSystemComparer);
        foreach (var path in Directory.EnumerateFileSystemEntries(work))
        {
            token.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (!limits.TryGetValue(name, out var limit) ||
                (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                new FileInfo(path).Length > limit) return;
            owned.Add(name, await Hashing.Sha256FileAsync(path, token));
        }
        if (!owned.Remove(WorkOwner, out var actualOwnerHash) || actualOwnerHash != ownerHash) return;
        RemoveOwnedFiles(work, owned);
        if (Directory.EnumerateFileSystemEntries(work).All(path => SafePath.FileSystemComparer.Equals(Path.GetFileName(path), WorkOwner)) &&
            RemoveOwnedFiles(work, new Dictionary<string, string> { [WorkOwner] = ownerHash }))
            notice("중단된 설치의 준비 기록을 정리했습니다.");
    }

    private static async Task<string?> ReadProofAsync(string work, string name, long limit, CancellationToken token)
    {
        var path = SafePath.ResolveInsideChecked(work, name);
        if (!File.Exists(path)) return null;
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > limit) throw new InvalidDataException("설치 준비 기록이 너무 큽니다.");
        var bytes = new byte[checked((int)input.Length)];
        await input.ReadExactlyAsync(bytes, token);
        if (input.ReadByte() != -1) throw new InvalidDataException("설치 준비 기록이 바뀌었습니다.");
        return Encoding.UTF8.GetString(bytes);
    }
}
