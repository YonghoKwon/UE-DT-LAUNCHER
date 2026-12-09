using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher.Gui;

[SupportedOSPlatform("linux")]
internal sealed class LinuxAdoptionStage : IDisposable
{
    internal static readonly AsyncLocal<Action<string>?> TestBoundary = new();
    private readonly LauncherConfig target;
    private readonly string root, parent;
    private readonly SafeFileHandle rootHandle, parentHandle, workHandle;
    private SafeFileHandle? publishedInstall;

    internal string WorkPath { get; }
    internal string TargetDirectory => target.InstallDir;
    internal LinuxFileAccess.Identity TargetIdentity => LinuxFileAccess.Inspect(publishedInstall ?? rootHandle);
    private string Payload => Path.Combine(WorkPath, "payload");

    internal LinuxAdoptionStage(string root, LauncherConfig target, string generation, Action<string> workCreated)
    {
        this.root = root;
        this.target = target;
        parent = Path.GetDirectoryName(root)!;
        var name = LinuxAdoptionPath.WorkNamePrefix(root) + generation;
        WorkPath = Path.Combine(parent, name);
        SafePath.EnsureNoReparsePoints("/", parent);
        parentHandle = LinuxFileAccess.OpenDirectory(parent);
        try
        {
            if (!LinuxAdoptionPath.Inspect(root).Exists)
                LinuxFileAccess.CreateDirectory(parentHandle, Path.GetFileName(root), 0x1ff);
            rootHandle = LinuxFileAccess.OpenDirectory(parentHandle, Path.GetFileName(root));
            try
            {
                LinuxFileAccess.LockConfiguration(rootHandle, exclusive: true);
                RequireEmptyRoot();
                LinuxFileAccess.CreateDirectory(parentHandle, name, 0x1c0);
                workCreated(WorkPath);
                workHandle = LinuxFileAccess.OpenDirectory(parentHandle, name);
                try
                {
                    var identity = LinuxFileAccess.Inspect(workHandle);
                    if (identity.Uid != LinuxFileAccess.EffectiveUserId || (identity.Mode & 0x3f) != 0)
                        throw new IOException("런처의 비공개 작업 폴더를 확인할 수 없습니다.");
                    LinuxFileAccess.SetDirectoryInheritance(workHandle, rootHandle);
                }
                catch { workHandle.Dispose(); throw; }
            }
            catch { rootHandle.Dispose(); throw; }
        }
        catch { parentHandle.Dispose(); throw; }
    }

