using System.Collections.Concurrent;
using System.Text.Json;

namespace UeDtLauncher;

internal sealed partial record SimpleInstallLayout
{
    private const string WorkReceipt = "preparation.json";
    private sealed record DetachedWork(string Attempt, string Generation, ReleaseSelection Release, string ManifestHash);

    internal ConcurrentDictionary<string, string> BeginDetachedWork(string work, string attempt,
        ReleaseSelection release, string manifestHash)
    {
        Directory.CreateDirectory(work);
        var receipt = SafePath.ResolveInsideChecked(work, WorkReceipt);
        using (var output = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(output, new DetachedWork(attempt, Generation, release, manifestHash), JsonFiles.Options);
            output.Flush(flushToDisk: true);
        }
        if (OperatingSystem.IsLinux()) RuntimeStatePersistence.FlushLinuxDirectory(work);
        return new ConcurrentDictionary<string, string>(
            [new(WorkReceipt, Hashing.Sha256FileAsync(receipt).GetAwaiter().GetResult())], SafePath.FileSystemComparer);
    }

    // The live mutation lease is held. Only paths from this authenticated manifest and
    // metadata tied to the exact detached install identity are eligible for deletion.
    internal void RecoverDetachedWork(LauncherConfig config, ReleaseSelection release, LauncherManifest manifest,
        string manifestHash, Action<string> notice, CancellationToken token)
    {
        var workRoot = SafePath.ResolveInsideChecked(StateDirectory, "work");
        if (!Directory.Exists(workRoot)) return;
        foreach (var work in Directory.EnumerateDirectories(workRoot).Take(64))
        {
            token.ThrowIfCancellationRequested();
            var attempt = Path.GetFileName(work);
            if (!Guid.TryParseExact(attempt, "N", out _)) continue;
            try
            {
                SafePath.EnsureNoReparsePoints(StateDirectory, work);
                var receipt = SafePath.ResolveInsideChecked(work, WorkReceipt);
                if (!File.Exists(receipt) || new FileInfo(receipt).Length > 8192 ||
                    JsonFiles.ReadAsync<DetachedWork>(receipt, token).GetAwaiter().GetResult() !=
                        new DetachedWork(attempt, Generation, release, manifestHash)) continue;
                var staged = CreateDetachedStage(config, attempt);
                var stage = staged.InstallDir;
                var marker = ReadInstallation(stage);
                var payload = manifest.Files.ToDictionary(file => file.Path.Replace('\\', '/'), file => file.Sha256, SafePath.FileSystemComparer);
                var stagedPayload = payload.ToDictionary(file => "staging/" + file.Key, file => file.Value, SafePath.FileSystemComparer);
                if (marker is { } installed)
                {
                    if (installed.Stamp != attempt || installed.Release != release ||
                        !string.Equals(installed.ManifestSha256, manifestHash, StringComparison.OrdinalIgnoreCase) ||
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
                if (RuntimeStore.Read(staged) is { State: RuntimeState.Quiescent, Origin: "new-install" })
                    stagedPayload.Add("runtime-state.json", Hashing.Sha256FileAsync(RuntimeStore.RecordPath(staged), token).GetAwaiter().GetResult());
                if (RemoveOwnedFiles(work, stagedPayload, "staging", "backups") ||
                    Directory.EnumerateFileSystemEntries(work).SequenceEqual([receipt], SafePath.FileSystemComparer))
                {
                    RemoveOwnedFiles(work, new Dictionary<string, string>
                    {
                        [WorkReceipt] = Hashing.Sha256FileAsync(receipt, token).GetAwaiter().GetResult()
                    });
                    notice("중단된 설치의 준비 파일과 잠금 기록을 정리했습니다.");
                }
                else notice($"중단된 설치의 별도 준비 파일을 보존했습니다. {work}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                InvalidDataException or InvalidOperationException or JsonException)
            {
                notice($"중단된 설치의 준비 기록을 보존했습니다. {work}");
            }
        }
    }
}
