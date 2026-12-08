using System.Runtime.Versioning;
using System.Text.Json.Nodes;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    [SupportedOSPlatform("linux")]
    private sealed class AdoptionStage : IDisposable
    {
        private readonly string root, work, payload, stateTarget;
        private readonly LauncherConfig target;
        private readonly FileLogger log;
        private readonly LinuxFileAccess.Identity workIdentity;
        private readonly LinuxFileAccess.Identity? originalRoot;
        private readonly List<(string Path, LinuxFileAccess.Identity Identity)> parents = [];
        private string? stateWork, servicePath, receiptPath, configPath;
        private LinuxFileAccess.Identity? serviceIdentity;
        private LinuxFileAccess.Identity stateWorkIdentity;
        private AdoptionIntent? receipt;
        private ManifestDocument? signedManifest;
        private bool publishedContents, resuming;
        internal bool Complete { get; set; }

        internal AdoptionStage(string root, LauncherConfig target, FileLogger log, AdoptionIntent? existing = null)
        {
            this.root = root;
            this.target = target;
            this.log = log;
            if (existing is null)
            {
                var destination = LinuxAdoptionPath.Inspect(root);
                originalRoot = destination.Exists ? LinuxFileAccess.InspectDirectory(root) : null;
                work = CreateWork(destination.Anchor);
                workIdentity = LinuxFileAccess.InspectDirectory(work);
            }
            else
            {
                work = existing.Work;
                workIdentity = existing.WorkIdentity;
                stateWork = existing.StateWork;
                stateWorkIdentity = existing.StateWorkIdentity;
                originalRoot = existing.ExistingRoot;
                if (!IsWork(work) || !IsWork(stateWork) ||
                    !SafePath.IsInside(Path.GetDirectoryName(work)!, root, StringComparison.Ordinal) ||
                    WorkInsideDestination && originalRoot is null ||
                    !WorkInsideDestination && SafePath.IsInside(root, work, StringComparison.Ordinal) ||
                    Path.GetDirectoryName(stateWork) != Path.TrimEndingDirectorySeparator(target.StateRootDir) ||
                    !SameDirectory(work, workIdentity) || !SameDirectory(stateWork, stateWorkIdentity))
                    throw new IOException("전환 미완료 준비 폴더를 확인할 수 없습니다. 해당 폴더는 보존합니다.");
                receipt = existing;
                resuming = true;
            }
            payload = Path.Combine(work, "payload");
            stateTarget = Path.GetDirectoryName(RuntimeStore.RecordPath(target))!;
        }

        private bool WorkInsideDestination => Path.GetDirectoryName(work) == root;

        internal bool DestinationHasFiles()
        {
            if (originalRoot is { } identity) RequireIdentity(root, identity);
            if (!Directory.Exists(root)) return false;
            if (!WorkInsideDestination) return true; // A different process created an initially absent destination.
            RequireIdentity(work, workIdentity);
            return Directory.EnumerateFileSystemEntries(root).Any(path => path != work);
        }

        internal async Task PrepareAsync(ManifestDocument signed, CancellationToken token)
        {
            signedManifest = signed;
            stateWork = CreateWork(target.StateRootDir);
            stateWorkIdentity = LinuxFileAccess.InspectDirectory(stateWork);
            var state = Path.Combine(stateWork, "state");
            Directory.CreateDirectory(state);
            Directory.CreateDirectory(payload);
            var install = target.SimpleLayout is null ? SafePath.ResolveInside(payload, target.SelectedRelease!.ReleaseId) : payload;
            Directory.CreateDirectory(install);
            var build = target.CopyForSimpleWork();
            build.SimpleLayout = null;
            build.RuntimeData = null;
            build.InstallDir = install;
            build.StagingDir = Path.Combine(work, "download");
            build.SimpleResumeCacheDirectory = Path.Combine(work, "resume-cache");
            build.BackupDir = Path.Combine(work, "engine", "backups");
            build.InstallStatePath = Path.Combine(work, "engine", "install-state.json");
            build.InstalledManifestPath = Path.Combine(work, "engine", "installed-manifest.json");
            build.AppPidPath = Path.Combine(work, "engine", "app.pid");
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            using var engine = new LauncherEngine(build, fileLogger: log, echoToConsole: false);
            using (var prepared = await engine.PrepareAsync(token))
                engine.MaterializeSimpleStage(prepared, files, token);
            var installState = engine.CreateInstallState(signed.Manifest, signed.Json, null, new Dictionary<string, string>(), []);
            var check = target.CopyForSimpleWork();
            check.InstallDir = install;
            if (target.SimpleLayout is { } simple)
            {
                check.SimpleLayout = simple with { Root = install, StateDirectory = state };
                check.InstalledManifestPath = SimpleInstallLayout.ManifestPath(install);
                check.InstallStatePath = SimpleInstallLayout.StatePath(install);
                simple.MarkStage(build, Guid.NewGuid().ToString("N"), signed.Json, installState, files);
            }
            else
            {
                check.InstalledManifestPath = Path.Combine(state, "installed-manifest.json");
                check.InstallStatePath = Path.Combine(state, "install-state.json");
                await JsonFiles.WriteAsync(check.InstalledManifestPath, signed.Manifest, overwrite: false, token);
                await JsonFiles.WriteAsync(check.InstallStatePath, installState, overwrite: false, token);
            }
            RuntimeStatePersistence.WriteSnapshot(Path.Combine(state, "runtime-state.json"), new RuntimeRecord
            {
                InstallationId = RuntimeStore.InstallationId(target), State = RuntimeState.Quiescent, Origin = "new-install"
            });
            if ((await PortableInstallAudit.VerifyAsync(check, signed, token)).Count != 0)
                throw new InvalidDataException("준비한 설치가 서명 배포와 일치하지 않습니다.");
        }

        internal void PrepareServiceState(ServiceRuntimeSnapshot previous, string generation, JsonObject updated)
        {
            var key = RuntimeServiceState.StageRelocation(target, previous, generation);
            servicePath = RuntimeServiceState.SnapshotPath(target);
            serviceIdentity = LinuxFileAccess.InspectDirectory(Path.GetDirectoryName(servicePath)!);
            UpdateMap(updated, "portableServiceStateGenerations", key, JsonValue.Create(generation)!);
        }

        internal void Record(string path, string settings, string layout, string generation, string original, string replacement,
            ManifestDocument signed)
        {
            receiptPath = path;
            configPath = settings;
            signedManifest = signed;
            if (receipt is not null) return;
            LinuxAdoptionPath.RequireSafeTarget(root);
            var destination = LinuxAdoptionPath.Inspect(root);
            if (!destination.Writable) throw new UnauthorizedAccessException("설치 폴더에 쓸 권한이 없습니다.");
            if (DestinationHasFiles())
                throw new IOException("설치 폴더에 새 파일이 있습니다. 파일을 보존했습니다.");
            var project = target.SimpleLayout is null && originalRoot.HasValue
                ? LinuxFileAccess.InspectDirectory(Path.Combine(payload, target.SelectedRelease!.ProjectId))
                : (LinuxFileAccess.Identity?)null;
            var prepared = new AdoptionIntent(root, layout, target.SelectedRelease!, generation, ResumeCache.Digest(signed.Json),
                original, replacement, work, workIdentity, stateWork!, stateWorkIdentity,
                LinuxFileAccess.InspectDirectory(Path.Combine(stateWork!, "state")), LinuxFileAccess.InspectDirectory(payload),
                originalRoot, project);
            JsonFiles.WriteAsync(path, prepared, overwrite: false).GetAwaiter().GetResult();
            receipt = prepared;
            RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(path)!);
        }

        internal IReadOnlyList<string> Publish(CancellationToken token)
        {
            var pending = receipt!;
            LinuxAdoptionPath.RequireSafeTarget(root);
            LinuxAdoptionPath.Inspect(root);
            EnsureParents(Path.GetDirectoryName(root)!);
            EnsureParents(Path.GetDirectoryName(stateTarget)!);
            var state = Path.Combine(stateWork!, "state");
            MoveDirectory(state, stateTarget, pending.StateIdentity);
            if (pending.ExistingRoot is { } original)
            {
                RequireIdentity(root, original);
                RequireIdentity(payload, pending.PayloadIdentity);
                foreach (var entry in Directory.EnumerateFileSystemEntries(payload).ToArray())
                {
                    token.ThrowIfCancellationRequested();
                    RequireIdentity(root, original);
                    SafePath.EnsureNoReparsePoints("/", entry);
                    LinuxFileAccess.PublishEntry(entry, Path.Combine(root, Path.GetFileName(entry)));
                    publishedContents = true;
                }
                RequireIdentity(root, original);
            }
            else
            {
                MoveDirectory(payload, root, pending.PayloadIdentity);
                publishedContents = true;
            }
            var changes = VerifyPublished(token, allowRepairHandoff: resuming);
            RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(stateTarget)!);
            RuntimeStatePersistence.FlushLinuxDirectory(root);
            RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(root)!);
            return changes;
        }

        internal IReadOnlyList<string> VerifyPublished(CancellationToken token, bool allowRepairHandoff = false)
        {
            var pending = receipt!;
            RequireIdentity(root, pending.ExistingRoot ?? pending.PayloadIdentity);
            RequireIdentity(stateTarget, pending.StateIdentity);
            if (WorkInsideDestination) RequireIdentity(work, workIdentity);
            var findings = PortableInstallAudit.InspectAsync(target, signedManifest!, token,
                WorkInsideDestination ? work : null).GetAwaiter().GetResult();
            if (RuntimeStore.Read(target) is not { State: RuntimeState.Quiescent, Origin: "new-install" } ||
                findings.Markers.Count != 0)
                throw new IOException("전환 미완료 설치가 서명 배포와 일치하지 않습니다. 파일을 보존했습니다.");
            var changes = findings.Files.ToList();
            if (target.SimpleLayout is null)
                for (var child = target.InstallDir; child != root; child = Path.GetDirectoryName(child)!)
                    changes.AddRange(Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(child)!)
                        .Where(path => path != child && (!WorkInsideDestination || path != work))
                        .Select(path => "추가 파일 · " + Path.GetRelativePath(root, path)));
            if (changes.Count != 0 && !allowRepairHandoff)
                throw new IOException("설치 파일이 서명 배포와 일치하지 않습니다. 파일을 보존했습니다.");
            return changes;
        }

        public void Dispose()
        {
            if (!Complete)
            {
                if (receipt is { } pending)
                {
                    try
                    {
                        if (resuming) throw new IOException("전환 재시도를 완료하지 못했습니다.");
                        using (var current = LinuxFileAccess.OpenRegularRead(configPath!))
                            if (!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(current))
                                .Equals(pending.SourceConfig, StringComparison.OrdinalIgnoreCase))
                                throw new IOException("설정 파일이 바뀌었습니다.");
                        if (publishedContents)
                        {
                            VerifyPublished(CancellationToken.None);
                            if (pending.ExistingRoot is null) Quarantine(root, pending.PayloadIdentity);
                            else if (pending.ProjectIdentity is { } project)
                                Quarantine(Path.Combine(root, target.SelectedRelease!.ProjectId), project, Path.GetDirectoryName(root)!);
                            else throw new IOException("기존 폴더에 게시한 파일을 보존합니다.");
                        }
                        if (SameDirectory(stateTarget, pending.StateIdentity)) Quarantine(stateTarget, pending.StateIdentity);
                        RemoveReceipt();
                    }
                    catch (Exception error) when (LauncherUpdateStartup.Expected(error))
                    {
                        const string message = "전환 미완료 · 파일을 보존했습니다. 같은 adopt --apply 명령을 다시 실행하세요.";
                        log.Log(LauncherLogLevel.Warning, "Adopt", message, exception: error);
                        Console.Error.WriteLine(message);
                        return;
                    }
                }
                if (servicePath is not null && serviceIdentity is { } service)
                    Cleanup(() => Quarantine(Path.GetDirectoryName(servicePath)!, service));
                for (var i = parents.Count - 1; i >= 0; i--)
                {
                    var (path, identity) = parents[i];
                    Cleanup(() =>
                    {
                        if (SameDirectory(path, identity) && !Directory.EnumerateFileSystemEntries(path).Any())
                            Directory.Delete(path);
                    });
                }
            }
            else
            {
                try { RemoveReceipt(); }
                catch (Exception error) when (LauncherUpdateStartup.Expected(error))
                {
                    log.Log(LauncherLogLevel.Warning, "Adopt", "완료 기록을 정리하지 못했습니다. 같은 adopt 명령으로 정리할 수 있습니다.", exception: error);
                    return;
                }
            }
            Cleanup(() => { if (SameDirectory(work, workIdentity)) Directory.Delete(work, recursive: true); });
            if (stateWork is not null)
                Cleanup(() => { if (SameDirectory(stateWork, stateWorkIdentity)) Directory.Delete(stateWork, recursive: true); });
        }

        private void RemoveReceipt()
        {
            if (receiptPath is null) return;
            File.Delete(receiptPath);
            RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(receiptPath)!);
        }

        private void Quarantine(string path, LinuxFileAccess.Identity identity, string? parkingParent = null)
        {
            RequireIdentity(path, identity);
            var parent = Path.GetDirectoryName(path)!;
            var aside = Path.Combine(parkingParent ?? parent, $".uedt-adopt-retired-{Guid.NewGuid():N}");
            LinuxFileAccess.PublishEntry(path, aside);
            RuntimeStatePersistence.FlushLinuxDirectory(parent);
            if (parkingParent is not null) RuntimeStatePersistence.FlushLinuxDirectory(parkingParent);
            log.Log("Adopt", "설정 전환에 실패해 게시된 폴더를 보관했습니다. " + aside);
        }

        private static void MoveDirectory(string from, string to, LinuxFileAccess.Identity identity)
        {
            if (SameDirectory(to, identity)) return;
            RequireIdentity(from, identity);
            LinuxFileAccess.PublishEntry(from, to);
        }

        private static void RequireIdentity(string path, LinuxFileAccess.Identity identity)
        {
            if (!SameDirectory(path, identity))
                throw new IOException("전환 미완료 폴더가 바뀌었습니다. 파일을 보존했습니다.");
        }

        private static bool IsWork(string path) => Path.IsPathFullyQualified(path) &&
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) == path &&
            LinuxAdoptionPath.IsWorkName(Path.GetFileName(path));

        private void Cleanup(Action action)
        {
            try { action(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            { log.Log(LauncherLogLevel.Warning, "Adopt", "전환 준비 경로의 정리 상태를 확인해 주세요.", exception: error); }
        }

        private void EnsureParents(string path)
        {
            SafePath.EnsureNoReparsePoints("/", path);
            if (Directory.Exists(path)) return;
            EnsureParents(Path.GetDirectoryName(path)!);
            if (MkDir(path, 0x1c0) == 0)
                parents.Add((path, LinuxFileAccess.InspectDirectory(path)));
            else if (System.Runtime.InteropServices.Marshal.GetLastPInvokeError() != 17 ||
                !Directory.Exists(path) || SafePath.IsReparsePoint(path))
                throw new IOException("설치 폴더의 상위 디렉터리를 만들 수 없습니다.");
        }

        private static string CreateWork(string parent)
        {
            SafePath.EnsureNoReparsePoints("/", parent);
            var path = Path.Combine(parent, $".uedt-adopt-{Guid.NewGuid():N}");
            if (MkDir(path, 0x1c0) != 0) throw new IOException("비공개 설치 준비 폴더를 만들 수 없습니다.");
            return path;
        }

        private static bool SameDirectory(string path, LinuxFileAccess.Identity expected)
        {
            SafePath.EnsureNoReparsePoints("/", path);
            if (!Directory.Exists(path)) return false;
            var actual = LinuxFileAccess.InspectDirectory(path);
            return actual.Device == expected.Device && actual.Inode == expected.Inode;
        }
    }
}
