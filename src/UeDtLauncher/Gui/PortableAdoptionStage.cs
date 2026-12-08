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
        private readonly Dictionary<string, string> payloadFiles = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> stateFiles = new(StringComparer.Ordinal);
        private readonly List<(string Path, LinuxFileAccess.Identity Identity)> parents = [];
        private string? stateWork, servicePath, serviceHash, originalEmpty;
        private LinuxFileAccess.Identity? livePayload, liveState;
        private LinuxFileAccess.Identity stateWorkIdentity;
        internal bool Complete { get; set; }

        internal AdoptionStage(string root, LauncherConfig target, FileLogger log)
        {
            this.root = root;
            this.target = target;
            this.log = log;
            var anchor = LinuxAdoptionPath.Inspect(root).Anchor;
            work = CreateWork(anchor == root ? Path.GetDirectoryName(root)! : anchor);
            workIdentity = LinuxFileAccess.InspectDirectory(work);
            payload = Path.Combine(work, "payload");
            stateTarget = Path.GetDirectoryName(RuntimeStore.RecordPath(target))!;
        }

        internal async Task PrepareAsync(ManifestDocument signed, CancellationToken token)
        {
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
            foreach (var (relative, hash) in files)
                payloadFiles.Add(Path.GetRelativePath(payload, SafePath.ResolveInside(install, relative)), hash);
            foreach (var file in Directory.EnumerateFiles(state))
                stateFiles.Add(Path.GetFileName(file), await Hashing.Sha256FileAsync(file, token));
        }

        internal void PrepareServiceState(ServiceRuntimeSnapshot previous, string generation, JsonObject updated)
        {
            var key = RuntimeServiceState.StageRelocation(target, previous, generation);
            servicePath = RuntimeServiceState.SnapshotPath(target);
            serviceHash = Hashing.Sha256FileAsync(servicePath).GetAwaiter().GetResult();
            UpdateMap(updated, "portableServiceStateGenerations", key, JsonValue.Create(generation)!);
        }

        internal void Publish()
        {
            LinuxAdoptionPath.RequireSafeTarget(root);
            var destination = LinuxAdoptionPath.Inspect(root);
            if (!destination.Writable) throw new UnauthorizedAccessException("설치 폴더에 쓸 권한이 없습니다.");
            EnsureParents(Path.GetDirectoryName(root)!);
            EnsureParents(Path.GetDirectoryName(stateTarget)!);
            if (destination.Exists)
            {
                using var original = LinuxFileAccess.OpenDirectory(root);
                var access = LinuxFileAccess.ReadMetadata(original);
                var empty = Directory.CreateDirectory(Path.Combine(work, "empty")).FullName;
                using var restore = LinuxFileAccess.OpenDirectory(empty);
                LinuxFileAccess.PreserveAccess(restore, access);
                // Keep the prepared payload private until rename; publish with the original folder access.
                using var candidate = LinuxFileAccess.OpenDirectory(payload);
                LinuxFileAccess.PreserveAccess(candidate, access);
                originalEmpty = empty;
            }
            var state = Path.Combine(stateWork!, "state");
            var stateIdentity = LinuxFileAccess.InspectDirectory(state);
            var payloadIdentity = LinuxFileAccess.InspectDirectory(payload);
            LinuxFileAccess.PublishDirectory(state, stateTarget, replaceEmpty: false);
            liveState = stateIdentity;
            LinuxFileAccess.PublishDirectory(payload, root, replaceEmpty: destination.Exists);
            livePayload = payloadIdentity;
            RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(stateTarget)!);
            RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(root)!);
        }

        public void Dispose()
        {
            if (!Complete)
            {
                Cleanup(() =>
                {
                    if (livePayload is not { } identity || !SameDirectory(root, identity)) return;
                    if (!SimpleInstallLayout.RemoveOwnedFiles(root, payloadFiles))
                        log.Log("Adopt", "설치 도중 추가되거나 바뀐 파일을 기존 위치에 보관했습니다.");
                    else if (originalEmpty is not null)
                        LinuxFileAccess.PublishDirectory(originalEmpty, root, replaceEmpty: false);
                    RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(root)!);
                });
                Cleanup(() =>
                {
                    if (liveState is { } identity && SameDirectory(stateTarget, identity))
                        SimpleInstallLayout.RemoveOwnedFiles(stateTarget, stateFiles);
                });
                Cleanup(() =>
                {
                    if (servicePath is not null && serviceHash is not null)
                        SimpleInstallLayout.RemoveOwnedFiles(Path.GetDirectoryName(servicePath)!,
                            new Dictionary<string, string> { [Path.GetFileName(servicePath)] = serviceHash });
                });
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
            Cleanup(() => { if (SameDirectory(work, workIdentity)) Directory.Delete(work, recursive: true); });
            if (stateWork is not null)
                Cleanup(() => { if (SameDirectory(stateWork, stateWorkIdentity)) Directory.Delete(stateWork, recursive: true); });
        }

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