    internal async Task PrepareAsync(ManifestDocument signed, HttpClient http, CancellationToken token)
    {
        RequireOriginalDirectory(WorkPath, workHandle);
        RuntimeStatePersistence.FlushLinuxDirectory(root);
        RuntimeStatePersistence.FlushLinuxDirectory(parent);
        // Keep writes inside the original private directory if a writable parent is renamed.
        var anchored = $"/proc/self/fd/{workHandle.DangerousGetHandle().ToInt64()}";
        var payload = Path.Combine(anchored, "payload");
        var relative = target.SimpleLayout is null ? target.SelectedRelease!.ReleaseId : null;
        var install = relative is null ? payload : SafePath.ResolveInside(payload, relative);
        Directory.CreateDirectory(install);
        var manifest = signed.Manifest;
        var bytes = manifest.Files.Sum(file => file.Size);
        if (DiskSpace.AvailableBytes(root) is not { } available || available < checked(bytes + bytes / 10))
            throw new IOException("설치 폴더의 여유 공간을 확인해 주세요.");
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
                if (size > file.Size) throw new InvalidDataException("파일 크기가 서명된 배포와 다릅니다.");
                await output.WriteAsync(buffer.AsMemory(0, read), ct);
            }
            if (file.Executable)
            {
                var mode = File.GetUnixFileMode(path);
                var executable = (UnixFileMode)(((int)mode & 0x124) >> 2);
                File.SetUnixFileMode(path, mode | executable);
            }
            await output.FlushAsync(ct);
            output.Flush(flushToDisk: true);
        }, token);
        var state = new InstallState
        {
            Version = manifest.Version, Channel = manifest.Channel, Environment = target.Environment,
            Platform = manifest.Platform, ManifestSha256 = ResumeCache.Digest(signed.Json)
        };
        var check = target.CopyForSimpleWork();
        check.InstallDir = install;
        if (target.SimpleLayout is { } simple)
        {
            check.SimpleLayout = simple with { Root = install };
            check.InstalledManifestPath = SimpleInstallLayout.ManifestPath(install);
            check.InstallStatePath = SimpleInstallLayout.StatePath(install);
            simple.MarkStage(check, Guid.NewGuid().ToString("N"), signed.Json, state, new(StringComparer.Ordinal),
                trustedRoot: anchored);
        }
        else
        {
            var manifestName = Path.GetFileName(target.InstalledManifestPath);
            var stateName = Path.GetFileName(target.InstallStatePath);
            WriteNew(Path.Combine(anchored, manifestName), Encoding.UTF8.GetBytes(signed.Json));
            WriteNew(Path.Combine(anchored, stateName), JsonSerializer.SerializeToUtf8Bytes(state, JsonFiles.Options));
            check.InstalledManifestPath = Path.Combine(WorkPath, manifestName);
            check.InstallStatePath = Path.Combine(WorkPath, stateName);
        }
        RequireOriginalDirectory(WorkPath, workHandle);
        check.InstallDir = relative is null ? Payload : SafePath.ResolveInside(Payload, relative);
        if (check.SimpleLayout is { } staged)
        {
            check.SimpleLayout = staged with { Root = check.InstallDir };
            check.InstalledManifestPath = SimpleInstallLayout.ManifestPath(check.InstallDir);
            check.InstallStatePath = SimpleInstallLayout.StatePath(check.InstallDir);
        }
        await RequireVerifiedAsync(check, signed, token);
        TestBoundary.Value?.Invoke("verified");
        foreach (var directory in Directory.EnumerateDirectories(Payload, "*", SearchOption.AllDirectories))
            RuntimeStatePersistence.FlushLinuxDirectory(directory);
        RuntimeStatePersistence.FlushLinuxDirectory(Payload);
        RuntimeStatePersistence.FlushLinuxDirectory(WorkPath);
    }

    internal void Publish(CancellationToken token)
    {
        RequireEmptyRoot();
        RequireOriginalDirectory(WorkPath, workHandle);
        SafePath.EnsureNoReparsePoints("/", Payload);
        LinuxAdoptionPath.RequireNoMount(WorkPath);
        using var payload = LinuxFileAccess.OpenDirectory(workHandle, "payload");
        if (target.SimpleLayout is null)
            publishedInstall = LinuxFileAccess.OpenDirectory(payload, target.SelectedRelease!.ReleaseId);
        var entries = Directory.EnumerateFileSystemEntries(Payload).Select(Path.GetFileName).ToArray();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            RequireOriginalRoot();
            RequireOriginalDirectory(WorkPath, workHandle);
            LinuxFileAccess.MoveNoReplace(payload, entry!, rootHandle, entry!);
        }
        if (target.SimpleLayout is null)
        {
            var directory = Path.GetDirectoryName(target.InstallStatePath)!;
            SafePath.EnsureNoReparsePoints("/", directory);
            using var state = LinuxFileAccess.OpenDirectory(directory);
            foreach (var path in new[] { target.InstalledManifestPath, target.InstallStatePath })
                LinuxFileAccess.MoveNoReplace(workHandle, Path.GetFileName(path), state, Path.GetFileName(path));
        }
        RuntimeStore.Initialize(target);
        RuntimeStatePersistence.FlushLinuxDirectory(Payload);
        RuntimeStatePersistence.FlushLinuxDirectory(WorkPath);
        RuntimeStatePersistence.FlushLinuxDirectory(root);
        RuntimeStatePersistence.FlushLinuxDirectory(parent);
    }

    internal void RequirePublished(ManifestDocument signed, CancellationToken token, LauncherConfig? disk = null)
    {
        var installed = disk ?? target;
        if (installed.InstallDir != target.InstallDir || installed.SimpleLayout != target.SimpleLayout ||
            installed.InstallStatePath != target.InstallStatePath || installed.InstalledManifestPath != target.InstalledManifestPath)
            throw new InvalidDataException("디스크의 설정이 검증할 설치 경로를 가리키지 않습니다.");
        CheckDestination();
        if (RuntimeStore.Read(installed) is not { State: RuntimeState.Quiescent, Origin: "new-install" })
            throw new IOException("새 설치의 실행 상태를 확인할 수 없습니다.");
        RequireVerifiedAsync(installed, signed, token, disk is null ? null : () => TestBoundary.Value?.Invoke("during-config-recheck"))
            .GetAwaiter().GetResult();
        CheckDestination();

        void CheckDestination()
        {
            RequireOriginalRoot();
            RequireOriginalDirectory(target.InstallDir, publishedInstall ?? rootHandle);
            RequireOriginalDirectory(WorkPath, workHandle);
            LinuxAdoptionPath.RequireNoMount(root);
            for (var child = target.InstallDir; child != root; child = Path.GetDirectoryName(child)!)
                if (Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(child)!).Any(path => path != child))
                    throw new IOException("설치 폴더에 새 파일이 있습니다. 파일을 보존했습니다.");
        }
    }

    private void RequireEmptyRoot()
    {
        RequireOriginalRoot();
        LinuxAdoptionPath.RequireNoMount(root);
        if (Directory.EnumerateFileSystemEntries(root).Any())
            throw new IOException("설치 폴더에 파일이 있습니다. 파일을 보존했습니다.");
    }

    private void RequireOriginalRoot()
    {
        RequireOriginalDirectory(parent, parentHandle);
        RequireOriginalDirectory(root, rootHandle);
    }

    private static async Task RequireVerifiedAsync(LauncherConfig config, ManifestDocument signed, CancellationToken token,
        Action? fileVerified = null)
    {
        var issues = await PortableInstallAudit.VerifyAsync(config, signed, token, fileVerified);
        if (issues.Count != 0)
            throw new InvalidDataException("설치 파일 또는 표식이 서명된 배포와 다릅니다. " + issues[0]);
    }

    private static void RequireOriginalDirectory(string path, SafeFileHandle handle)
    {
        SafePath.EnsureNoReparsePoints("/", path);
        var current = LinuxFileAccess.InspectDirectory(path);
        var original = LinuxFileAccess.Inspect(handle);
        if (current.Device != original.Device || current.Inode != original.Inode)
            throw new IOException("설치 폴더가 바뀌었습니다. 파일을 보존했습니다.");
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
        output.Flush(flushToDisk: true);
    }

    public void Dispose()
    {
        publishedInstall?.Dispose();
        workHandle.Dispose();
        rootHandle.Dispose();
        parentHandle.Dispose();
    }
}
