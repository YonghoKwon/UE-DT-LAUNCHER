using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher;

internal sealed partial record SimpleInstallLayout
{
    private const string WorkReceipt = "preparation.json";
    private const string WorkManifest = "preparation-manifest.json";
    private const string WorkSignature = "preparation-manifest.sig";
    private sealed record DetachedWork(string Attempt, string Generation, ReleaseSelection Release, string ManifestHash);

    internal ConcurrentDictionary<string, string> BeginDetachedWork(string work, string attempt,
        ReleaseSelection release, ManifestDocument manifest)
    {
        Directory.CreateDirectory(work);
        var owned = new ConcurrentDictionary<string, string>(SafePath.FileSystemComparer);
        var signature = manifest.SignatureDocument ?? throw new InvalidDataException("설치 준비에 필요한 배포 서명이 없습니다.");
        try
        {
            WriteProof(WorkManifest, manifest.Json);
            WriteProof(WorkSignature, signature);
            WriteProof(WorkReceipt, JsonSerializer.Serialize(
                new DetachedWork(attempt, Generation, release, ResumeCache.Digest(manifest.Json)), JsonFiles.Options));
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
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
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
        foreach (var work in Directory.EnumerateDirectories(workRoot).Take(64))
        {
            token.ThrowIfCancellationRequested();
            var attempt = Path.GetFileName(work);
            if (!Guid.TryParseExact(attempt, "N", out _)) continue;
            try
            {
                SafePath.EnsureNoReparsePoints(StateDirectory, work);
                var receipt = await ReadProofAsync(work, WorkReceipt, 8192, token);
                if (receipt is null) continue;
                var record = JsonSerializer.Deserialize<DetachedWork>(receipt, JsonFiles.Options);
                if (record?.Release is not { } previous || record.Attempt != attempt || record.Generation != Generation ||
                    record.ManifestHash is not { Length: 64 } || !record.ManifestHash.All(Uri.IsHexDigit) ||
                    previous.ProjectId != release.ProjectId || previous.Platform != release.Platform ||
                    IsShort && (previous.Environment != release.Environment || previous.Channel != release.Channel)) continue;
                previous.Validate();
                var ownedProof = new Dictionary<string, string>(SafePath.FileSystemComparer)
                {
                    [WorkReceipt] = ResumeCache.Digest(receipt)
                };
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
