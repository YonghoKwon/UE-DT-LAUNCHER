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
        private readonly AdoptionWork owner;
        private readonly bool restarting;
        private readonly LinuxFileAccess.Identity? originalRoot;
        private string? stateWork;
        private ManifestDocument? signedManifest;
        private bool publishing;
        internal bool Complete { get; set; }

        internal AdoptionStage(string root, LauncherConfig target, FileLogger log, AdoptionWork owner, bool restarting)
        {
            this.root = root;
            this.target = target;
            this.log = log;
            this.owner = owner;
            this.restarting = restarting;
            var destination = LinuxAdoptionPath.Inspect(root);
            originalRoot = destination.Exists ? LinuxFileAccess.InspectDirectory(root) : null;
            var parent = Path.GetDirectoryName(root)!;
            SafePath.EnsureNoReparsePoints("/", parent);
            Directory.CreateDirectory(parent);
            work = owner.Create(destination.Exists ? root : parent, publishing: restarting);
            publishing = restarting;
            payload = Path.Combine(work, "payload");
            stateTarget = Path.GetDirectoryName(RuntimeStore.RecordPath(target))!;
        }

        private bool WorkInsideDestination => originalRoot.HasValue;

        internal bool DestinationHasFiles()
        {
            if (!WorkInsideDestination) return Directory.Exists(root);
            RequireIdentity(root, originalRoot!.Value);
            return Directory.EnumerateFileSystemEntries(root).Any(path => path != work);
        }

        internal async Task PrepareAsync(ManifestDocument signed, CancellationToken token)
        {
            signedManifest = signed;
            stateWork = owner.Create(target.StateRootDir);
            var state = Path.Combine(stateWork, "state");
            Directory.CreateDirectory(state);
            Directory.CreateDirectory(payload);
            var install = target.SimpleLayout is null ? SafePath.ResolveInside(payload, target.SelectedRelease!.ReleaseId) : payload;
            Directory.CreateDirectory(install);
            var build = target.CopyForSimpleWork();
            build.SimpleLayout = null;
            if (target.SimpleLayout is { } destinationLayout && target.PortableInstallLocations is { } locations)
            {
                // This stage is private and sits inside the same authorized simple
                // destination. Keep all other reservations in the detached engine.
                build.PortableInstallLocations = new Dictionary<string, PortableInstallLocationOverride>(locations, SafePath.FileSystemComparer);
                build.PortableInstallLocations.Remove(destinationLayout.LocationKey(target.SelectedRelease!));
            }
            build.RuntimeData = null;
            build.InstallDir = install;
            build.StagingDir = Path.Combine(work, "download");
            build.SimpleResumeCacheDirectory = Path.Combine(work, "resume-cache");
            build.BackupDir = Path.Combine(work, "engine", "backups");
            build.InstallStatePath = Path.Combine(work, "engine", "install-state.json");
            build.InstalledManifestPath = Path.Combine(work, "engine", "installed-manifest.json");
            build.AppPidPath = Path.Combine(work, "engine", "app.pid");
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            using var engine = new LauncherEngine(build, progress => { if (progress.Stage == "Download") AdoptionBoundary.Value?.Invoke("download", install); },
                fileLogger: log, echoToConsole: false);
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
            AdoptionBoundary.Value?.Invoke("verify", install);
            if ((await PortableInstallAudit.VerifyAsync(check, signed, token)).Count != 0)
                throw new InvalidDataException("준비한 설치가 서명 배포와 일치하지 않습니다.");
        }

        internal void PrepareServiceState(ServiceRuntimeSnapshot previous, string generation, JsonObject updated)
        {
            var key = RuntimeServiceState.StageRelocation(target, previous, generation);
            UpdateMap(updated, "portableServiceStateGenerations", key, JsonValue.Create(generation)!);
        }

        internal void Publish(CancellationToken token)
        {
            LinuxAdoptionPath.RequireSafeTarget(root);
            LinuxAdoptionPath.Inspect(root);
            if (!restarting && DestinationHasFiles())
                throw new IOException("설치 폴더에 새 파일이 있습니다. 파일을 보존했습니다.");
            // The marker authorizes cleanup and identifies an interrupted publication.
            // No progress or deployment state is reused: a restart prepares every file again.
            owner.MarkPublishing(work);
            publishing = true;
            if (originalRoot is { } original)
            {
                var entries = Directory.EnumerateFileSystemEntries(payload)
                    .OrderByDescending(path => Path.GetFileName(path) == SimpleInstallLayout.Metadata).ToArray();
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    RequireIdentity(root, original);
                    SafePath.EnsureNoReparsePoints("/", entry);
                    var destination = Path.Combine(root, Path.GetFileName(entry));
                    if (!restarting || !EntryExists(destination)) LinuxFileAccess.PublishEntry(entry, destination);
                }
                RequireIdentity(root, original);
            }
            else LinuxFileAccess.PublishEntry(payload, root);

            var state = Path.Combine(stateWork!, "state");
            SafePath.EnsureNoReparsePoints("/", stateTarget);
            Directory.CreateDirectory(Path.GetDirectoryName(stateTarget)!);
            if (!restarting || !Directory.Exists(stateTarget)) LinuxFileAccess.PublishEntry(state, stateTarget);
            AdoptionBoundary.Value?.Invoke("published", target.InstallDir);
            VerifyPublished(token);
            RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(stateTarget)!);
            RuntimeStatePersistence.FlushLinuxDirectory(root);
            RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(root)!);
            AdoptionBoundary.Value?.Invoke("before-configuration", target.InstallDir);
        }

        private void VerifyPublished(CancellationToken token)
        {
            if (originalRoot is { } identity) RequireIdentity(root, identity);
            if (WorkInsideDestination) _ = owner.ValidateTree(work);
            var findings = PortableInstallAudit.InspectAsync(target, signedManifest!, token,
                WorkInsideDestination ? work : null).GetAwaiter().GetResult();
            if (RuntimeStore.Read(target) is not { State: RuntimeState.Quiescent, Origin: "new-install" } ||
                findings.Markers.Count != 0 || findings.Files.Count != 0)
                throw new InvalidDataException("게시한 설치가 서명 배포와 일치하지 않습니다. 파일을 보존했습니다.");
            if (target.SimpleLayout is null)
                for (var child = target.InstallDir; child != root; child = Path.GetDirectoryName(child)!)
                    if (Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(child)!)
                        .Any(path => path != child && (!WorkInsideDestination || path != work)))
                        throw new IOException("설치 경로에 새 파일이 있습니다. 파일을 보존했습니다.");
        }

        public void Dispose()
        {
            // A failed publication leaves its owner-marked work available for cleanup on
            // the next attempt. The live installation is never recursively cleaned.
            if (publishing && !Complete) return;
            Cleanup(() => owner.Remove(work));
            if (stateWork is not null) Cleanup(() => owner.Remove(stateWork));
        }

        private void Cleanup(Action action)
        {
            try { action(); }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error))
            { log.Log(LauncherLogLevel.Warning, "Adopt", "설치 작업 폴더를 보존했습니다. 작업 폴더의 상태를 확인하세요.", exception: error); }
        }

        private static bool EntryExists(string path) => File.Exists(path) || Directory.Exists(path) || SafePath.IsReparsePoint(path);

        private static void RequireIdentity(string path, LinuxFileAccess.Identity expected)
        {
            SafePath.EnsureNoReparsePoints("/", path);
            var actual = LinuxFileAccess.InspectDirectory(path);
            if (actual.Device != expected.Device || actual.Inode != expected.Inode)
                throw new IOException("대상 폴더가 바뀌었습니다. 파일을 보존했습니다.");
        }
    }
}
