using System.Runtime.Versioning;
using System.Text.Json;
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
        private readonly LinuxFileAccess.Identity? originalRoot;
        private readonly List<Publication> published = [];
        private string? stateWork;
        private ManifestDocument? signedManifest;
        private sealed record Entry(string Relative, LinuxFileAccess.Identity Identity, long Length, DateTime LastWrite);
        private sealed record Publication(string From, string To, Entry[] Inventory);
        internal bool Complete { get; set; }

        internal AdoptionStage(string root, LauncherConfig target, FileLogger log, AdoptionWork owner)
        {
            this.root = root;
            this.target = target;
            this.log = log;
            this.owner = owner;
            var destination = LinuxAdoptionPath.Inspect(root);
            originalRoot = destination.Exists ? LinuxFileAccess.InspectDirectory(root) : null;
            var parent = Path.GetDirectoryName(root)!;
            SafePath.EnsureNoReparsePoints("/", parent);
            Directory.CreateDirectory(parent);
            work = owner.Create(destination.Exists ? root : parent);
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

        internal async Task PrepareAsync(ManifestDocument signed, HttpClient http, CancellationToken token)
        {
            signedManifest = signed;
            stateWork = owner.Create(target.StateRootDir);
            var state = Path.Combine(stateWork, "state");
            Directory.CreateDirectory(state);
            Directory.CreateDirectory(payload);
            var install = target.SimpleLayout is null ? SafePath.ResolveInside(payload, target.SelectedRelease!.ReleaseId) : payload;
            Directory.CreateDirectory(install);
            var manifest = signed.Manifest;
            DiskSpace.EnsureAvailable(install, manifest.Files.Sum(file => file.Size), (stage, message) => log.Log(stage, message));
            AdoptionBoundary.Value?.Invoke("download", install);
            await BoundedFileWorkers.RunAsync(manifest.Files.Count, target.Performance.DownloadConcurrency, async (index, ct) =>
            {
                var file = manifest.Files[index];
                var path = SafePath.ResolveInsideChecked(install, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var response = await http.GetAsync(LauncherEngine.ResolveDownloadUri(target, manifest, file),
                    HttpCompletionOption.ResponseHeadersRead, ct);
                HttpFailures.EnsureSuccess(response);
                await using var input = await response.Content.ReadAsStreamAsync(ct);
                await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buffer = new byte[81920];
                long size = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct)) != 0)
                {
                    size = checked(size + read);
                    if (size > file.Size) throw new InvalidDataException("파일 크기가 서명 Manifest와 일치하지 않습니다.");
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
                await output.FlushAsync(ct);
                output.Flush(flushToDisk: true);
                LauncherEngine.TryMarkExecutable(path, file.Executable);
            }, token);
            var installState = new InstallState
            {
                Version = manifest.Version, Channel = manifest.Channel, Environment = target.Environment,
                Platform = manifest.Platform, ManifestSha256 = ResumeCache.Digest(signed.Json)
            };
            var check = target.CopyForSimpleWork();
            check.InstallDir = install;
            if (target.SimpleLayout is { } simple)
            {
                check.SimpleLayout = simple with { Root = install, StateDirectory = state };
                check.InstalledManifestPath = SimpleInstallLayout.ManifestPath(install);
                check.InstallStatePath = SimpleInstallLayout.StatePath(install);
                simple.MarkStage(check, Guid.NewGuid().ToString("N"), signed.Json, installState, new(StringComparer.Ordinal));
            }
            else
            {
                check.InstalledManifestPath = Path.Combine(state, "installed-manifest.json");
                check.InstallStatePath = Path.Combine(state, "install-state.json");
                WriteNew(check.InstalledManifestPath, manifest);
                WriteNew(check.InstallStatePath, installState);
            }
            WriteNew(Path.Combine(state, "runtime-state.json"), new RuntimeRecord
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
            AdoptionBoundary.Value?.Invoke("before-publish", root);
            if (DestinationHasFiles())
                throw new IOException("설치 폴더에 새 파일이 있습니다. 파일을 보존했습니다.");
            owner.MarkPublishing(work);
            if (originalRoot is { } original)
            {
                var entries = Directory.EnumerateFileSystemEntries(payload)
                    .Order(StringComparer.Ordinal).ToArray();
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    RequireIdentity(root, original);
                    var destination = Path.Combine(root, Path.GetFileName(entry));
                    Move(entry, destination);
                }
                RequireIdentity(root, original);
            }
            else Move(payload, root);

            var state = Path.Combine(stateWork!, "state");
            SafePath.EnsureNoReparsePoints("/", stateTarget);
            Directory.CreateDirectory(Path.GetDirectoryName(stateTarget)!);
            Move(state, stateTarget);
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
            if (WorkInsideDestination) _ = owner.MayHavePublished(work);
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
            if (Complete)
            {
                Preserve(() => owner.ParkCompleted(work, Path.GetDirectoryName(root)!));
                if (stateWork is not null) Preserve(() => owner.ParkCompleted(stateWork, target.StateRootDir));
                return;
            }
            for (var i = published.Count - 1; i >= 0; i--)
            {
                var item = published[i];
                Preserve(() =>
                {
                    if (!item.Inventory.SequenceEqual(Inventory(item.To))) return;
                    LinuxFileAccess.PublishEntry(item.To, item.From);
                    if (!item.Inventory.SequenceEqual(Inventory(item.From)))
                        LinuxFileAccess.PublishEntry(item.From, item.To);
                });
            }
        }

        private void Preserve(Func<string> action) => Preserve(() => log.Log("Adopt", "작업 파일 보관 위치 " + action()));

        private void Preserve(Action action)
        {
            try { action(); }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error))
            { log.Log(LauncherLogLevel.Warning, "Adopt", "설치 작업 파일을 보존했습니다.", exception: error); }
        }

        private void Move(string from, string to)
        {
            var item = new Publication(from, to, Inventory(from));
            SafePath.EnsureNoReparsePoints("/", Path.GetDirectoryName(to)!);
            LinuxFileAccess.PublishEntry(from, to);
            published.Add(item);
            AdoptionBoundary.Value?.Invoke("moved", to);
        }

        private static Entry[] Inventory(string root)
        {
            var items = new List<Entry>();
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out var path))
            {
                SafePath.EnsureNoReparsePoints("/", path);
                var relative = Path.GetRelativePath(root, path);
                if (Directory.Exists(path))
                {
                    items.Add(new(relative, LinuxFileAccess.InspectDirectory(path), 0, Directory.GetLastWriteTimeUtc(path)));
                    foreach (var child in Directory.EnumerateFileSystemEntries(path)) pending.Push(child);
                }
                else
                {
                    using var input = LinuxFileAccess.OpenRegularRead(path);
                    items.Add(new(relative, LinuxFileAccess.Inspect(input.SafeFileHandle), input.Length, File.GetLastWriteTimeUtc(path)));
                }
            }
            return items.OrderBy(item => item.Relative, StringComparer.Ordinal).ToArray();
        }

        private static void WriteNew<T>(string path, T value)
        {
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough);
            JsonSerializer.Serialize(output, value, JsonFiles.Options);
            output.Flush(flushToDisk: true);
        }

        private static void RequireIdentity(string path, LinuxFileAccess.Identity expected)
        {
            SafePath.EnsureNoReparsePoints("/", path);
            var actual = LinuxFileAccess.InspectDirectory(path);
            if (actual.Device != expected.Device || actual.Inode != expected.Inode)
                throw new IOException("대상 폴더가 바뀌었습니다. 파일을 보존했습니다.");
        }
    }
}
